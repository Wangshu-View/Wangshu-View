using System.Runtime.InteropServices;
using System.Text;
using Exhibit.App.Preferences;
namespace Exhibit.App.Audio;

public enum SoundCue { Shutter, Page }
public sealed record SoundDevice(string Id, string Name, uint NativeId);

/// <summary>Short original synthesized cues. One voice, no accumulating playback queue.</summary>
public static class SoundFeedback
{
    private static readonly SemaphoreSlim Voice = new(1, 1);
    private static readonly IReadOnlyDictionary<SoundCue, byte[]> Samples = Enum.GetValues<SoundCue>().ToDictionary(c => c, CreatePcm);
    public static string? LastError { get; private set; }
    public static void Play(SoundCue cue)
    {
        var settings = PresentationSettings.Current;
        if (settings.SoundEnabled && settings.OutputDevice is not null)
            _ = PlayAsync(cue, settings.OutputDevice, cue == SoundCue.Shutter ? settings.EffectiveShutterVolume : settings.EffectivePageVolume);
    }
    public static IReadOnlyList<SoundDevice> Devices()
    {
        var devices = new List<SoundDevice> { new("default", "跟随系统默认设备", uint.MaxValue) };
        for (uint i = 0; i < waveOutGetNumDevs(); i++)
        {
            if (waveOutGetDevCapsW((nuint)i, out var caps, (uint)Marshal.SizeOf<WaveCaps>()) != 0) continue;
            var id = InterfaceName(i) ?? $"caps:{caps.Manufacturer}:{caps.Product}:{caps.Name}";
            // A stable device interface is saved, never a transient Windows device index.
            devices.Add(new(id, caps.Name, i));
        }
        return devices;
    }
    public static async Task<string?> PlayAsync(SoundCue cue, string? outputId, double volume)
    {
        volume = double.IsFinite(volume) ? Math.Clamp(volume, 0, 1) : 0;
        if (volume == 0) return null;
        if (outputId is null) return "请先选择音效输出设备。";
        if (!await Voice.WaitAsync(0)) return "音效正在播放，请稍后试听。";
        try
        {
            return await Task.Run(async () =>
            {
                nint handle = 0, header = 0, data = 0; var prepared = false;
                try
                {
                    var device = Devices().FirstOrDefault(d => d.Id == outputId);
                    if (device is null) return LastError = "所选音效设备已断开，暂停音效；不会切到其他音箱。";
                    var pcm = Samples[cue];
                    if (volume < .999)
                    {
                        pcm = (byte[])pcm.Clone();
                        for (var n = 0; n < pcm.Length; n += 2)
                        { var sample = (short)(BitConverter.ToInt16(pcm, n) * Math.Clamp(volume, 0, 1)); pcm[n] = (byte)sample; pcm[n + 1] = (byte)(sample >> 8); }
                    }
                    var format = new WaveFormat { Tag = 1, Channels = 1, SamplesPerSecond = 44100, AverageBytesPerSecond = 88200, BlockAlign = 2, Bits = 16 };
                    Check(waveOutOpen(out handle, device.NativeId, ref format, 0, 0, 0));
                    data = Marshal.AllocHGlobal(pcm.Length); Marshal.Copy(pcm, 0, data, pcm.Length);
                    header = Marshal.AllocHGlobal(Marshal.SizeOf<WaveHeader>());
                    Marshal.StructureToPtr(new WaveHeader { Data = data, Length = (uint)pcm.Length }, header, false);
                    var size = (uint)Marshal.SizeOf<WaveHeader>(); Check(waveOutPrepareHeader(handle, header, size)); prepared = true;
                    Check(waveOutWrite(handle, header, size));
                    var deadline = Environment.TickCount64 + 3000;
                    while ((Marshal.PtrToStructure<WaveHeader>(header).Flags & 1) == 0)
                    { if (Environment.TickCount64 > deadline) throw new TimeoutException("音效设备响应超时。"); await Task.Delay(15); }
                    LastError = null; return null;
                }
                catch (Exception e) when (e is InvalidOperationException or TimeoutException) { return LastError = e.Message; }
                finally
                {
                    if (handle != 0) { waveOutReset(handle); if (prepared) waveOutUnprepareHeader(handle, header, (uint)Marshal.SizeOf<WaveHeader>()); waveOutClose(handle); }
                    if (header != 0) Marshal.FreeHGlobal(header); if (data != 0) Marshal.FreeHGlobal(data);
                }
            });
        }
        finally { Voice.Release(); }
    }
    public static byte[] CreatePcm(SoundCue cue)
    {
        if (cue is not (SoundCue.Shutter or SoundCue.Page)) throw new ArgumentOutOfRangeException(nameof(cue));
        const int rate = 44100;
        var duration = cue == SoundCue.Shutter ? .18 : .28;
        var count = (int)(rate * duration); var pcm = new byte[count * 2];
        var random = new Random(cue == SoundCue.Shutter ? 1701 : 2701);
        double fast = 0, slow = 0, phase = 0;
        for (var i = 0; i < count; i++)
        {
            var t = i / (double)rate; var u = t / duration;
            var noise = random.NextDouble() * 2 - 1;
            fast += (noise - fast) * (cue == SoundCue.Shutter ? .13 : .28);
            slow += (noise - slow) * .025;
            double value;
            if (cue == SoundCue.Shutter)
            {
                phase += 2 * Math.PI * (95 + 75 * Math.Exp(-t / .025)) / rate;
                var body = Math.Sin(phase) * .48 + Math.Sin(phase * 1.7) * .045;
                value = (body + fast * .12) * (1 - Math.Exp(-t / .005)) * Math.Exp(-t / .043);
            }
            else
            {
                // Three overlapping, rounded friction swells. Band-limited noise
                // avoids a sharp hiss, squeak, tonal beep or isolated brittle click.
                double Swell(double center, double width) => Math.Exp(-Math.Pow((t - center) / width, 2));
                var envelope = .72 * Swell(.105, .060) + .28 * Swell(.173, .036) + .12 * Swell(.211, .023);
                var flutter = .86 + .09 * Math.Sin(2 * Math.PI * 19 * t) + .05 * Math.Sin(2 * Math.PI * 37 * t);
                value = (fast - slow) * envelope * flutter * .48;
            }
            var fade = Math.Min(1, t / .006) * Math.Min(1, (duration - t - 1d / rate) / .016);
            var sample = (short)Math.Round(Math.Clamp(value * Math.Max(0, fade), -.8, .8) * short.MaxValue);
            pcm[i * 2] = (byte)sample; pcm[i * 2 + 1] = (byte)(sample >> 8);
        }
        return pcm;
    }
    private static string? InterfaceName(uint id)
    {
        var size = Marshal.AllocHGlobal(4);
        try
        {
            Marshal.WriteInt32(size, 0);
            if (waveOutMessage((nint)id, 0x80D, size, 0) != 0) return null;
            var length = Marshal.ReadInt32(size); if (length <= 2 || length > 65536) return null;
            var buffer = Marshal.AllocHGlobal(length);
            try { return waveOutMessage((nint)id, 0x80C, buffer, (nint)length) == 0 ? Marshal.PtrToStringUni(buffer) : null; }
            finally { Marshal.FreeHGlobal(buffer); }
        }
        finally { Marshal.FreeHGlobal(size); }
    }
    private static void Check(uint result) { if (result != 0) throw new InvalidOperationException($"音效输出不可用（Windows 音频错误 {result}）。"); }
    [StructLayout(LayoutKind.Sequential, Pack = 2)] private struct WaveFormat { public ushort Tag, Channels; public uint SamplesPerSecond, AverageBytesPerSecond; public ushort BlockAlign, Bits, Extra; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] private struct WaveCaps { public ushort Manufacturer, Product; public uint Version; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name; public uint Formats; public ushort Channels, Reserved; public uint Support; }
    [StructLayout(LayoutKind.Sequential)] private struct WaveHeader { public nint Data; public uint Length, Recorded; public nuint User; public uint Flags, Loops; public nint Next; public nuint Reserved; }
    [DllImport("winmm.dll")] private static extern uint waveOutGetNumDevs();
    [DllImport("winmm.dll", CharSet = CharSet.Unicode)] private static extern uint waveOutGetDevCapsW(nuint id, out WaveCaps caps, uint size);
    [DllImport("winmm.dll")] private static extern uint waveOutMessage(nint id, uint message, nint parameter1, nint parameter2);
    [DllImport("winmm.dll")] private static extern uint waveOutOpen(out nint handle, uint id, ref WaveFormat format, nint callback, nint instance, uint flags);
    [DllImport("winmm.dll")] private static extern uint waveOutPrepareHeader(nint handle, nint header, uint size);
    [DllImport("winmm.dll")] private static extern uint waveOutWrite(nint handle, nint header, uint size);
    [DllImport("winmm.dll")] private static extern uint waveOutReset(nint handle);
    [DllImport("winmm.dll")] private static extern uint waveOutUnprepareHeader(nint handle, nint header, uint size);
    [DllImport("winmm.dll")] private static extern uint waveOutClose(nint handle);
}
