using System.Collections.ObjectModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Media;

namespace Exhibit.App.Annotations;

internal sealed class CachedInkStroke : Stroke
{
	public RecordedInk Record { get; }

	public DrawingGroup CachedDrawing { get; }

	public Rect InkBounds { get; }

	public long EstimatedBytes => 512 + (long)Record.Nodes.Length * 256L + (long)(Record.RawSamples?.Length ?? 0) * 64L;

	public CachedInkStroke(RecordedInk record, DrawingGroup drawing)
		: base(ToPoints(record), InkBuilder.Attributes(record.Settings))
	{
		Record = record;
		CachedDrawing = drawing;
		Rect empty = Rect.Empty;
		InkNode[] nodes = record.Nodes;
		for (int i = 0; i < nodes.Length; i++)
		{
			InkNode inkNode = nodes[i];
			Point position = inkNode.Position;
			double num = position.X - inkNode.Radius;
			position = inkNode.Position;
			empty.Union(new Rect(num, position.Y - inkNode.Radius, inkNode.Radius * 2.0, inkNode.Radius * 2.0));
		}
		InkBounds = empty;
	}

	protected override void DrawCore(DrawingContext drawingContext, DrawingAttributes drawingAttributes)
	{
		drawingContext.DrawDrawing((Drawing)(object)CachedDrawing);
	}

	private static StylusPointCollection ToPoints(RecordedInk record)
	{
		StylusPointCollection val = new StylusPointCollection(record.Samples.Length);
		InkNode[] nodes = record.Nodes;
		for (int i = 0; i < nodes.Length; i++)
		{
			InkNode inkNode = nodes[i];
			Point position = inkNode.Position;
			double x = position.X;
			position = inkNode.Position;
			((Collection<StylusPoint>)(object)val).Add(new StylusPoint(x, position.Y, inkNode.Pressure));
		}
		return val;
	}
}
