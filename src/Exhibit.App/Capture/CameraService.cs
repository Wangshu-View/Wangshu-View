using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using Exhibit.Core;
using Windows.Devices.Enumeration;
using Windows.Foundation;
using Windows.Graphics.DirectX.Direct3D11;
using Windows.Graphics.Imaging;
using Windows.Media.Capture;
using Windows.Media.Capture.Frames;
using Windows.Media.Devices;
using Windows.Media.MediaProperties;
using Windows.Security.Authorization.AppCapabilityAccess;
using Windows.Storage.Streams;

namespace Exhibit.App.Capture;

public sealed class CameraService : IAsyncDisposable
{
	private static readonly SemaphoreSlim EnumerationGate = new SemaphoreSlim(1, 1);

	private static IReadOnlyList<CameraDevice>? _deviceCache;

	private static IReadOnlyList<MediaFrameSourceGroup>? _groupCache;

	private static long _enumerationTicks;

	private static Task<IReadOnlyList<CameraDevice>>? _enumerationTask;

	private static Task? _prewarmTask;

	private static readonly ConcurrentDictionary<string, string?> ReaderOutputByDevice = new ConcurrentDictionary<string, string?>();

	private const double EnumerationCacheSeconds = 4.0;

	private const double GroupCacheSeconds = 15.0;

	private readonly SemaphoreSlim _gate = new SemaphoreSlim(1, 1);

	private readonly CameraWorker _worker = new CameraWorker();

	private readonly object _frameLock = new object();

	private readonly FrameBufferPool _frameBuffers = new FrameBufferPool();

	private MediaCapture? _capture;

	private MediaFrameReader? _reader;

	private MediaFrameSource? _source;

	private CameraFrame? _latest;

	private volatile bool _accept;

	private bool _photoPin;

	private TaskCompletionSource<bool>? _firstFrame;

	private readonly List<CameraAttempt> _attempts = new List<CameraAttempt>();

	private int _processing;

	private long _session;

	private long _received;

	private long _dropped;

	private long _copyTicks;

	private long _acquired;

	private long _backpressureDropped;

	internal Func<bool>? ShouldCopyFrame;

	private volatile bool _focusSupported;

	private DispatcherTimer? _focusTimer;

	private CameraFocusStatus _focusStatus = new CameraFocusStatus(Connected: false, ControlSupported: false, null);

	private bool _manualFocusSupported;

	private bool _autoFocusSupported;

	private bool? _focusAutomatic;

	public IReadOnlyList<CameraAttempt> Attempts => _attempts.ToArray();

	public string ConnectionPath { get; private set; } = "";

	public bool SharedReadOnly { get; private set; }

	public long Acquired => Interlocked.Read(ref _acquired);

	public long BackpressureDropped => Interlocked.Read(ref _backpressureDropped);

	public IReadOnlyList<CaptureMode> Modes { get; private set; } = Array.Empty<CaptureMode>();

	public CaptureMode? Mode { get; private set; }

	public string ReaderOutput { get; private set; } = "";

	public string LastPixelFormat { get; private set; } = "";

	public long Session => Interlocked.Read(ref _session);

	public long Received => Interlocked.Read(ref _received);

	public long Dropped => Interlocked.Read(ref _dropped);

	public double CopyMilliseconds
	{
		get
		{
			if (Received != 0L)
			{
				return (double)Interlocked.Read(ref _copyTicks) * 1000.0 / (double)Stopwatch.Frequency / (double)Received;
			}
			return 0.0;
		}
	}

	public bool HasFrame
	{
		get
		{
			lock (_frameLock)
			{
				return _latest != null;
			}
		}
	}

	public bool HasFreshFrame
	{
		get
		{
			lock (_frameLock)
			{
				int result;
				if (_accept)
				{
					CameraFrame latest = _latest;
					if (latest != null)
					{
						result = ((Stopwatch.GetElapsedTime(latest.Timestamp).TotalSeconds < 2.0) ? 1 : 0);
						goto IL_0046;
					}
				}
				result = 0;
				goto IL_0046;
				IL_0046:
				return (byte)result != 0;
			}
		}
	}

	public bool FocusSupported => _focusSupported;

	public CameraFocusStatus FocusStatus => Volatile.Read(ref _focusStatus);

	public event Action<CameraFrame>? FrameReady;

	public event Action<string>? Failed;

	public event Action<CameraFocusStatus>? FocusStatusChanged;

	private MediaDeviceControl? Control(string key)
	{
		switch (key)
		{
		case "brightness":
		{
			MediaCapture? capture2 = _capture;
			return (capture2 != null) ? capture2.VideoDeviceController.Brightness : null;
		}
		case "contrast":
		{
			MediaCapture? capture4 = _capture;
			return (capture4 != null) ? capture4.VideoDeviceController.Contrast : null;
		}
		case "exposure":
		{
			MediaCapture? capture3 = _capture;
			return (capture3 != null) ? capture3.VideoDeviceController.Exposure : null;
		}
		case "whiteBalance":
		{
			MediaCapture? capture5 = _capture;
			return (capture5 != null) ? capture5.VideoDeviceController.WhiteBalance : null;
		}
		case "focus":
		{
			MediaCapture? capture = _capture;
			return (capture != null) ? capture.VideoDeviceController.Focus : null;
		}
		default:
			return null;
		}
	}

	public Task<IReadOnlyList<CameraAdjustment>> GetAdjustmentsAsync()
	{
		return _worker.RunAsync(GetAdjustmentsCoreAsync);
	}

	private async Task<IReadOnlyList<CameraAdjustment>> GetAdjustmentsCoreAsync()
	{
		await _gate.WaitAsync();
		try
		{
			List<CameraAdjustment> list = new List<CameraAdjustment>();
			if (SharedReadOnly)
			{
				return list;
			}
			(string, string)[] array = new (string, string)[5]
			{
				("brightness", "亮度"),
				("contrast", "对比度"),
				("exposure", "曝光"),
				("whiteBalance", "白平衡"),
				("focus", "焦距")
			};
			double value = default;
			bool flag = default;
			for (int i = 0; i < array.Length; i++)
			{
				var (key, name) = array[i];
				try
				{
					MediaDeviceControl val = Control(key);
					MediaDeviceControlCapabilities val2 = ((val != null) ? val.Capabilities : null);
					if (val2 != null && val2.Supported && val.TryGetValue(out value))
					{
						bool automatic = val.TryGetAuto(out flag) & flag;
						list.Add(new CameraAdjustment(key, name, val2.Min, val2.Max, val2.Step, val2.Default, value, val2.AutoModeSupported, automatic));
					}
				}
				catch (Exception e) when (Recoverable(e))
				{
				}
			}
			return list;
		}
		finally
		{
			_gate.Release();
		}
	}

	public Task SetAdjustmentAsync(string key, CameraParameter value)
	{
		return _worker.RunAsync(() => SetAdjustmentCoreAsync(key, value));
	}

	private async Task SetAdjustmentCoreAsync(string key, CameraParameter value)
	{
		await _gate.WaitAsync();
		try
		{
			MediaDeviceControl val = Control(key);
			if (SharedReadOnly || val == null || !val.Capabilities.Supported)
			{
				throw new NotSupportedException("当前设备未提供此参数的控制权。");
			}
			if (val.Capabilities.AutoModeSupported && !val.TrySetAuto(value.Automatic))
			{
				throw new InvalidOperationException("设备没有接受自动参数设置。");
			}
			if (!value.Automatic)
			{
				MediaDeviceControlCapabilities capabilities = val.Capabilities;
				double num = Math.Clamp(value.Value, capabilities.Min, capabilities.Max);
				if (capabilities.Step > 0.0)
				{
					num = Math.Clamp(capabilities.Min + Math.Round((num - capabilities.Min) / capabilities.Step) * capabilities.Step, capabilities.Min, capabilities.Max);
				}
				if (!val.TrySetValue(num))
				{
					throw new InvalidOperationException("设备没有接受此参数值。");
				}
			}
			if (key == "focus")
			{
				ReadBasicFocusCapabilities();
				ReadFocusStatus();
			}
		}
		finally
		{
			_gate.Release();
		}
	}

	public Task StopAsync()
	{
		return _worker.RunAsync(StopWithGateAsync);
	}

	private async Task StopWithGateAsync()
	{
		await _gate.WaitAsync();
		try
		{
			await StopCoreAsync();
		}
		finally
		{
			_gate.Release();
		}
	}

	internal void PublishDiagnosticFrame(CameraFrame frame)
	{
		FrameReady?.Invoke(frame);
	}

	/// <summary>应用启动时并行预热摄像头枚举，避免首次进入实况才付出 WinRT 设备枚举的冷启动耗时。</summary>
	internal static Task PrewarmAsync()
	{
		Task? prewarmTask = _prewarmTask;
		if (prewarmTask == null)
		{
			prewarmTask = Task.Run(async () =>
			{
				try
				{
					await EnumerateAsync(forceRefresh: true);
				}
				catch (Exception)
				{
				}
			});
			_prewarmTask = prewarmTask;
		}
		return prewarmTask;
	}

	public static Task<IReadOnlyList<CameraDevice>> EnumerateAsync(bool forceRefresh = false)
	{
		if (!forceRefresh && _deviceCache != null && _groupCache != null && Stopwatch.GetElapsedTime(_enumerationTicks).TotalSeconds < EnumerationCacheSeconds)
		{
			return Task.FromResult(_deviceCache);
		}
		Task<IReadOnlyList<CameraDevice>> task = _enumerationTask;
		if (task != null && !task.IsCompleted)
		{
			return task;
		}
		task = EnumerateCoreAsync(forceRefresh);
		_enumerationTask = task;
		return task;
	}

	private static async Task<IReadOnlyList<CameraDevice>> EnumerateCoreAsync(bool forceRefresh)
	{
		await EnumerationGate.WaitAsync().ConfigureAwait(continueOnCapturedContext: false);
		try
		{
			if (!forceRefresh && _deviceCache != null && _groupCache != null && Stopwatch.GetElapsedTime(_enumerationTicks).TotalSeconds < EnumerationCacheSeconds)
			{
				return _deviceCache;
			}
			await RefreshEnumerationCoreAsync().ConfigureAwait(continueOnCapturedContext: false);
			return _deviceCache ?? (IReadOnlyList<CameraDevice>)Array.Empty<CameraDevice>();
		}
		finally
		{
			EnumerationGate.Release();
		}
	}

	private static async Task RefreshEnumerationCoreAsync()
	{
		DeviceInformationCollection result = await DeviceInformation.FindAllAsync((DeviceClass)4).AsTask().ConfigureAwait(continueOnCapturedContext: false);
		List<CameraDevice> devices = ((IEnumerable<DeviceInformation>)result).Select((DeviceInformation d) => new CameraDevice(d.Id, d.Name)).ToList();
		IReadOnlyList<MediaFrameSourceGroup> groups = Array.Empty<MediaFrameSourceGroup>();
		try
		{
			groups = await MediaFrameSourceGroup.FindAllAsync().AsTask().ConfigureAwait(continueOnCapturedContext: false);
		}
		catch (Exception e) when (Recoverable(e))
		{
		}
		foreach (MediaFrameSourceGroup group in groups)
		{
			if (!group.SourceInfos.Any((MediaFrameSourceInfo s) =>
			{
				return (int)s.SourceKind == 1;
			}))
			{
				continue;
			}
			int num = devices.FindIndex((CameraDevice d) => group.SourceInfos.Any((MediaFrameSourceInfo s) =>
			{
				DeviceInformation deviceInformation = s.DeviceInformation;
				return ((deviceInformation != null) ? deviceInformation.Id : null) == d.Id;
			}));
			if (num >= 0)
			{
				CameraDevice cameraDevice = devices[num];
				devices[num] = cameraDevice with
				{
					Aliases = (cameraDevice.Aliases ?? Array.Empty<string>()).Append(group.Id).Distinct().ToArray()
				};
			}
			else
			{
				devices.Add(new CameraDevice(group.Id, group.DisplayName));
			}
		}
		_groupCache = groups;
		_deviceCache = devices;
		_enumerationTicks = Stopwatch.GetTimestamp();
	}

	private static async Task<IReadOnlyList<MediaFrameSourceGroup>> GetSourceGroupsAsync(bool forceRefresh = false)
	{
		await EnumerationGate.WaitAsync().ConfigureAwait(continueOnCapturedContext: false);
		try
		{
			if (!forceRefresh && _groupCache != null && Stopwatch.GetElapsedTime(_enumerationTicks).TotalSeconds < GroupCacheSeconds)
			{
				return _groupCache;
			}
			await RefreshEnumerationCoreAsync().ConfigureAwait(continueOnCapturedContext: false);
			return _groupCache ?? (IReadOnlyList<MediaFrameSourceGroup>)Array.Empty<MediaFrameSourceGroup>();
		}
		finally
		{
			EnumerationGate.Release();
		}
	}

	private static MediaFrameSourceGroup? FindGroup(IReadOnlyList<MediaFrameSourceGroup> groups, string deviceId)
	{
		return groups.FirstOrDefault((MediaFrameSourceGroup g) => g.Id == deviceId || g.SourceInfos.Any((MediaFrameSourceInfo s) =>
		{
			DeviceInformation deviceInformation = s.DeviceInformation;
			return ((deviceInformation != null) ? deviceInformation.Id : null) == deviceId;
		}));
	}

	public Task StartAsync(string deviceId, string? modeId = null, CancellationToken cancellationToken = default(CancellationToken))
	{
		return _worker.RunAsync(() => StartOnWorkerAsync(deviceId, modeId, cancellationToken));
	}

	private async Task StartOnWorkerAsync(string deviceId, string? modeId, CancellationToken cancellationToken)
	{
		await _gate.WaitAsync();
		try
		{
			await StopCoreAsync();
			_attempts.Clear();
			Modes = Array.Empty<CaptureMode>();
			Mode = null;
			ReaderOutput = "";
			LastPixelFormat = "";
			IReadOnlyList<MediaFrameSourceGroup> source;
			try
			{
				source = await GetSourceGroupsAsync();
			}
			catch (Exception e) when (Recoverable(e))
			{
				source = Array.Empty<MediaFrameSourceGroup>();
				_attempts.Add(new CameraAttempt("enumerate", null, null, "groups", Success: false, Describe(e)));
			}
			MediaFrameSourceGroup? group = FindGroup(source, deviceId);
			if (group == null)
			{
				try
				{
					source = await GetSourceGroupsAsync(forceRefresh: true);
					group = FindGroup(source, deviceId);
				}
				catch (Exception e) when (Recoverable(e))
				{
				}
			}
			string physicalId = ((group != null) ? group.SourceInfos.Select((MediaFrameSourceInfo s) =>
			{
				DeviceInformation deviceInformation = s.DeviceInformation;
				return (deviceInformation == null) ? null : deviceInformation.Id;
			}).FirstOrDefault((string id) => id != null) : null) ?? deviceId;
			Exception last = null;
			CaptureMode desiredMode = null;
			bool skipExclusive = false;
			string[] array = new string[3] { "device", "group", "shared" };
			TaskAwaiter taskAwaiter4 = default;
			TaskAwaiter<MediaFrameReader> taskAwaiter6 = default;
			TaskAwaiter<MediaFrameReaderStartStatus> taskAwaiter8 = default;
			foreach (string strategy in array)
			{
				cancellationToken.ThrowIfCancellationRequested();
				if (strategy == "group" && ((group == null) | skipExclusive))
				{
					continue;
				}
				await StopCoreAsync();
				try
				{
					MediaCapture capture = (_capture = new MediaCapture());
					capture.Failed += OnFailed;
					SharedReadOnly = strategy == "shared";
					MediaCaptureInitializationSettings val = new MediaCaptureInitializationSettings
					{
						StreamingCaptureMode = (StreamingCaptureMode)2,
						MemoryPreference = (MediaCaptureMemoryPreference)1,
						SharingMode = (MediaCaptureSharingMode)(SharedReadOnly ? 1 : 0)
					};
					cancellationToken.ThrowIfCancellationRequested();
					if (strategy == "group")
					{
						val.SourceGroup = group;
					}
					else
					{
						val.VideoDeviceId = physicalId;
					}
					await capture.InitializeAsync(val);
					ConnectionPath = strategy;
					MediaFrameSource[] source2 = capture.FrameSources.Values.Where((MediaFrameSource s) =>
					{
						bool flag = (int)s.Info.SourceKind == 1;
						if (flag)
						{
							MediaStreamType mediaStreamType = s.Info.MediaStreamType;
							bool flag2 = (int)mediaStreamType <= 1;
							flag = flag2;
						}
						return flag;
					}).ToArray();
					(MediaFrameSource, MediaFrameFormat, CaptureMode)[] source3 = source2.SelectMany((MediaFrameSource val2) => val2.SupportedFormats.Select((MediaFrameFormat format) => (Source: val2, Format: format, Mode: ToMode(format)))).Where(((MediaFrameSource Source, MediaFrameFormat Format, CaptureMode Mode) c) =>
					{
						CaptureMode item = c.Mode;
						return (object)item != null && item.Pixels > 0 && item.Fps > 0.0;
					}).ToArray();
					Modes = CapturePolicy.Rank(source3.Select(((MediaFrameSource Source, MediaFrameFormat Format, CaptureMode Mode) c) => c.Mode)).DistinctBy((CaptureMode m) => m.Id).ToArray();
					if (SharedReadOnly && (object)desiredMode == null && string.IsNullOrEmpty(modeId))
					{
						CaptureMode[] active = (from s in source2
							select s.CurrentFormat into f
							where f != null
							select ToMode(f)).OfType<CaptureMode>().ToArray();
						desiredMode = Modes.FirstOrDefault((CaptureMode m) => active.Any((CaptureMode a) => a.Id == m.Id));
					}
					CaptureMode target = (((object)desiredMode == null) ? (Modes.FirstOrDefault((CaptureMode m) => m.Id == modeId) ?? Modes.FirstOrDefault()) : Modes.FirstOrDefault((CaptureMode m) => m.Width == desiredMode.Width && m.Height == desiredMode.Height)) ?? throw new NotSupportedException("设备未提供可连续读取的彩色视频档位。");
					if ((object)desiredMode == null)
					{
						desiredMode = target;
					}
					if (target.Pixels > 40000000)
					{
						throw new NotSupportedException("此档位超过4000万像素安全预算，请明确选择其他原生档位；不会自动降低分辨率。");
					}
					(MediaFrameSource, MediaFrameFormat, CaptureMode)[] array2 = source3.Where(((MediaFrameSource Source, MediaFrameFormat Format, CaptureMode Mode) c) => c.Mode.Width == target.Width && c.Mode.Height == target.Height).OrderByDescending(((MediaFrameSource Source, MediaFrameFormat Format, CaptureMode Mode) c) => c.Mode.Id == target.Id).ThenByDescending(((MediaFrameSource Source, MediaFrameFormat Format, CaptureMode Mode) c) => c.Mode.Compressed)
						.ThenBy(((MediaFrameSource Source, MediaFrameFormat Format, CaptureMode Mode) c) =>
						{
							return ((int)c.Source.Info.MediaStreamType > 0) ? 1 : 0;
						})
						.ThenByDescending(((MediaFrameSource Source, MediaFrameFormat Format, CaptureMode Mode) c) => Math.Min(c.Mode.Fps, 30.0))
						.ToArray();
					int readerAttempts = 0;
					(MediaFrameSource Source, MediaFrameFormat Format, CaptureMode Mode)[] array3 = array2;
					for (int num2 = 0; num2 < array3.Length; num2++)
					{
						(MediaFrameSource, MediaFrameFormat, CaptureMode) tuple = array3[num2];
						if (readerAttempts >= 4)
						{
							break;
						}
						(_source, _, Mode) = tuple;
						try
						{
							if (!SharedReadOnly)
							{
								await _source.SetFormatAsync(tuple.Item2);
							}
							VideoMediaFrameFormat videoFormat = _source.CurrentFormat.VideoFormat;
							if (videoFormat.Width != target.Width || videoFormat.Height != target.Height)
							{
								throw new InvalidOperationException("驱动未接受所选原生分辨率。");
							}
							if (SharedReadOnly)
							{
								Mode = ToMode(_source.CurrentFormat);
							}
							List<string?> list = new List<string?>
							{
								null,
								MediaEncodingSubtypes.Bgra8,
								MediaEncodingSubtypes.Argb32,
								MediaEncodingSubtypes.Nv12
							};
							if (ReaderOutputByDevice.TryGetValue(physicalId, out string? cachedOutput) && list.Remove(cachedOutput))
							{
								list.Insert(0, cachedOutput);
							}
							string?[] array4 = list.ToArray();
							foreach (string output in array4)
							{
								cancellationToken.ThrowIfCancellationRequested();
								int num4 = readerAttempts + 1;
								readerAttempts = num4;
								if (num4 > 4)
								{
									break;
								}
								try
								{
									await StopReaderAsync();
									MediaFrameReader result;
									if (output == null)
									{
										result = await capture.CreateFrameReaderAsync(_source);
									}
									else
									{
										result = await capture.CreateFrameReaderAsync(_source, output);
									}
									_reader = result;
									_reader.AcquisitionMode = (MediaFrameReaderAcquisitionMode)0;
									Interlocked.Increment(ref _session);
									Interlocked.Exchange(ref _received, 0L);
									Interlocked.Exchange(ref _dropped, 0L);
									Interlocked.Exchange(ref _copyTicks, 0L);
									Interlocked.Exchange(ref _acquired, 0L);
									Interlocked.Exchange(ref _backpressureDropped, 0L);
									_firstFrame = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
									_reader.FrameArrived += OnFrame;
									_accept = true;
									ReaderOutput = output ?? "native";
									MediaFrameReaderStartStatus result2 = await _reader.StartAsync();
									if ((int)result2 != 0)
									{
										throw new InvalidOperationException(((object)result2/*cast due to constrained. prefix*/).ToString());
									}
									await _firstFrame.Task.WaitAsync(TimeSpan.FromSeconds(4L), cancellationToken);
									_attempts.Add(new CameraAttempt(strategy, ((object)_source.Info.MediaStreamType/*cast due to constrained. prefix*/).ToString(), Mode?.Label, ReaderOutput, Success: true, null));
									ReaderOutputByDevice[physicalId] = output;
									_photoPin = !SharedReadOnly;
									try
									{
										_focusSupported = !SharedReadOnly && capture.VideoDeviceController.FocusControl.Supported;
									}
									catch (Exception e2) when (Recoverable(e2))
									{
										_focusSupported = false;
									}
									StartFocusObservation();
									return;
								}
								catch (Exception ex) when (Recoverable(ex))
								{
									last = ex;
									_attempts.Add(new CameraAttempt(strategy, ((object)_source.Info.MediaStreamType/*cast due to constrained. prefix*/).ToString(), Mode?.Label, output ?? "native", Success: false, Describe(ex)));
								}
							}
						}
						catch (Exception ex2) when (Recoverable(ex2))
						{
							last = ex2;
							_attempts.Add(new CameraAttempt(strategy, ((object)_source.Info.MediaStreamType/*cast due to constrained. prefix*/).ToString(), Mode?.Label, "format", Success: false, Describe(ex2)));
						}
					}
				}
				catch (Exception ex3) when (Recoverable(ex3))
				{
					last = ex3;
					_attempts.Add(new CameraAttempt(strategy, null, null, "initialize", Success: false, Describe(ex3)));
					if (ex3.HResult == -2147024891)
					{
						if (strategy == "shared" || AccessStatus(physicalId) != "Allowed")
						{
							break;
						}
						skipExclusive = true;
					}
				}
			}
			throw new InvalidOperationException("未收到有效摄像头画面。" + ((last == null) ? "" : Describe(last)), last);
		}
		catch
		{
			await StopCoreAsync();
			throw;
		}
		finally
		{
			_gate.Release();
		}
	}

	private static CaptureMode? ToMode(MediaFrameFormat format)
	{
		VideoMediaFrameFormat videoFormat = format.VideoFormat;
		if (videoFormat == null || format.FrameRate.Denominator == 0)
		{
			return null;
		}
		return new CaptureMode($"{format.Subtype}:{videoFormat.Width}x{videoFormat.Height}@{format.FrameRate.Numerator}/{format.FrameRate.Denominator}", (int)videoFormat.Width, (int)videoFormat.Height, format.Subtype, (double)format.FrameRate.Numerator / (double)format.FrameRate.Denominator);
	}

	internal static AppCapabilityAccessStatus? WebcamPermission()
	{
		try
		{
			return AppCapability.Create("webcam").CheckAccess();
		}
		catch (Exception e) when (Recoverable(e))
		{
			return null;
		}
	}

	internal static string? AccessStatus(string deviceId)
	{
		try
		{
			return ((object)DeviceAccessInformation.CreateFromId(deviceId).CurrentStatus/*cast due to constrained. prefix*/).ToString();
		}
		catch (Exception e) when (Recoverable(e))
		{
			return null;
		}
	}

	public static string Describe(Exception e)
	{
		return $"{e.Message.Trim()} [0x{(uint)e.HResult:X8}]";
	}

	private async void OnFrame(MediaFrameReader reader, MediaFrameArrivedEventArgs args)
	{
		long session = Session;
		lock (_frameLock)
		{
			if (!_accept || reader != _reader || _processing != 0)
			{
				Interlocked.Increment(ref _dropped);
				return;
			}
			Volatile.Write(ref _processing, 1);
		}
		CameraFrame packet = null;
		try
		{
			MediaFrameReference reference = reader.TryAcquireLatestFrame();
			try
			{
				if (reference == null)
				{
					return;
				}
				Interlocked.Increment(ref _acquired);
				Func<bool>? func = Volatile.Read(ref ShouldCopyFrame);
				if (func != null && !func() && HasFrame)
				{
					Interlocked.Increment(ref _backpressureDropped);
					Interlocked.Increment(ref _dropped);
					return;
				}
				VideoMediaFrame val = ((reference != null) ? reference.VideoMediaFrame : null);
				SoftwareBitmap software = ((val != null) ? val.SoftwareBitmap : null);
				try
				{
					IDirect3DSurface surface;
					if (software != null)
					{
						surface = null;
					}
					else
					{
						surface = ((val != null) ? val.Direct3DSurface : null);
					}
					try
					{
						SoftwareBitmap val2;
						if (surface != null)
						{
							val2 = await SoftwareBitmap.CreateCopyFromSurfaceAsync(surface, (BitmapAlphaMode)2);
						}
						else
						{
							val2 = null;
						}
						SoftwareBitmap val3 = val2;
						try
						{
							SoftwareBitmap val4 = software ?? val3;
							if (val4 == null || !_accept || reader != _reader || session != Session)
							{
								return;
							}
							CaptureMode mode = Mode;
							if ((object)mode != null && (val4.PixelWidth != mode.Width || val4.PixelHeight != mode.Height))
							{
								throw new InvalidOperationException("驱动返回的帧尺寸与所选原生档位不符，已停止接受画面。");
							}
							LastPixelFormat = ((object)val4.BitmapPixelFormat/*cast due to constrained. prefix*/).ToString();
							long timestamp = Stopwatch.GetTimestamp();
							if ((long)val4.PixelWidth * (long)val4.PixelHeight > 40000000)
							{
								return;
							}
							SoftwareBitmap val5 = (((int)val4.BitmapPixelFormat == 87) ? null : SoftwareBitmap.Convert(val4, (BitmapPixelFormat)87, (BitmapAlphaMode)2));
							try
							{
								SoftwareBitmap val6 = val5 ?? val4;
								int num = checked(val6.PixelWidth * val6.PixelHeight * 4);
								byte[] array = _frameBuffers.Rent(num);
								try
								{
									val6.CopyToBuffer(WindowsRuntimeBufferExtensions.AsBuffer(array, 0, num));
								}
								catch
								{
									_frameBuffers.Return(array);
									throw;
								}
								packet = new CameraFrame(array, val6.PixelWidth, val6.PixelHeight, session, _frameBuffers.Return);
								lock (_frameLock)
								{
									if (!_accept || session != Session)
									{
										return;
									}
									CameraFrame? latest = _latest;
									_latest = packet.Retain();
									latest?.Dispose();
								}
								Interlocked.Increment(ref _received);
								Interlocked.Add(ref _copyTicks, Stopwatch.GetTimestamp() - timestamp);
								_firstFrame?.TrySetResult(result: true);
								FrameReady?.Invoke(packet);
							}
							finally
							{
								((IDisposable)val5)?.Dispose();
							}
						}
						finally
						{
							((IDisposable)val3)?.Dispose();
						}
					}
					finally
					{
						((IDisposable)surface)?.Dispose();
					}
				}
				finally
				{
					((IDisposable)software)?.Dispose();
				}
			}
			finally
			{
				((IDisposable)reference)?.Dispose();
			}
		}
		catch (Exception ex) when (Recoverable(ex))
		{
			if (_accept && reader == _reader)
			{
				_accept = false;
				_firstFrame?.TrySetException(ex);
				Failed?.Invoke("视频帧读取失败：" + Describe(ex));
			}
		}
		finally
		{
			packet?.Dispose();
			Volatile.Write(ref _processing, 0);
		}
	}

	public Task<CameraPhoto> TakePhotoAsync()
	{
		return _worker.RunAsync(TakePhotoCoreAsync);
	}

	private async Task<CameraPhoto> TakePhotoCoreAsync()
	{
		await _gate.WaitAsync();
		try
		{
			if (_capture == null || !_accept || (object)Mode == null)
			{
				throw new InvalidOperationException("请先连接相机并等待有效画面。");
			}
			CameraFrame atShutter;
			lock (_frameLock)
			{
				CameraFrame cameraFrame = _latest ?? throw new InvalidOperationException("还没有有效视频帧，请稍后再拍。");
				if (Stopwatch.GetElapsedTime(cameraFrame.Timestamp).TotalSeconds > 2.0)
				{
					throw new InvalidOperationException("画面已停滞，未保存过期帧；请重连设备。");
				}
				atShutter = cameraFrame.Retain();
			}
			using (atShutter)
			{
				// 直接从最近一帧原生采集缓冲复制像素：避免 CapturePhotoToStreamAsync 的 PNG 编码与二次解码，
				// 拍照耗时从约 1 秒降到几十毫秒，分辨率与实况原生档位一致。
				byte[] array = GC.AllocateUninitializedArray<byte>(atShutter.Length);
				System.Buffer.BlockCopy(atShutter.Data, 0, array, 0, array.Length);
				return new CameraPhoto(null, new RawPhoto(array, atShutter.Width, atShutter.Height), atShutter.Width, atShutter.Height, "实时画面原生帧 · PNG");
			}
		}
		finally
		{
			_gate.Release();
		}
	}

	public Task SetFocusAsync(bool locked, bool refocus = false)
	{
		return _worker.RunAsync(() => SetFocusCoreAsync(locked, refocus));
	}

	private async Task SetFocusCoreAsync(bool locked, bool refocus)
	{
		await _gate.WaitAsync();
		try
		{
			MediaCapture? capture = _capture;
			FocusControl control = ((capture != null) ? capture.VideoDeviceController.FocusControl : null);
			if (control == null || !control.Supported)
			{
				throw new NotSupportedException("此设备未提供系统可控对焦。");
			}
			TaskAwaiter taskAwaiter2 = default;
			if (locked)
			{
				await control.LockAsync();
			}
			else
			{
				await control.UnlockAsync();
				if (refocus)
				{
					await control.FocusAsync();
				}
			}
			ReadBasicFocusCapabilities();
			ReadFocusStatus();
		}
		finally
		{
			_gate.Release();
		}
	}

	private void OnFailed(MediaCapture sender, MediaCaptureFailedEventArgs args)
	{
		if (sender == _capture)
		{
			_accept = false;
			Failed?.Invoke($"相机断开或采集失败：{args.Message} [0x{args.Code:X8}]。");
		}
	}

	private async Task StopCoreAsync()
	{
		StopFocusObservation();
		await StopReaderAsync();
		if (_capture != null)
		{
			_capture.Failed -= OnFailed;
			_capture.Dispose();
			_capture = null;
		}
		_source = null;
		_photoPin = false;
		_focusSupported = false;
	}

	private async Task StopReaderAsync()
	{
		lock (_frameLock)
		{
			_accept = false;
			Interlocked.Increment(ref _session);
		}
		if (_reader != null)
		{
			_reader.FrameArrived -= OnFrame;
			try
			{
				await _reader.StopAsync();
			}
			catch (Exception e) when (Recoverable(e))
			{
			}
			while (Volatile.Read(ref _processing) != 0)
			{
				await Task.Delay(1);
			}
			_reader.Dispose();
			_reader = null;
		}
		lock (_frameLock)
		{
			_latest?.Dispose();
			_latest = null;
		}
		_frameBuffers.Clear();
	}

	public async ValueTask DisposeAsync()
	{
		await _worker.RunAsync(StopWithGateAsync);
		await _worker.DisposeAsync();
	}

	private static bool Recoverable(Exception e)
	{
		if (!(e is OperationCanceledException) && !(e is OutOfMemoryException) && !(e is StackOverflowException))
		{
			return !(e is AccessViolationException);
		}
		return false;
	}

	private void StartFocusObservation()
	{
		StopFocusObservation();
		ReadBasicFocusCapabilities();
		ReadFocusStatus();
		if (_accept && FocusStatus.State.HasValue && FocusStatus.Error == null)
		{
			_focusTimer = new DispatcherTimer((DispatcherPriority)4)
			{
				Interval = TimeSpan.FromMilliseconds(250L)
			};
			_focusTimer.Tick += FocusTick;
			_focusTimer.Start();
		}
	}

	private void FocusTick(object? sender, EventArgs e)
	{
		if (!_accept)
		{
			StopFocusObservation();
			return;
		}
		ReadFocusStatus();
		if (FocusStatus.Error != null)
		{
			DispatcherTimer? focusTimer = _focusTimer;
			if (focusTimer != null)
			{
				focusTimer.Stop();
			}
		}
	}

	private void ReadFocusStatus()
	{
		try
		{
			MediaCapture? capture = _capture;
			FocusControl val = ((capture != null) ? capture.VideoDeviceController.FocusControl : null);
			PublishFocusStatus(WithBasicFocus((val != null && val.Supported) ? new CameraFocusStatus(_accept, _focusSupported, val.FocusState, val.FocusChangedSupported, val.WaitForFocusSupported) : new CameraFocusStatus(_accept, ControlSupported: false, null)));
		}
		catch (Exception e) when (Recoverable(e))
		{
			PublishFocusStatus(WithBasicFocus(new CameraFocusStatus(_accept, _focusSupported, null, ChangesSupported: false, WaitSupported: false, Describe(e))));
		}
	}

	private CameraFocusStatus WithBasicFocus(CameraFocusStatus status)
	{
		return status with
		{
			ManualControlSupported = _manualFocusSupported,
			AutoControlSupported = _autoFocusSupported,
			Automatic = _focusAutomatic
		};
	}

	private void ReadBasicFocusCapabilities()
	{
		_manualFocusSupported = (_autoFocusSupported = false);
		_focusAutomatic = null;
		try
		{
			MediaCapture? capture = _capture;
			MediaDeviceControl val = ((capture != null) ? capture.VideoDeviceController.Focus : null);
			if (val != null && val.Capabilities.Supported)
			{
				_manualFocusSupported = !SharedReadOnly;
				_autoFocusSupported = !SharedReadOnly && val.Capabilities.AutoModeSupported;
				bool value = default;
				if (val.TryGetAuto(out value))
				{
					_focusAutomatic = value;
				}
			}
		}
		catch (Exception e) when (Recoverable(e))
		{
		}
	}

	private void PublishFocusStatus(CameraFocusStatus status)
	{
		if (!(status == FocusStatus))
		{
			Volatile.Write(ref _focusStatus, status);
			FocusStatusChanged?.Invoke(status);
		}
	}

	private void StopFocusObservation()
	{
		DispatcherTimer focusTimer = _focusTimer;
		if (focusTimer != null)
		{
			focusTimer.Stop();
			focusTimer.Tick -= FocusTick;
			_focusTimer = null;
		}
		_manualFocusSupported = (_autoFocusSupported = false);
		_focusAutomatic = null;
		PublishFocusStatus(new CameraFocusStatus(Connected: false, ControlSupported: false, null));
	}

	public Task RefocusForCalibrationAsync(Action<long> started, CancellationToken ct)
	{
		return _worker.RunAsync(async () =>
		{
			await _gate.WaitAsync(ct);
			try
			{
				MediaCapture? capture = _capture;
				FocusControl control = ((capture != null) ? capture.VideoDeviceController.FocusControl : null);
				if (_accept && _focusSupported)
				{
					if (control != null && control.Supported)
					{
						await WindowsRuntimeSystemExtensions.AsTask(control.UnlockAsync(), ct);
						ct.ThrowIfCancellationRequested();
						started(Stopwatch.GetTimestamp());
						await WindowsRuntimeSystemExtensions.AsTask(control.FocusAsync(), ct);
						ReadFocusStatus();
						return;
					}
				}
				throw new NotSupportedException("设备未提供可控对焦，可改用人工计时。");
			}
			finally
			{
				_gate.Release();
			}
		});
	}
}
