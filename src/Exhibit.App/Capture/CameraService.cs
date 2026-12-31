using System.Buffers;
using System.Diagnostics;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Graphics.Imaging;
using Windows.Media.Capture;
using Windows.Media.Capture.Frames;
using Windows.Media.MediaProperties;
using Windows.Storage.Streams;
using Exhibit.Core;
using Windows.Devices.Enumeration;
using Windows.Security.Authorization.AppCapabilityAccess;
namespace Exhibit.App.Capture;
public sealed partial class CameraService : IAsyncDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly CameraWorker _worker = new();
    private readonly object _frameLock = new();
    private readonly FrameBufferPool _frameBuffers = new();
    private MediaCapture? _capture;
    private MediaFrameReader? _reader;
    private MediaFrameSource? _source;
    private CameraFrame? _latest;
    private volatile bool _accept;
    private bool _photoPin;
    private TaskCompletionSource<bool>? _firstFrame;
    private readonly List<CameraAttempt> _attempts = new();
    public IReadOnlyList<CameraAttempt> Attempts => _attempts.ToArray();
    public string ConnectionPath { get; private set; } = "";
    public bool SharedReadOnly { get; private set; }
    private int _processing;
    private long _session, _received, _dropped, _copyTicks;
    private long _acquired, _backpressureDropped;
    internal Func<bool>? ShouldCopyFrame;
    public long Acquired=>Interlocked.Read(ref _acquired);
    public long BackpressureDropped=>Interlocked.Read(ref _backpressureDropped);
    public IReadOnlyList<CaptureMode> Modes { get; private set; } = Array.Empty<CaptureMode>();
    public CaptureMode? Mode { get; private set; }
    public string ReaderOutput { get; private set; } = "";
    public string LastPixelFormat { get; private set; } = "";
    public long Session => Interlocked.Read(ref _session);
    public long Received => Interlocked.Read(ref _received);
    public long Dropped => Interlocked.Read(ref _dropped);
    public double CopyMilliseconds => Received == 0 ? 0 : Interlocked.Read(ref _copyTicks) * 1000.0 / Stopwatch.Frequency / Received;
    public bool HasFrame { get { lock (_frameLock) return _latest is not null; } }
    public bool HasFreshFrame { get { lock (_frameLock) return _accept && _latest is { } f && Stopwatch.GetElapsedTime(f.Timestamp).TotalSeconds < 2; } }
    private volatile bool _focusSupported;
    public bool FocusSupported => _focusSupported;
    public event Action<CameraFrame>? FrameReady;
    public event Action<string>? Failed;
    public Task StopAsync()=>_worker.RunAsync(StopWithGateAsync);
    private async Task StopWithGateAsync()
    { await _gate.WaitAsync();try{await StopCoreAsync();}finally{_gate.Release();} }
    internal void PublishDiagnosticFrame(CameraFrame frame) => FrameReady?.Invoke(frame);
    public static async Task<IReadOnlyList<CameraDevice>> EnumerateAsync()
    {
        var traditional = await DeviceInformation.FindAllAsync(DeviceClass.VideoCapture);
        var devices = traditional.Select(d => new CameraDevice(d.Id, d.Name)).ToList();
        IReadOnlyList<MediaFrameSourceGroup> groups;
        try { groups = await MediaFrameSourceGroup.FindAllAsync(); }
        catch(Exception e) when(Recoverable(e)) { return devices; }
        foreach (var group in groups)
        {
            if (!group.SourceInfos.Any(s => s.SourceKind == MediaFrameSourceKind.Color)) continue;
            var index=devices.FindIndex(d=>group.SourceInfos.Any(s=>s.DeviceInformation?.Id==d.Id));
            if(index>=0){var device=devices[index];devices[index]=device with { Aliases=(device.Aliases??[]).Append(group.Id).Distinct().ToArray() };continue;}
            devices.Add(new(group.Id, group.DisplayName));
        }
        return devices;
    }
    public Task StartAsync(string deviceId,string? modeId=null,CancellationToken cancellationToken=default)
        =>_worker.RunAsync(()=>StartOnWorkerAsync(deviceId,modeId,cancellationToken));
    private async Task StartOnWorkerAsync(string deviceId, string? modeId, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync();
        try
        {
            await StopCoreAsync(); _attempts.Clear();
            Modes = Array.Empty<CaptureMode>(); Mode = null; ReaderOutput = ""; LastPixelFormat = "";
            IReadOnlyList<MediaFrameSourceGroup> groups;
            try { groups = await MediaFrameSourceGroup.FindAllAsync(); }
            catch(Exception e) when(Recoverable(e)) { groups=[];_attempts.Add(new("enumerate",null,null,"groups",false,Describe(e))); }
            var group = groups.FirstOrDefault(g => g.Id == deviceId || g.SourceInfos.Any(s => s.DeviceInformation?.Id == deviceId));
            var physicalId = group?.SourceInfos.Select(s => s.DeviceInformation?.Id).FirstOrDefault(id => id is not null) ?? deviceId;
            Exception? last = null; CaptureMode? desiredMode=null;
            bool skipExclusive = false;
            // Device-id initialization supports UVC drivers which expose no frame-source group.
            // Shared mode is only accepted if its native resolution matches our target.
            foreach (var strategy in new[] { "device", "group", "shared" })
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (strategy == "group" && (group is null || skipExclusive)) continue;
                await StopCoreAsync();
                try
                {
                    var capture = new MediaCapture(); _capture = capture; capture.Failed += OnFailed;
                    SharedReadOnly = strategy == "shared";
                    var settings = new MediaCaptureInitializationSettings {
                        StreamingCaptureMode = StreamingCaptureMode.Video,
                        MemoryPreference = MediaCaptureMemoryPreference.Cpu,
                        SharingMode = SharedReadOnly ? MediaCaptureSharingMode.SharedReadOnly : MediaCaptureSharingMode.ExclusiveControl
                    };
                    cancellationToken.ThrowIfCancellationRequested();
                    if (strategy == "group") settings.SourceGroup = group; else settings.VideoDeviceId = physicalId;
                    await capture.InitializeAsync(settings);
                    ConnectionPath = strategy;
                    // Photo-only pins can start successfully yet never deliver video frames.
                    var sources = capture.FrameSources.Values.Where(s => s.Info.SourceKind == MediaFrameSourceKind.Color &&
                        s.Info.MediaStreamType is MediaStreamType.VideoPreview or MediaStreamType.VideoRecord).ToArray();
                    var candidates = sources.SelectMany(source => source.SupportedFormats.Select(format => (Source: source, Format: format, Mode: ToMode(format))))
                        .Where(c => c.Mode is { Pixels: > 0, Fps: > 0 }).ToArray();
                    Modes = CapturePolicy.Rank(candidates.Select(c => c.Mode!)).DistinctBy(m => m.Id).ToArray();
                    // A shared stream cannot change formats. When no mode was requested,
                    // prefer the active native stream over an inactive higher resolution.
                    if (SharedReadOnly && desiredMode is null && string.IsNullOrEmpty(modeId))
                    {
                        var active = sources.Select(s=>s.CurrentFormat).Where(f=>f is not null)
                            .Select(f=>ToMode(f!)).OfType<CaptureMode>().ToArray();
                        desiredMode = Modes.FirstOrDefault(m=>active.Any(a=>a.Id==m.Id));
                    }
                    var target = (desiredMode is null ? Modes.FirstOrDefault(m => m.Id == modeId) ?? Modes.FirstOrDefault() : Modes.FirstOrDefault(m=>m.Width==desiredMode.Width && m.Height==desiredMode.Height))
                        ?? throw new NotSupportedException("设备未提供可连续读取的彩色视频档位。");
                    desiredMode ??= target;
                    if(target.Pixels>40_000_000)throw new NotSupportedException("此档位超过4000万像素安全预算，请明确选择其他原生档位；不会自动降低分辨率。");
                    // Retry encodings/frame rates and sources at the same resolution; never quietly downsample.
                    var matching = candidates.Where(c => c.Mode!.Width == target.Width && c.Mode.Height == target.Height)
                        .OrderByDescending(c => c.Mode!.Id == target.Id).ThenByDescending(c => c.Mode!.Compressed)
                        .ThenBy(c => c.Source.Info.MediaStreamType == MediaStreamType.VideoPreview ? 0 : 1)
                        .ThenByDescending(c => Math.Min(c.Mode!.Fps, 30)).ToArray();
                    var readerAttempts=0;
                    foreach (var candidate in matching)
                    {
                        if(readerAttempts>=4)break;
                        _source = candidate.Source; Mode = candidate.Mode;
                        try
                        {
                            if (!SharedReadOnly) await _source.SetFormatAsync(candidate.Format);
                            var actual = _source.CurrentFormat.VideoFormat;
                            if (actual.Width != target.Width || actual.Height != target.Height)
                                throw new InvalidOperationException("驱动未接受所选原生分辨率。");
                            // In shared mode use only the current native format, not a fabricated mode label.
                            if (SharedReadOnly) Mode = ToMode(_source.CurrentFormat);
                            foreach (var output in new string?[] { MediaEncodingSubtypes.Bgra8, MediaEncodingSubtypes.Argb32, MediaEncodingSubtypes.Nv12, null })
                            {
                                cancellationToken.ThrowIfCancellationRequested();
                                if(++readerAttempts>4)break;
                                try
                                {
                                    await StopReaderAsync();
                                    _reader = output is null ? await capture.CreateFrameReaderAsync(_source) : await capture.CreateFrameReaderAsync(_source, output);
                                    _reader.AcquisitionMode = MediaFrameReaderAcquisitionMode.Realtime;
                                    Interlocked.Increment(ref _session);
                                    Interlocked.Exchange(ref _received, 0); Interlocked.Exchange(ref _dropped, 0); Interlocked.Exchange(ref _copyTicks, 0);
                                    Interlocked.Exchange(ref _acquired,0);Interlocked.Exchange(ref _backpressureDropped,0);
                                    _firstFrame = new(TaskCreationOptions.RunContinuationsAsynchronously);
                                    _reader.FrameArrived += OnFrame; _accept = true;
                                    ReaderOutput = output ?? "native";
                                    var result = await _reader.StartAsync();
                                    if (result != MediaFrameReaderStartStatus.Success) throw new InvalidOperationException(result.ToString());
                                    await _firstFrame.Task.WaitAsync(TimeSpan.FromSeconds(4),cancellationToken);
                                    _attempts.Add(new(strategy, _source.Info.MediaStreamType.ToString(), Mode?.Label, ReaderOutput, true, null));
                                    // Defer independent photo pin negotiation until after the live stream works.
                                    _photoPin = !SharedReadOnly;
                                    try{_focusSupported=!SharedReadOnly&&capture.VideoDeviceController.FocusControl.Supported;}catch(Exception error)when(Recoverable(error)){_focusSupported=false;}
                                    StartFocusObservation();
                                    return;
                                }
                                catch (Exception e) when (Recoverable(e))
                                { last = e; _attempts.Add(new(strategy, _source.Info.MediaStreamType.ToString(), Mode?.Label, output ?? "native", false, Describe(e))); }
                            }
                        }
                        catch (Exception e) when (Recoverable(e))
                        { last = e; _attempts.Add(new(strategy, _source.Info.MediaStreamType.ToString(), Mode?.Label, "format", false, Describe(e))); }
                    }
                }
                catch (Exception e) when (Recoverable(e))
                {
                    last = e; _attempts.Add(new(strategy, null, null, "initialize", false, Describe(e)));
                    if ((uint)e.HResult == 0x80070005)
                    {
                        // Exclusive control and permission to read frames are distinct.
                        // Ask Windows for a shared reader once, only with explicit device access.
                        if (strategy == "shared" || AccessStatus(physicalId) != "Allowed") break;
                        skipExclusive = true;
                    }
                }
            }
            throw new InvalidOperationException("未收到有效摄像头画面。" + (last is null ? "" : Describe(last)), last);
        }
        catch { await StopCoreAsync(); throw; }
        finally { _gate.Release(); }
    }
    private static CaptureMode? ToMode(MediaFrameFormat format)
    {
        var v = format.VideoFormat; if (v is null || format.FrameRate.Denominator == 0) return null;
        return new($"{format.Subtype}:{v.Width}x{v.Height}@{format.FrameRate.Numerator}/{format.FrameRate.Denominator}",
            (int)v.Width, (int)v.Height, format.Subtype, (double)format.FrameRate.Numerator / format.FrameRate.Denominator);
    }
    internal static AppCapabilityAccessStatus? WebcamPermission()
    {
        try { return AppCapability.Create("webcam").CheckAccess(); }
        catch(Exception e) when(Recoverable(e)) { return null; }
    }
    internal static string? AccessStatus(string deviceId)
    {
        // Query only. Never request consent or change permissions during a retry.
        try { return DeviceAccessInformation.CreateFromId(deviceId).CurrentStatus.ToString(); }
        catch(Exception e) when(Recoverable(e)) { return null; }
    }
    public static string Describe(Exception e) => $"{e.Message.Trim()} [0x{(uint)e.HResult:X8}]";
    private async void OnFrame(MediaFrameReader reader, MediaFrameArrivedEventArgs args)
    {
        var session = Session;
        lock(_frameLock)
        {
            if(!_accept||!ReferenceEquals(reader,_reader)||_processing!=0){Interlocked.Increment(ref _dropped);return;}
            Volatile.Write(ref _processing,1);
        }
        CameraFrame? packet = null;
        try
        {
            using var reference = reader.TryAcquireLatestFrame();
            if(reference is null)return;
            Interlocked.Increment(ref _acquired);
            // Drain the reader but don't convert/copy full-resolution pixels that
            // the busy presenter cannot use. Photo pin and fallback remain native-size.
            if(Volatile.Read(ref ShouldCopyFrame)?.Invoke()==false && HasFrame)
            {Interlocked.Increment(ref _backpressureDropped);Interlocked.Increment(ref _dropped);return;}
            var video = reference?.VideoMediaFrame;
            using var software = video?.SoftwareBitmap;
            using var surface = software is null ? video?.Direct3DSurface : null;
            using var gpuCopy = surface is not null
                ? await SoftwareBitmap.CreateCopyFromSurfaceAsync(surface, BitmapAlphaMode.Ignore) : null;
            var bitmap = software ?? gpuCopy;
            if (bitmap is null || !_accept || !ReferenceEquals(reader, _reader) || session != Session) return;
            if(Mode is {} mode && (bitmap.PixelWidth!=mode.Width || bitmap.PixelHeight!=mode.Height))
                throw new InvalidOperationException("驱动返回的帧尺寸与所选原生档位不符，已停止接受画面。");
            LastPixelFormat = bitmap.BitmapPixelFormat.ToString();
            var start = Stopwatch.GetTimestamp();
            if ((long)bitmap.PixelWidth * bitmap.PixelHeight > 40_000_000) return;
            using var converted = bitmap.BitmapPixelFormat == BitmapPixelFormat.Bgra8 ? null : SoftwareBitmap.Convert(bitmap, BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore);
            var source = converted ?? bitmap;
            var size = checked(source.PixelWidth * source.PixelHeight * 4);
            var bytes = _frameBuffers.Rent(size);
            try { source.CopyToBuffer(bytes.AsBuffer(0,size)); }
            catch { _frameBuffers.Return(bytes); throw; }
            packet = new(bytes, source.PixelWidth, source.PixelHeight, session, _frameBuffers.Return);
            lock (_frameLock) { if (!_accept || session != Session) return; var old = _latest; _latest = packet.Retain(); old?.Dispose(); }
            Interlocked.Increment(ref _received);
            Interlocked.Add(ref _copyTicks, Stopwatch.GetTimestamp() - start);
            _firstFrame?.TrySetResult(true);
            FrameReady?.Invoke(packet);
        }
        catch (Exception e) when (Recoverable(e)) { if (_accept && ReferenceEquals(reader, _reader)) { _accept = false; _firstFrame?.TrySetException(e); Failed?.Invoke("视频帧读取失败：" + Describe(e)); } }
        finally { packet?.Dispose(); Volatile.Write(ref _processing, 0); }
    }
    public Task<CameraPhoto> TakePhotoAsync() => _worker.RunAsync(TakePhotoCoreAsync);
    private async Task<CameraPhoto> TakePhotoCoreAsync()
    {
        await _gate.WaitAsync();
        try
        {
            if (_capture is null || !_accept || Mode is null) throw new InvalidOperationException("请先连接相机并等待有效画面。");
            CameraFrame atShutter;
            lock (_frameLock)
            {
                var frame = _latest ?? throw new InvalidOperationException("还没有有效视频帧，请稍后再拍。");
                if (Stopwatch.GetElapsedTime(frame.Timestamp).TotalSeconds > 2) throw new InvalidOperationException("画面已停滞，未保存过期帧；请重连设备。");
                atShutter = frame.Retain();
            }
            using var heldShutterFrame=atShutter;
            var fallbackReason = "设备未提供独立拍照流";
            if (_photoPin)
            {
                try
                {
                    var best = _capture.VideoDeviceController.GetAvailableMediaStreamProperties(MediaStreamType.Photo)
                        .Where(p => p is ImageEncodingProperties i ? (long)i.Width * i.Height is > 0 and <= 40_000_000 : p is VideoEncodingProperties v && (long)v.Width * v.Height is > 0 and <= 40_000_000)
                        .OrderByDescending(p => p is ImageEncodingProperties i ? (long)i.Width * i.Height : p is VideoEncodingProperties v ? (long)v.Width * v.Height : 0).FirstOrDefault();
                    if (best is not null) await _capture.VideoDeviceController.SetMediaStreamPropertiesAsync(MediaStreamType.Photo, best);
                    using var stream = new InMemoryRandomAccessStream();
                    await _capture.CapturePhotoToStreamAsync(ImageEncodingProperties.CreatePng(), stream);
                    var decoder = await BitmapDecoder.CreateAsync(stream);
                    if ((long)decoder.PixelWidth * decoder.PixelHeight >= Mode.Pixels && (long)decoder.PixelWidth * decoder.PixelHeight <= 40_000_000 && stream.Size <= 200_000_000)
                    {
                        using var data = new DataReader(stream.GetInputStreamAt(0));
                        await data.LoadAsync((uint)stream.Size); var bytes = new byte[(int)stream.Size]; data.ReadBytes(bytes);
                        return new(bytes, null, (int)decoder.PixelWidth, (int)decoder.PixelHeight, "原生拍照流 · PNG");
                    }
                    fallbackReason = "独立拍照流不符合当前原图尺寸或安全预算";
                }
                catch (Exception e) when (Recoverable(e)) { fallbackReason = "独立拍照流不可用"; }
            }
            var pixels=GC.AllocateUninitializedArray<byte>(atShutter.Length);
            System.Buffer.BlockCopy(atShutter.Data,0,pixels,0,pixels.Length);
            return new(null, new RawPhoto(pixels,atShutter.Width,atShutter.Height), atShutter.Width, atShutter.Height, fallbackReason + "，使用快门时的原生采集帧 · PNG");
        }
        finally { _gate.Release(); }
    }
    public Task SetFocusAsync(bool locked, bool refocus = false)=>_worker.RunAsync(()=>SetFocusCoreAsync(locked,refocus));
    private async Task SetFocusCoreAsync(bool locked, bool refocus)
    {
        await _gate.WaitAsync();
        try
        {
            var control = _capture?.VideoDeviceController.FocusControl;
            if (control?.Supported != true) throw new NotSupportedException("此设备未提供系统可控对焦。");
            if (locked) await control.LockAsync();
            else { await control.UnlockAsync(); if (refocus) await control.FocusAsync(); }
            ReadBasicFocusCapabilities(); ReadFocusStatus();
        }
        finally { _gate.Release(); }
    }
    private void OnFailed(MediaCapture sender, MediaCaptureFailedEventArgs args) { if (!ReferenceEquals(sender, _capture)) return; _accept = false; Failed?.Invoke($"相机断开或采集失败：{args.Message} [0x{args.Code:X8}]。"); }
    private async Task StopCoreAsync()
    {
        StopFocusObservation();
        await StopReaderAsync();
        if (_capture is not null) { _capture.Failed -= OnFailed; _capture.Dispose(); _capture = null; }
        _source = null; _photoPin = false; _focusSupported=false;
    }
    private async Task StopReaderAsync()
    {
        lock(_frameLock){_accept = false; Interlocked.Increment(ref _session);}
        if (_reader is not null)
        {
            _reader.FrameArrived -= OnFrame;
            try { await _reader.StopAsync(); } catch (Exception e) when (Recoverable(e)) { }
            while(Volatile.Read(ref _processing)!=0)await Task.Delay(1);
            _reader.Dispose(); _reader = null;
        }
        lock (_frameLock) { _latest?.Dispose(); _latest = null; }
        _frameBuffers.Clear();
    }
    public async ValueTask DisposeAsync(){await _worker.RunAsync(StopWithGateAsync);await _worker.DisposeAsync();}
    private static bool Recoverable(Exception e) => e is not OperationCanceledException and not OutOfMemoryException and not StackOverflowException and not AccessViolationException;
}


public sealed record CameraAttempt(string Strategy, string? Source, string? Mode, string Output, bool Success, string? Error);
