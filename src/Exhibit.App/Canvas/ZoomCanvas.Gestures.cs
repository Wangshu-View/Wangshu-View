using System.Windows;
using System.Windows.Media;

namespace Exhibit.App.Canvas;

public sealed partial class ZoomCanvas
{
    private Dictionary<int, Point>? _navigation;
    private Point _center;
    private double _span;
    private double _lastFrameMs, _lastMoveMs;
    private bool _framePending;
    private Vector _coast;
    private PanSpeed _speed;

    // Two fingers can pinch. Additional fingers move the page as one hand.
    private static (Point Center, double Span) MeasureContacts(Dictionary<int, Point> contacts)
    {
        var sum = new Vector();
        var first = new Point();
        foreach (var point in contacts.Values)
        {
            first = point;
            sum += (Vector)point;
        }
        var center = (Point)(sum / contacts.Count);
        return (center, contacts.Count == 2 ? 2 * (first - center).Length : 0);
    }

    private void AnchorNavigation(Dictionary<int, Point> contacts, bool lifting = false)
    {
        if (!lifting) _speed = default;
        _navigation = contacts;
        (_center, _span) = MeasureContacts(contacts);
        _lastFrameMs = InkTime;
        _speed.Reset(_center, _lastFrameMs);
    }

    private void QueueNavigation(Dictionary<int, Point> contacts)
    {
        if (_navigation != contacts) AnchorNavigation(contacts);
        _lastMoveMs = InkTime;
        RequestNavigationFrame();
    }

    private void RequestNavigationFrame()
    {
        if (_framePending) return;
        _framePending = true;
        CompositionTarget.Rendering += RenderNavigation;
    }

    private void DetachNavigationFrame()
    {
        if (!_framePending) return;
        CompositionTarget.Rendering -= RenderNavigation;
        _framePending = false;
    }

    private void RenderNavigation(object? sender, EventArgs e)
    {
        var now = InkTime;
        if (_navigation is not null)
        {
            if (!ApplyContacts(now, false)) DetachNavigationFrame();
            return;
        }

        var seconds = Math.Clamp((now - _lastFrameMs) / 1000, 0, .04);
        _lastFrameMs = now;
        var delta = PanSpeed.Advance(ref _coast, seconds);
        var before = View.Offset;
        View.Pan(new(delta.X, delta.Y));
        Changed();
        if (View.Offset.X == before.X) _coast.X = 0;
        if (View.Offset.Y == before.Y) _coast.Y = 0;
        if (_coast.LengthSquared == 0) DetachNavigationFrame();
    }

    private bool ApplyContacts(double now, bool finish)
    {
        if (_navigation is null) return false;
        var (center, span) = MeasureContacts(_navigation);
        var elapsed = Math.Clamp(now - _lastFrameMs, 1, 50);
        _lastFrameMs = now;
        var delta = center - _center;
        var difference = span - _span;
        // Keep a small reversal margin in screen units, independent of zoom.
        // Slow, intentional changes accumulate against the last accepted span.
        var pinch = span >= 24 && _span >= 24 && Math.Abs(difference) > 2;
        if (span < 24 || _span < 24) _span = span;
        if (delta.LengthSquared < .0001 && !pinch) return false;

        var distance = Math.Max(delta.Length, pinch ? Math.Abs(difference) - 2 : 0);
        // Smooth slow quantized input, but shorten the lag continuously as the hand speeds up.
        var weight = finish ? 1 : 1 - Math.Exp(-elapsed / 16 - distance * .18);
        if (pinch)
        {
            var next = _span + (difference - Math.Sign(difference) * 2) * weight;
            View.ZoomAt(ToCore(_center), next / _span);
            _span = next;
        }
        var pan = delta * weight;
        _center += pan;
        _speed.Sample(_center, _lastMoveMs);
        View.Pan(new(pan.X, pan.Y));
        Changed();
        return !finish && (distance * (1 - weight) > .1);
    }

    private void FlushNavigation()
    {
        // A settled frame can still have a subpixel remainder. Commit it
        // before lifting or adding a finger changes the contact center.
        if (_navigation is null) return;
        DetachNavigationFrame();
        ApplyContacts(InkTime, true);
    }

    private void LiftContact(Dictionary<int, Point> contacts, int id)
    {
        FlushNavigation();
        contacts.Remove(id);
        if (contacts.Count > 0)
        {
            // Retain the release speed for fingers that lift a few ms apart.
            // Any further movement uses a fresh center and a fresh speed sample.
            AnchorNavigation(contacts, lifting: true);
            return;
        }
        _navigation = null;
        _lastFrameMs = InkTime;
        _coast = _speed.Release(_lastFrameMs);
        if (_coast.LengthSquared > 0) RequestNavigationFrame();
    }

    private void StopCoasting()
    {
        if (_navigation is null) StopNavigation();
    }

    private void StopNavigation()
    {
        DetachNavigationFrame();
        _navigation = null;
        _speed = default;
        _coast = default;
    }

    internal bool IsCoasting => _coast.LengthSquared > 0;

    internal struct PanSpeed
    {
        private Point _origin;
        private Vector _velocity;
        private double _sampleTime, _movingTime;

        public void Reset(Point point, double now)
        {
            _origin = point;
            _sampleTime = now;
        }

        public void Sample(Point point, double now)
        {
            var ms = now - _sampleTime;
            if (ms < 8) return;
            var instantaneous = (point - _origin) * (1000 / ms);
            if (now - _movingTime > 85) _velocity = default;
            _velocity += (instantaneous - _velocity) * (1 - Math.Exp(-ms / 38));
            _movingTime = now;
            Reset(point, now);
        }

        public readonly Vector Release(double now)
        {
            var speed = _velocity.Length;
            if (speed <= 110 || now - _movingTime > 85) return default;
            return _velocity * (Math.Min(2600, speed - 110) / speed);
        }

        public static Vector Advance(ref Vector velocity, double seconds)
        {
            // Exponential drag plus rolling resistance; integrate over actual frame time.
            var speed = velocity.Length;
            if (speed == 0) return default;
            var duration = Math.Min(seconds, Math.Log(1 + speed / 100) / 6);
            var next = Math.Max(0, (speed + 100) * Math.Exp(-6 * duration) - 100);
            var displacement = velocity * ((speed - next - 600 * duration) / (6 * speed));
            velocity *= next < 1 ? 0 : next / speed;
            return displacement;
        }
    }
}
