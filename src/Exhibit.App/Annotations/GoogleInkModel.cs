using System.Buffers;
using System.Runtime.InteropServices;
using System.Windows;
using Microsoft.Win32.SafeHandles;

namespace Exhibit.App.Annotations;

/// <summary>Google's unmodified C++ Stroke Modeler, in local physical pixels and seconds.</summary>
internal sealed class GoogleInkModel : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Result { public double X, Y, Seconds; public float Pressure, Reserved; }
    private sealed class ModelHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        public ModelHandle() : base(true) { }
        protected override bool ReleaseHandle() { Destroy(handle); return true; }
    }
    private const string Library = "WangshuInkModeler.dll";
    [DllImport(Library, EntryPoint = "ws_ink_create", CallingConvention = CallingConvention.Cdecl)] private static extern ModelHandle Create(float dpi);
    [DllImport(Library, EntryPoint = "ws_ink_destroy", CallingConvention = CallingConvention.Cdecl)] private static extern void Destroy(IntPtr handle);
    [DllImport(Library, EntryPoint = "ws_ink_update", CallingConvention = CallingConvention.Cdecl)] private static extern int UpdateNative(ModelHandle handle, int kind, float x, float y, double seconds, float pressure, [Out] Result[] output, int capacity);
    [DllImport(Library, EntryPoint = "ws_ink_preview", CallingConvention = CallingConvention.Cdecl)] private static extern int PreviewNative(ModelHandle handle, double idleSeconds, [Out] Result[] output, int capacity);
    [DllImport(Library, EntryPoint = "ws_ink_live_models", CallingConvention = CallingConvention.Cdecl)] internal static extern int LiveModels();
    private readonly ModelHandle _handle;
    private readonly Result[] _buffer;
    private bool _disposed;
    private readonly double _dpi, _canvasPerPixel, _width;
    private readonly MotionWindow _motion = new();
    private InkSample? _last;
    private Point _originCanvas;
    private double _seconds;
    private WidthState _widthState;
    public double Speed { get; private set; }
    public long OutputCount { get; private set; }
    internal readonly record struct PointWithSample(InkSample Sample, InkNode Node);
    private struct WidthState { public double Radius, Time; public Point Position; public bool HasPoint; }

    public GoogleInkModel(double canvasPerDip, double dpi, double width)
    {
        _dpi = dpi; _canvasPerPixel = canvasPerDip / dpi; _width = width;
        _handle = Create((float)dpi);
        if (_handle.IsInvalid) { _handle.Dispose(); throw new InvalidOperationException("Google 墨迹模型初始化失败"); }
        _buffer = ArrayPool<Result>.Shared.Rent(2048);
    }

    public List<PointWithSample> Update(InkSample input, bool up = false)
    {
        var previous = _last ?? input;
        var previousSeconds = _seconds;
        if (_last is null)
        {
            _originCanvas = input.Position;
            _motion.Reset(new(input.ScreenPosition.X * _dpi, input.ScreenPosition.Y * _dpi), input.TimeMs);
        }
        else
        {
            // A suspended window must not produce seconds of synthetic points on the UI thread.
            _seconds += Math.Clamp((input.TimeMs - previous.TimeMs) / 1000, .000001, .25);
            if (!up) _motion.Add(new(input.ScreenPosition.X * _dpi, input.ScreenPosition.Y * _dpi), input.TimeMs);
        }
        Speed = _motion.Speed(input.TimeMs);
        // Position has already been clamped to the finite page. Using screen
        // coordinates here would let captured pointers draw beyond that page.
        var local = (input.Position - _originCanvas) / _canvasPerPixel;
        var count = UpdateNative(_handle, _last is null ? 0 : up ? 2 : 1, (float)local.X, (float)local.Y, _seconds, input.DevicePressure ?? -1, _buffer, _buffer.Length);
        if (count < 0) throw new InvalidOperationException("Google 墨迹输入被拒绝：" + count);
        _last = input;
        var points = new List<PointWithSample>(count);
        for (var i = 0; i < count; i++)
        {
            var value = _buffer[i];
            var t = _seconds == previousSeconds ? 1 : Math.Clamp((value.Seconds - previousSeconds) / (_seconds - previousSeconds), 0, 1);
            var time = value.Seconds > _seconds ? input.TimeMs + (value.Seconds - _seconds) * 1000 : previous.TimeMs + (input.TimeMs - previous.TimeMs) * t;
            var metadata = new InkSample(previous.Position + (input.Position - previous.Position) * t,
                previous.ScreenPosition + (input.ScreenPosition - previous.ScreenPosition) * t, time,
                input.DevicePressure is null || value.Pressure < 0 ? null : Math.Clamp(value.Pressure, 0, 1));
            points.Add(Convert(value, metadata, ref _widthState));
        }
        OutputCount += count;
        return points;
    }

    public List<PointWithSample> Preview(double displayTime)
    {
        if (_last is not { } last) return [];
        var count = PreviewNative(_handle, Math.Clamp((displayTime - last.TimeMs) / 1000, 0, .1), _buffer, _buffer.Length);
        if (count < 0) return [];
        var points = new List<PointWithSample>(count);
        var speculativeWidth = _widthState;
        for (var i = 0; i < count; i++)
        {
            var value = _buffer[i];
            var metadata = last with { TimeMs = last.TimeMs + Math.Max(0, value.Seconds - _seconds) * 1000 };
            points.Add(Convert(value, metadata, ref speculativeWidth));
        }
        return points;
    }

    private PointWithSample Convert(Result value, InkSample metadata, ref WidthState state)
    {
        var position = _originCanvas + new Vector(value.X, value.Y) * _canvasPerPixel;
        var target = metadata.DevicePressure is { } pressure
            ? _width * (.22 + .78 * Math.Sqrt(pressure)) / 2
            : _width * (1.4 - .6 * InkMetrics.SmoothStep(Speed / (500 * _dpi))) / 2;
        if (!state.HasPoint) state.Radius = metadata.DevicePressure is null ? _width / 2 : target;
        else
        {
            var dt = Math.Max(0, value.Seconds - state.Time);
            var desired = state.Radius + (target - state.Radius) * Math.Clamp(1 - Math.Exp(-dt / .060), .02, .35);
            var limit = Math.Min(_width * 1.5 * dt, (position - state.Position).Length * .35);
            state.Radius += Math.Clamp(desired - state.Radius, -limit, limit);
        }
        state.Position = position; state.Time = value.Seconds; state.HasPoint = true;
        return new(metadata, new(position, Math.Max(_width * .05, state.Radius), metadata.DevicePressure ?? .5f));
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true; _handle.Dispose(); ArrayPool<Result>.Shared.Return(_buffer);
    }
}
