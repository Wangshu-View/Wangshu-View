using System.Windows;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Media;

namespace Exhibit.App.Annotations;

internal enum BrushKind { Hard, NativePressure, Soft }
internal enum PointerSource { Mouse, Touch, Pen }
internal readonly record struct PointerKey(PointerSource Source, int Id);
internal readonly record struct InkSample(Point Position, Point ScreenPosition, double TimeMs, float? DevicePressure);
internal sealed record BrushSettings(BrushKind Kind, Color Color, double Width);
internal readonly record struct InkNode(Point Position, double Radius, float Pressure);
internal sealed record RecordedInk(BrushSettings Settings, PointerSource Source, InkSample[] Samples, InkNode[] Nodes, int Algorithm = 1, int StablePrefixCount = 0, InkSample[]? RawSamples = null);

/// <summary>One causal pass over new samples. Device pressure is never fabricated in the source data.</summary>
internal sealed class BrushFilter(BrushSettings settings, double canvasPerDip, double dpiScale)
{
    private readonly InkPositionFilter _position = new();
    private readonly MotionWindow _motion = new();
    private InkSample? _previous;
    private double _widthFactor = 1;
    public double Speed { get; private set; }

    public InkNode Add(InkSample sample)
    {
        var dt = _previous is { } previous ? Math.Clamp(sample.TimeMs - previous.TimeMs, .25, 80) : 8;
        var screenPx = new Point(sample.ScreenPosition.X * dpiScale, sample.ScreenPosition.Y * dpiScale);
        if (_previous is null) _motion.Reset(screenPx, sample.TimeMs); else _motion.Add(screenPx, sample.TimeMs);
        Speed = _motion.Speed(sample.TimeMs);
        var filtered = _position.Add(screenPx, sample.TimeMs);
        var position = sample.Position + (filtered - screenPx) * (canvasPerDip / dpiScale);
        var pressure = sample.DevicePressure ?? .5f;
        double radius;
        if (settings.Kind == BrushKind.Hard) radius = settings.Width / 2;
        else if (settings.Kind == BrushKind.NativePressure) radius = settings.Width / 2; // WPF applies pressure when building this brush's geometry.
        else
        {
            // Keep the body close to the selected size. A separate bounded live tail
            // provides the tip, instead of making the whole fast stroke unnaturally thin.
            var target = sample.DevicePressure is { } real
                ? .22 + .78 * Math.Sqrt(Math.Clamp(real, 0, 1))
                : .98 - .13 * InkMetrics.SmoothStep((Speed - 200) / 1300);
            if (_previous is null && sample.DevicePressure is not null) _widthFactor = target;
            _widthFactor += (target - _widthFactor) * (1 - Math.Exp(-dt / 42));
            radius = settings.Width * Math.Clamp(_widthFactor, .22, 1) / 2;
        }
        _previous = sample;
        return new(position, radius, pressure);
    }
}

/// <summary>
/// Only a bounded tail is rebuilt per packet. Completed chunks are frozen and retained.
/// The exact drawing used while writing is handed to the committed WPF Stroke.
/// </summary>
internal sealed class InkBuilder : IDisposable
{
    public const int ChunkSegments = 48;
    private const int NewChunkSegments = 32;
    private const int MutableTailLimit = 96;
    private readonly BrushSettings _settings;
    private readonly PointerSource _source;
    private readonly BrushFilter _filter;
    private readonly List<InkSample> _samples = [];
    private readonly List<InkNode> _nodes = [];
    private readonly List<InkSample> _rawSamples = [];
    private GoogleInkModel? _model;
    private readonly double _canvasPerDip, _dpiScale;
    private bool _modelAttempted, _completed;
    private InkSample[] _renderedSamples = [];
    private readonly double _canvasPerPixel;
    private readonly SolidColorBrush _brush;
    private int _tailSlot;
    private bool _finished;
    private bool _tailIsFirst = true;
    private int _stableStart;
    private double _displayTime, _lastMovementTime;
    private InkNode[] _renderedTail = [];
    private int _insertedIndex = -1;
    private InkSample _insertedSample;
    public DrawingGroup Drawing { get; } = new();
    public long GeometryPointVisits { get; private set; }
    public int FrozenChunks { get; private set; }
    public int Count => _samples.Count;
    public BrushSettings Settings => _settings;
    public bool UsesGoogleModel => _model is not null;
    public string? ModelFailure { get; private set; }
    public long ModeledOutputCount => _model?.OutputCount ?? _nodes.Count;
    internal double LiveTipRadius => _renderedTail.Length == 0 ? 0 : _renderedTail[^1].Radius;
    public bool NeedsAnimation => !_completed && _settings.Kind == BrushKind.Soft && _samples.Count > 1 &&
        (_model is not null || _samples[^1].DevicePressure is null) && _displayTime - _lastMovementTime < 150;

    public InkBuilder(BrushSettings settings, PointerSource source, double canvasPerDip = 1, double dpiScale = 1)
    {
        _settings = settings;
        _source = source;
        _filter = new(settings, canvasPerDip, dpiScale);
        _canvasPerPixel = canvasPerDip / dpiScale;
        _canvasPerDip = canvasPerDip; _dpiScale = dpiScale;
        _brush = new(settings.Color);
        _brush.Freeze();
        Drawing.Children.Add(new DrawingGroup());
    }

    public void Append(ReadOnlySpan<InkSample> samples)
    {
        if (_finished || _completed) throw new InvalidOperationException("This stroke is already finished.");
        if (!_modelAttempted && _settings.Kind == BrushKind.Soft)
        {
            _modelAttempted = true;
            try { _model = new(_canvasPerDip, _dpiScale, _settings.Width); }
            catch (Exception error) when (error is DllNotFoundException or BadImageFormatException or EntryPointNotFoundException or InvalidOperationException)
            { ModelFailure = error.Message; }
        }
        foreach (var sample in samples)
        {
            if (!Valid(sample)) continue;
            var prior = _model is null ? (_samples.Count > 0 ? _samples[^1] : (InkSample?)null) : (_rawSamples.Count > 0 ? _rawSamples[^1] : (InkSample?)null);
            if (prior is { } before && sample.TimeMs < before.TimeMs) continue;
            _displayTime = sample.TimeMs;
            // Identical up/contact packets must not add a dot or alter the pen tip.
            if (prior is { } previous && sample.Position == previous.Position && sample.DevicePressure == previous.DevicePressure) continue;
            if (prior is null || (sample.ScreenPosition - prior.Value.ScreenPosition).Length * _dpiScale > .1) _lastMovementTime = sample.TimeMs;
            if (_model is not null)
            {
                _rawSamples.Add(sample);
                foreach (var point in _model.Update(sample)) AddModeled(point);
                continue;
            }
            var node = _filter.Add(sample);
            _samples.Add(sample);
            _nodes.Add(node);
            if (_nodes.Count - _stableStart > MutableTailLimit)
            {
                Drawing.Children[_tailSlot] = DrawChunk(_nodes.GetRange(_stableStart, NewChunkSegments + 1));
                FrozenChunks++;
                _stableStart += NewChunkSegments;
                _tailIsFirst = false;
                _tailSlot++;
                Drawing.Children.Add(new DrawingGroup());
            }
        }
        DrawTail();
    }

    private void AddModeled(GoogleInkModel.PointWithSample point)
    {
        _samples.Add(point.Sample); _nodes.Add(point.Node);
        // 96 samples at the 360Hz model rate protect substantially more than the
        // 55ms nib window. Even an input burst only rebuilds a bounded tail.
        if (_nodes.Count - _stableStart > MutableTailLimit)
        {
            Drawing.Children[_tailSlot] = DrawChunk(_nodes.GetRange(_stableStart, NewChunkSegments + 1));
            FrozenChunks++; _stableStart += NewChunkSegments; _tailIsFirst = false;
            _tailSlot++; Drawing.Children.Add(new DrawingGroup());
        }
    }

    private void DrawTail()
    {
        _renderedTail = _model is null ? RenderTail() : RenderModeledTail();
        Drawing.Children[_tailSlot] = DrawChunk(_renderedTail);
    }

    private DrawingGroup DrawChunk(IReadOnlyList<InkNode> nodes)
    {
        var drawing = new DrawingGroup();
        using (var dc = drawing.Open())
        {
            if (nodes.Count > 0 && (_tailIsFirst || nodes.Count > 1))
            {
                GeometryPointVisits += nodes.Count;
                if (_settings.Kind != BrushKind.Soft)
                {
                    var points = new StylusPointCollection(nodes.Count);
                    foreach (var node in nodes) points.Add(new StylusPoint(node.Position.X, node.Position.Y, node.Pressure));
                    new Stroke(points, Attributes(_settings)).Draw(dc);
                }
                else
                {
                    dc.DrawGeometry(_brush, null, SoftGeometry(nodes));
                }
            }
        }
        drawing.Freeze();
        return drawing;
    }

    private StreamGeometry SoftGeometry(IReadOnlyList<InkNode> nodes)
    {
        // One frozen geometry per chunk instead of dozens of retained drawings.
        // Every contour has the same winding, so overlapping discs form a union.
        var geometry = new StreamGeometry { FillRule = FillRule.Nonzero };
        using (var path = geometry.Open())
        {
            foreach (var node in nodes)
            {
                var size = new Size(node.Radius, node.Radius);
                var right = node.Position + new Vector(node.Radius, 0);
                var left = node.Position - new Vector(node.Radius, 0);
                path.BeginFigure(right, true, true);
                path.ArcTo(left, size, 0, false, SweepDirection.Clockwise, true, false);
                path.ArcTo(right, size, 0, false, SweepDirection.Clockwise, true, false);
            }
            for (var i = 1; i < nodes.Count; i++)
            {
                var a = nodes[i - 1]; var b = nodes[i];
                var direction = b.Position - a.Position;
                var length = direction.Length;
                if (length < .00001) continue;
                var ratio = (a.Radius - b.Radius) / length;
                if (Math.Abs(ratio) < 1)
                {
                    direction /= length;
                    var normal = new Vector(-direction.Y, direction.X);
                    var side = Math.Sqrt(1 - ratio * ratio);
                    var left = direction * ratio + normal * side;
                    var right = direction * ratio - normal * side;
                    path.BeginFigure(a.Position + left * a.Radius, true, true);
                    path.LineTo(a.Position + right * a.Radius, true, false);
                    path.LineTo(b.Position + right * b.Radius, true, false);
                    path.LineTo(b.Position + left * b.Radius, true, false);
                }
            }
        }
        geometry.Freeze();
        return geometry;
    }

    public CachedInkStroke Finish()
    {
        if (_finished || _samples.Count == 0) throw new InvalidOperationException("There is no unfinished ink.");
        Complete(_displayTime);
        _finished = true;
        _nodes.RemoveRange(_stableStart, _nodes.Count - _stableStart);
        _nodes.AddRange(_renderedTail);
        if (_model is not null)
        {
            _samples.RemoveRange(_stableStart, _samples.Count - _stableStart);
            _samples.AddRange(_renderedSamples);
        }
        else if (_insertedIndex >= 0) _samples.Insert(_stableStart + _insertedIndex, _insertedSample);
        Drawing.Freeze();
        var record = new RecordedInk(_settings, _source, _samples.ToArray(), _nodes.ToArray(), _model is null ? 2 : 3, _stableStart, _model is null ? null : _rawSamples.ToArray());
        Dispose();
        return new(record, Drawing);
    }

    /// <summary>Resolve the actual Up before handing this exact drawing to the retained stroke.</summary>
    public void Complete(double timeMs)
    {
        if (_completed || _finished) return;
        _displayTime = Math.Max(_displayTime, timeMs);
        if (_model is not null && _rawSamples.Count > 0)
        {
            var up = _rawSamples[^1] with { TimeMs = _displayTime };
            foreach (var point in _model.Update(up, true)) AddModeled(point);
        }
        _completed = true;
        if (_model is not null) DrawTail();
    }

    public void Dispose() { _model?.Dispose(); }

    // Erasing and loading reuse the already filtered widths. Replaying speed here
    // would change the edges of an existing soft stroke.
    public static CachedInkStroke Restore(RecordedInk record)
    {
        var builder = new InkBuilder(record.Settings, record.Source);
        var prefix = record.Algorithm == 1 ? (record.Nodes.Length - 1) / ChunkSegments * ChunkSegments : record.StablePrefixCount;
        var chunk = record.Algorithm == 1 ? ChunkSegments : NewChunkSegments;
        var start = 0;
        while (start < prefix)
        {
            builder.Drawing.Children[builder._tailSlot] = builder.DrawChunk(new ArraySegment<InkNode>(record.Nodes, start, chunk + 1));
            builder._tailIsFirst = false; builder._tailSlot++; builder.Drawing.Children.Add(new DrawingGroup());
            start += chunk;
        }
        builder.Drawing.Children[builder._tailSlot] = builder.DrawChunk(new ArraySegment<InkNode>(record.Nodes, start, record.Nodes.Length - start));
        builder.Drawing.Freeze();
        return new(record, builder.Drawing);
    }

    public static int StablePrefixForCount(int count) => count <= MutableTailLimit ? 0 : ((count - MutableTailLimit + NewChunkSegments - 1) / NewChunkSegments) * NewChunkSegments;

    public bool Advance(double timeMs)
    {
        if (_finished || !NeedsAnimation || timeMs <= _displayTime) return false;
        _displayTime = timeMs; DrawTail(); return true;
    }

    private InkNode[] RenderTail()
    {
        var nodes = _nodes.GetRange(_stableStart, _nodes.Count - _stableStart);
        _insertedIndex = -1;
        if (nodes.Count == 0) return [];
        nodes[^1] = nodes[^1] with { Position = _samples[^1].Position };
        if (_settings.Kind != BrushKind.Soft || nodes.Count < 2 || _samples[^1].DevicePressure is not null) return nodes.ToArray();
        var arc = new double[nodes.Count];
        for (var i = nodes.Count - 2; i >= 0; i--) arc[i] = arc[i + 1] + (nodes[i + 1].Position - nodes[i].Position).Length;
        var first = Math.Max(0, nodes.Count - 64);
        var age = Math.Max(0, _displayTime - _lastMovementTime);
        var amplitude = (1 - InkMetrics.SmoothStep((age - 25) / 110)) * InkMetrics.SmoothStep(_filter.Speed / 350) * InkMetrics.SmoothStep(arc[0] / (_settings.Width * 2.5));
        var length = Math.Min(_settings.Width * 3.2, Math.Min(_filter.Speed * .060 * _canvasPerPixel, arc[first] * .85));
        if (amplitude < .001 || length < _settings.Width * .3) return nodes.ToArray();
        // Insert the full-width junction when a sparse packet spans the entire taper.
        for (var i = first; i < nodes.Count - 1; i++)
            if (arc[i] > length && arc[i + 1] < length)
            {
                var t = (arc[i] - length) / (arc[i] - arc[i + 1]);
                var a = nodes[i]; var b = nodes[i + 1];
                var point = a.Position + (b.Position - a.Position) * t;
                var sampleA = _samples[_stableStart + i]; var sampleB = _samples[_stableStart + i + 1];
                _insertedIndex = i + 1;
                _insertedSample = new(sampleA.Position + (sampleB.Position - sampleA.Position) * t, sampleA.ScreenPosition + (sampleB.ScreenPosition - sampleA.ScreenPosition) * t, sampleA.TimeMs + (sampleB.TimeMs - sampleA.TimeMs) * t, null);
                nodes.Insert(i + 1, new(point, a.Radius + (b.Radius - a.Radius) * t, .5f));
                break;
            }
        var traveled = 0.0;
        for (var i = nodes.Count - 1; i >= first; i--)
        {
            if (i < nodes.Count - 1) traveled += (nodes[i + 1].Position - nodes[i].Position).Length;
            if (traveled >= length) break;
            var factor = 1 - amplitude * .82 * InkMetrics.SmoothStep(1 - traveled / length);
            nodes[i] = nodes[i] with { Radius = nodes[i].Radius * factor };
        }
        return nodes.ToArray();
    }

    private InkNode[] RenderModeledTail()
    {
        var nodes = _nodes.GetRange(_stableStart, _nodes.Count - _stableStart);
        var samples = _samples.GetRange(_stableStart, _samples.Count - _stableStart);
        if (!_completed)
            foreach (var point in _model!.Preview(_displayTime)) { nodes.Add(point.Node); samples.Add(point.Sample); }
        if (nodes.Count > 1 && _rawSamples[^1].DevicePressure is null)
        {
            // A time/arc window lets fast flicks breathe; short strokes keep a
            // rounded end. Only real input movement resets the pen's idle age.
            const double durationMs = 55;
            var first = nodes.Count - 1;
            var end = samples[^1].TimeMs;
            while (first > 0 && samples[first - 1].TimeMs >= end - durationMs) first--;
            var arc = new double[nodes.Count];
            for (var i = nodes.Count - 2; i >= first; i--) arc[i] = arc[i + 1] + (nodes[i + 1].Position - nodes[i].Position).Length;
            var radius = nodes.Skip(first).Max(n => n.Radius);
            // Catch-up outputs have synthetic future timestamps. They must not
            // reset the age of real movement or hold a sharp nib while idle.
            var age = Math.Max(0, _displayTime - _lastMovementTime);
            var movement = 1 - InkMetrics.SmoothStep(age / durationMs);
            var length = arc[first] * movement;
            // Fade strength as well as length. Fading length alone holds the
            // radius at its minimum then makes it expand abruptly near rest.
            var tipScale = 1 - .7 * InkMetrics.SmoothStep(arc[first] / Math.Max(.00001, 4 * radius)) * movement;
            if (length > .00001)
                for (var i = first; i < nodes.Count; i++)
                    nodes[i] = nodes[i] with { Radius = nodes[i].Radius * (1 - (1 - tipScale) * InkMetrics.SmoothStep(1 - arc[i] / length)) };
            // Keep the circular envelope tangent even with close resampled points.
            for (var i = 1; i < nodes.Count; i++) LimitRadius(i - 1, i);
            for (var i = nodes.Count - 2; i >= 1; i--) LimitRadius(i + 1, i);
            void LimitRadius(int from, int to)
            {
                var limit = (nodes[to].Position - nodes[from].Position).Length * .95;
                nodes[to] = nodes[to] with { Radius = nodes[from].Radius + Math.Clamp(nodes[to].Radius - nodes[from].Radius, -limit, limit) };
            }
        }
        _renderedSamples = samples.ToArray();
        return nodes.ToArray();
    }

    public static DrawingAttributes Attributes(BrushSettings settings) => new()
    {
        Color = settings.Color,
        Width = settings.Width,
        Height = settings.Width,
        FitToCurve = false,
        IgnorePressure = settings.Kind != BrushKind.NativePressure,
        StylusTip = StylusTip.Ellipse
    };

    private static bool Valid(InkSample sample) =>
        double.IsFinite(sample.Position.X) && double.IsFinite(sample.Position.Y) &&
        double.IsFinite(sample.ScreenPosition.X) && double.IsFinite(sample.ScreenPosition.Y) &&
        Math.Abs(sample.Position.X) < 10_000_000 && Math.Abs(sample.Position.Y) < 10_000_000 &&
        double.IsFinite(sample.TimeMs) &&
        (sample.DevicePressure is null || float.IsFinite(sample.DevicePressure.Value) && sample.DevicePressure is >= 0 and <= 1);
}

internal sealed class CachedInkStroke : Stroke
{
    public RecordedInk Record { get; }
    public DrawingGroup CachedDrawing { get; }
    public Rect InkBounds { get; }
    public long EstimatedBytes => 512L + Record.Nodes.Length * 256L + (Record.RawSamples?.Length ?? 0) * 64L;

    public CachedInkStroke(RecordedInk record, DrawingGroup drawing)
        : base(ToPoints(record), InkBuilder.Attributes(record.Settings))
    {
        Record = record;
        CachedDrawing = drawing;
        var bounds = Rect.Empty;
        foreach (var node in record.Nodes)
            bounds.Union(new Rect(node.Position.X - node.Radius, node.Position.Y - node.Radius, node.Radius * 2, node.Radius * 2));
        InkBounds = bounds;
    }

    protected override void DrawCore(DrawingContext drawingContext, DrawingAttributes drawingAttributes) =>
        drawingContext.DrawDrawing(CachedDrawing);

    private static StylusPointCollection ToPoints(RecordedInk record)
    {
        var points = new StylusPointCollection(record.Samples.Length);
        foreach (var node in record.Nodes) points.Add(new StylusPoint(node.Position.X, node.Position.Y, node.Pressure));
        return points;
    }
}

