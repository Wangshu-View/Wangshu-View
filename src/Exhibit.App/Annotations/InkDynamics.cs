using System.Windows;

namespace Exhibit.App.Annotations;

internal static class InkMetrics
{
    public static double CanvasWidth(double pixels, double zoom, double dpiScale) => pixels / (zoom * dpiScale);
    public static double SmoothStep(double value) { var t = Math.Clamp(value, 0, 1); return t * t * (3 - 2 * t); }
}

/// <summary>A small time window of traveled distance; packet rate does not define velocity.</summary>
internal sealed class MotionWindow
{
    private readonly Queue<(double Time, double Distance)> _history = new();
    private Point _last;
    private double _distance, _lastTime;
    public void Reset(Point point, double time)
    { _history.Clear(); _last = point; _lastTime = time; _distance = 0; _history.Enqueue((time, 0)); }
    public void Add(Point point, double time)
    {
        if (time < _lastTime) return;
        _distance += (point - _last).Length;
        _last = point; _lastTime = time;
        _history.Enqueue((time, _distance));
        while (_history.Count > 2 && (_history.Peek().Time < time - 160 || _history.Count > 512)) _history.Dequeue();
    }
    public double Speed(double time, double windowMs = 85)
    {
        if (_history.Count == 0) return 0;
        var cutoff = Math.Max(_history.Peek().Time, time - windowMs);
        return Math.Clamp((DistanceAt(time) - DistanceAt(cutoff)) * 1000 / Math.Max(8, time - cutoff), 0, 8000);
    }
    private double DistanceAt(double time)
    {
        var before = _history.Peek();
        if (time <= before.Time) return before.Distance;
        foreach (var after in _history)
        {
            if (after.Time >= time && after.Time > before.Time)
                return before.Distance + (after.Distance - before.Distance) * (time - before.Time) / (after.Time - before.Time);
            before = after;
        }
        return _distance;
    }
}

/// <summary>Independent implementation of an adaptive low-pass position filter (1 Euro principle).</summary>
internal sealed class InkPositionFilter
{
    private Point _raw, _filtered;
    private Vector _velocity;
    private double _time;
    private bool _started;
    public Point Add(Point point, double timeMs)
    {
        if (!_started) { _started = true; _raw = _filtered = point; _time = timeMs; return point; }
        var dt = Math.Clamp((timeMs - _time) / 1000, .00025, .1);
        var measured = (point - _raw) / dt;
        _velocity += (measured - _velocity) * Alpha(1.2, dt);
        var cutoff = 1.7 + .035 * _velocity.Length;
        _filtered += (point - _filtered) * Alpha(cutoff, dt);
        // Bound lag at sharp starts/turns, without extrapolating beyond the measured input.
        var lag = point - _filtered;
        var maxLag = 3.5 + Math.Min(3, _velocity.Length * .004);
        if (lag.Length > maxLag) _filtered = point - lag / lag.Length * maxLag;
        _raw = point; _time = timeMs;
        return _filtered;
    }
    private static double Alpha(double cutoff, double dt) => 1 / (1 + 1 / (2 * Math.PI * cutoff * dt));
}

/// <summary>Windowed motion plus a damped, continuously advanced size; all sizes here are screen DIPs.</summary>
internal sealed class SpeedEraserDynamics
{
    public const double MinimumDiameter = 48;
    public const double MaximumDiameter = 320;
    private readonly MotionWindow _motion = new();
    private InkPositionFilter _position = new();
    private Point _origin;
    private double _time, _logRadius, _velocity, _heldTarget, _holdUntil;
    public double Radius => Math.Exp(_logRadius);
    public bool NeedsAnimation { get; private set; }
    public void Reset(Point point, double timeMs)
    {
        _motion.Reset(new(), timeMs); _time = timeMs;
        _origin = point;
        _position = new(); _position.Add(new(), timeMs);
        _logRadius = _heldTarget = Math.Log(MinimumDiameter / 2); _velocity = 0; _holdUntil = timeMs;
        NeedsAnimation = false;
    }
    public void Observe(Point point, double timeMs) { _motion.Add(_position.Add(point - (Vector)_origin, timeMs), timeMs); NeedsAnimation = true; }
    public double Advance(double timeMs)
    {
        if (timeMs <= _time) return Radius;
        // After a held pointer has settled, rendering is detached. A later move
        // must not replay minutes of idle integration on the input thread.
        if (timeMs - _time > 1000) _time = timeMs - 1000;
        // Integrate in short fixed time slices, independent of input and display packet rates.
        while (_time < timeMs)
        {
            var next = Math.Min(timeMs, _time + 8);
            var dt = (next - _time) / 1000;
            var speed = _motion.Speed(next, 140);
            var progress = InkMetrics.SmoothStep((speed - 250) / 2200);
            var goal = Math.Log((MinimumDiameter + (MaximumDiameter - MinimumDiameter) * progress) / 2);
            if (goal >= _heldTarget) { _heldTarget = goal; _holdUntil = next + 150; }
            else if (next >= _holdUntil) _heldTarget = goal;
            var omega = _heldTarget > _logRadius ? 13.0 : 10.0;
            var delta = _logRadius - _heldTarget;
            var v = _velocity + omega * delta;
            var decay = Math.Exp(-omega * dt);
            var before = _logRadius;
            var candidate = _heldTarget + (delta + v * dt) * decay;
            _logRadius = Math.Clamp(candidate, before - 3.0 * dt, before + 4.0 * dt);
            _velocity = Math.Clamp((_velocity - omega * v * dt) * decay, -3.0, 4.0);
            _logRadius = Math.Clamp(_logRadius, Math.Log(MinimumDiameter / 2), Math.Log(MaximumDiameter / 2));
            _time = next;
        }
        NeedsAnimation = Math.Abs(_logRadius - Math.Log(MinimumDiameter / 2)) > .002 || Math.Abs(_velocity) > .005 || _motion.Speed(timeMs, 100) > 1;
        return Radius;
    }
}
