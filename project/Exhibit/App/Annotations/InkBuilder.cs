using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Media;

namespace Exhibit.App.Annotations;

internal sealed class InkBuilder : IDisposable
{
	public const int ChunkSegments = 48;

	private const int NewChunkSegments = 32;

	private const int MutableTailLimit = 96;

	private readonly BrushSettings _settings;

	private readonly PointerSource _source;

	private readonly BrushFilter _filter;

	private readonly List<InkSample> _samples = new List<InkSample>();

	private readonly List<InkNode> _nodes = new List<InkNode>();

	private readonly List<InkSample> _rawSamples = new List<InkSample>();

	private GoogleInkModel? _model;

	private readonly double _canvasPerDip;

	private readonly double _dpiScale;

	private bool _modelAttempted;

	private bool _completed;

	private InkSample[] _renderedSamples = Array.Empty<InkSample>();

	private readonly double _canvasPerPixel;

	private readonly SolidColorBrush _brush;

	private int _tailSlot;

	private bool _finished;

	private bool _tailIsFirst = true;

	private int _stableStart;

	private double _displayTime;

	private double _lastMovementTime;

	private InkNode[] _renderedTail = Array.Empty<InkNode>();

	private int _insertedIndex = -1;

	private InkSample _insertedSample;

	public DrawingGroup Drawing { get; } = new DrawingGroup();

	public long GeometryPointVisits { get; private set; }

	public int FrozenChunks { get; private set; }

	public int Count => _samples.Count;

	public BrushSettings Settings => _settings;

	public bool UsesGoogleModel => _model != null;

	public string? ModelFailure { get; private set; }

	public long ModeledOutputCount => _model?.OutputCount ?? _nodes.Count;

	internal double LiveTipRadius
	{
		get
		{
			if (_renderedTail.Length != 0)
			{
				return _renderedTail[^1].Radius;
			}
			return 0.0;
		}
	}

	public bool NeedsAnimation
	{
		get
		{
			if (!_completed && _settings.Kind == BrushKind.Soft && _samples.Count > 1)
			{
				if (_model == null)
				{
					List<InkSample> samples = _samples;
					if (samples[samples.Count - 1].DevicePressure.HasValue)
					{
						goto IL_006a;
					}
				}
				return _displayTime - _lastMovementTime < 150.0;
			}
			goto IL_006a;
			IL_006a:
			return false;
		}
	}

	public InkBuilder(BrushSettings settings, PointerSource source, double canvasPerDip = 1.0, double dpiScale = 1.0)
	{
		_settings = settings;
		_source = source;
		_filter = new BrushFilter(settings, canvasPerDip, dpiScale);
		_canvasPerPixel = canvasPerDip / dpiScale;
		_canvasPerDip = canvasPerDip;
		_dpiScale = dpiScale;
		_brush = new SolidColorBrush(settings.Color);
		((Freezable)_brush).Freeze();
		Drawing.Children.Add((Drawing)new DrawingGroup());
	}

	public void Append(ReadOnlySpan<InkSample> samples)
	{
		if (_finished || _completed)
		{
			throw new InvalidOperationException("This stroke is already finished.");
		}
		if (!_modelAttempted && _settings.Kind == BrushKind.Soft)
		{
			_modelAttempted = true;
			try
			{
				_model = new GoogleInkModel(_canvasPerDip, _dpiScale, _settings.Width);
			}
			catch (Exception ex) when ((ex is DllNotFoundException || ex is BadImageFormatException || ex is EntryPointNotFoundException || ex is InvalidOperationException) ? true : false)
			{
				ModelFailure = ex.Message;
			}
		}
		ReadOnlySpan<InkSample> readOnlySpan = samples;
		for (int i = 0; i < readOnlySpan.Length; i++)
		{
			InkSample inkSample = readOnlySpan[i];
			if (!Valid(inkSample))
			{
				continue;
			}
			InkSample? inkSample2;
			if (_model != null)
			{
				if (_rawSamples.Count <= 0)
				{
					inkSample2 = null;
				}
				else
				{
					List<InkSample> rawSamples = _rawSamples;
					inkSample2 = rawSamples[rawSamples.Count - 1];
				}
			}
			else if (_samples.Count <= 0)
			{
				inkSample2 = null;
			}
			else
			{
				List<InkSample> samples2 = _samples;
				inkSample2 = samples2[samples2.Count - 1];
			}
			InkSample? inkSample3 = inkSample2;
			if (inkSample3.HasValue)
			{
				InkSample valueOrDefault = inkSample3.GetValueOrDefault();
				if (inkSample.TimeMs < valueOrDefault.TimeMs)
				{
					continue;
				}
			}
			_displayTime = inkSample.TimeMs;
			if (inkSample3.HasValue)
			{
				InkSample valueOrDefault2 = inkSample3.GetValueOrDefault();
				if (inkSample.Position == valueOrDefault2.Position && inkSample.DevicePressure == valueOrDefault2.DevicePressure)
				{
					continue;
				}
			}
			if (inkSample3.HasValue)
			{
				Vector val = inkSample.ScreenPosition - inkSample3.Value.ScreenPosition;
				if (!(val.Length * _dpiScale > 0.1))
				{
					goto IL_0219;
				}
			}
			_lastMovementTime = inkSample.TimeMs;
			goto IL_0219;
			IL_0219:
			if (_model != null)
			{
				_rawSamples.Add(inkSample);
				foreach (GoogleInkModel.PointWithSample item2 in _model.Update(inkSample))
				{
					AddModeled(item2);
				}
				continue;
			}
			InkNode item = _filter.Add(inkSample);
			_samples.Add(inkSample);
			_nodes.Add(item);
			if (_nodes.Count - _stableStart > 96)
			{
				Drawing.Children[_tailSlot] = (Drawing)(object)DrawChunk(_nodes.GetRange(_stableStart, 33));
				FrozenChunks++;
				_stableStart += 32;
				_tailIsFirst = false;
				_tailSlot++;
				Drawing.Children.Add((Drawing)new DrawingGroup());
			}
		}
		DrawTail();
	}

	private void AddModeled(GoogleInkModel.PointWithSample point)
	{
		_samples.Add(point.Sample);
		_nodes.Add(point.Node);
		if (_nodes.Count - _stableStart > 96)
		{
			Drawing.Children[_tailSlot] = (Drawing)(object)DrawChunk(_nodes.GetRange(_stableStart, 33));
			FrozenChunks++;
			_stableStart += 32;
			_tailIsFirst = false;
			_tailSlot++;
			Drawing.Children.Add((Drawing)new DrawingGroup());
		}
	}

	private void DrawTail()
	{
		_renderedTail = ((_model == null) ? RenderTail() : RenderModeledTail());
		Drawing.Children[_tailSlot] = (Drawing)(object)DrawChunk(_renderedTail);
	}

	private DrawingGroup DrawChunk(IReadOnlyList<InkNode> nodes)
	{
		DrawingGroup val = new DrawingGroup();
		DrawingContext val2 = val.Open();
		try
		{
			if (nodes.Count > 0 && (_tailIsFirst || nodes.Count > 1))
			{
				GeometryPointVisits += nodes.Count;
				if (_settings.Kind != BrushKind.Soft)
				{
					StylusPointCollection val3 = new StylusPointCollection(nodes.Count);
					foreach (InkNode node in nodes)
					{
						Point position = node.Position;
						double x = position.X;
						position = node.Position;
						((Collection<StylusPoint>)(object)val3).Add(new StylusPoint(x, position.Y, node.Pressure));
					}
					new Stroke(val3, Attributes(_settings)).Draw(val2);
				}
				else
				{
					val2.DrawGeometry((Brush)(object)_brush, (Pen)null, (Geometry)(object)SoftGeometry(nodes));
				}
			}
		}
		finally
		{
			((IDisposable)val2)?.Dispose();
		}
		((Freezable)val).Freeze();
		return val;
	}

	private StreamGeometry SoftGeometry(IReadOnlyList<InkNode> nodes)
	{
		StreamGeometry val = new StreamGeometry
		{
			FillRule = (FillRule)1
		};
		StreamGeometryContext val2 = val.Open();
		try
		{
			foreach (InkNode node in nodes)
			{
				Size val3 = new Size(node.Radius, node.Radius);
				Point val4 = node.Position + new Vector(node.Radius, 0.0);
				Point val5 = node.Position - new Vector(node.Radius, 0.0);
				val2.BeginFigure(val4, true, true);
				val2.ArcTo(val5, val3, 0.0, false, (SweepDirection)1, true, false);
				val2.ArcTo(val4, val3, 0.0, false, (SweepDirection)1, true, false);
			}
			for (int i = 1; i < nodes.Count; i++)
			{
				InkNode inkNode = nodes[i - 1];
				InkNode inkNode2 = nodes[i];
				Vector val6 = inkNode2.Position - inkNode.Position;
				double length = val6.Length;
				if (!(length < 1E-05))
				{
					double num = (inkNode.Radius - inkNode2.Radius) / length;
					if (Math.Abs(num) < 1.0)
					{
						val6 /= length;
						Vector val7 = new Vector(0.0 - val6.Y, val6.X);
						double num2 = Math.Sqrt(1.0 - num * num);
						Vector val8 = val6 * num + val7 * num2;
						Vector val9 = val6 * num - val7 * num2;
						val2.BeginFigure(inkNode.Position + val8 * inkNode.Radius, true, true);
						val2.LineTo(inkNode.Position + val9 * inkNode.Radius, true, false);
						val2.LineTo(inkNode2.Position + val9 * inkNode2.Radius, true, false);
						val2.LineTo(inkNode2.Position + val8 * inkNode2.Radius, true, false);
					}
				}
			}
		}
		finally
		{
			((IDisposable)val2)?.Dispose();
		}
		((Freezable)val).Freeze();
		return val;
	}

	public CachedInkStroke Finish()
	{
		if (_finished || _samples.Count == 0)
		{
			throw new InvalidOperationException("There is no unfinished ink.");
		}
		Complete(_displayTime);
		_finished = true;
		_nodes.RemoveRange(_stableStart, _nodes.Count - _stableStart);
		_nodes.AddRange(_renderedTail);
		if (_model != null)
		{
			_samples.RemoveRange(_stableStart, _samples.Count - _stableStart);
			_samples.AddRange(_renderedSamples);
		}
		else if (_insertedIndex >= 0)
		{
			_samples.Insert(_stableStart + _insertedIndex, _insertedSample);
		}
		((Freezable)Drawing).Freeze();
		RecordedInk record = new RecordedInk(_settings, _source, _samples.ToArray(), _nodes.ToArray(), (_model == null) ? 2 : 3, _stableStart, (_model == null) ? null : _rawSamples.ToArray());
		Dispose();
		return new CachedInkStroke(record, Drawing);
	}

	/// <summary>当前已稳定（不再被模型/滤波重写）的前缀节点数。</summary>
	internal int RenderedStableCount => Math.Min(_stableStart, _nodes.Count);

	/// <summary>输出当前应显示的节点序列：稳定前缀 + 渲染尾段（含实时预测与收笔笔锋）。</summary>
	internal void CopyRenderedNodes(List<InkNode> output)
	{
		int stable = Math.Min(_stableStart, _nodes.Count);
		for (int i = 0; i < stable; i++)
		{
			output.Add(_nodes[i]);
		}
		for (int i = 0; i < _renderedTail.Length; i++)
		{
			output.Add(_renderedTail[i]);
		}
	}

	public void Complete(double timeMs)
	{
		if (_completed || _finished)
		{
			return;
		}
		_displayTime = Math.Max(_displayTime, timeMs);
		if (_model != null && _rawSamples.Count > 0)
		{
			List<InkSample> rawSamples = _rawSamples;
			InkSample input = rawSamples[rawSamples.Count - 1] with
			{
				TimeMs = _displayTime
			};
			foreach (GoogleInkModel.PointWithSample item in _model.Update(input, up: true))
			{
				AddModeled(item);
			}
		}
		_completed = true;
		if (_model != null)
		{
			DrawTail();
		}
	}

	public void Dispose()
	{
		_model?.Dispose();
	}

	public static CachedInkStroke Restore(RecordedInk record)
	{
		InkBuilder inkBuilder = new InkBuilder(record.Settings, record.Source);
		int num = ((record.Algorithm == 1) ? ((record.Nodes.Length - 1) / 48 * 48) : record.StablePrefixCount);
		int num2 = ((record.Algorithm == 1) ? 48 : 32);
		int i;
		for (i = 0; i < num; i += num2)
		{
			inkBuilder.Drawing.Children[inkBuilder._tailSlot] = (Drawing)(object)inkBuilder.DrawChunk(new ArraySegment<InkNode>(record.Nodes, i, num2 + 1));
			inkBuilder._tailIsFirst = false;
			inkBuilder._tailSlot++;
			inkBuilder.Drawing.Children.Add((Drawing)new DrawingGroup());
		}
		inkBuilder.Drawing.Children[inkBuilder._tailSlot] = (Drawing)(object)inkBuilder.DrawChunk(new ArraySegment<InkNode>(record.Nodes, i, record.Nodes.Length - i));
		((Freezable)inkBuilder.Drawing).Freeze();
		return new CachedInkStroke(record, inkBuilder.Drawing);
	}

	public static int StablePrefixForCount(int count)
	{
		if (count > 96)
		{
			return (count - 96 + 32 - 1) / 32 * 32;
		}
		return 0;
	}

	public bool Advance(double timeMs)
	{
		if (_finished || !NeedsAnimation || timeMs <= _displayTime)
		{
			return false;
		}
		_displayTime = timeMs;
		DrawTail();
		return true;
	}

	private InkNode[] RenderTail()
	{
		List<InkNode> range = _nodes.GetRange(_stableStart, _nodes.Count - _stableStart);
		_insertedIndex = -1;
		if (range.Count == 0)
		{
			return Array.Empty<InkNode>();
		}
		int index = range.Count - 1;
		InkNode value = range[range.Count - 1];
		List<InkSample> samples = _samples;
		value = value with { Position = samples[samples.Count - 1].Position };
		range[index] = value;
		if (_settings.Kind == BrushKind.Soft && range.Count >= 2)
		{
			List<InkSample> samples2 = _samples;
			if (!samples2[samples2.Count - 1].DevicePressure.HasValue)
			{
				double[] array = new double[range.Count];
				Vector val;
				for (int num = range.Count - 2; num >= 0; num--)
				{
					int num2 = num;
					double num3 = array[num + 1];
					val = range[num + 1].Position - range[num].Position;
					array[num2] = num3 + val.Length;
				}
				int num4 = Math.Max(0, range.Count - 64);
				double num5 = Math.Max(0.0, _displayTime - _lastMovementTime);
				double num6 = (1.0 - InkMetrics.SmoothStep((num5 - 25.0) / 110.0)) * InkMetrics.SmoothStep(_filter.Speed / 350.0) * InkMetrics.SmoothStep(array[0] / (_settings.Width * 2.5));
				double num7 = Math.Min(_settings.Width * 3.2, Math.Min(_filter.Speed * 0.06 * _canvasPerPixel, array[num4] * 0.85));
				if (num6 < 0.001 || num7 < _settings.Width * 0.3)
				{
					return range.ToArray();
				}
				for (int i = num4; i < range.Count - 1; i++)
				{
					if (array[i] > num7 && array[i + 1] < num7)
					{
						double num8 = (array[i] - num7) / (array[i] - array[i + 1]);
						InkNode inkNode = range[i];
						InkNode inkNode2 = range[i + 1];
						Point position = inkNode.Position + (inkNode2.Position - inkNode.Position) * num8;
						InkSample inkSample = _samples[_stableStart + i];
						InkSample inkSample2 = _samples[_stableStart + i + 1];
						_insertedIndex = i + 1;
						_insertedSample = new InkSample(inkSample.Position + (inkSample2.Position - inkSample.Position) * num8, inkSample.ScreenPosition + (inkSample2.ScreenPosition - inkSample.ScreenPosition) * num8, inkSample.TimeMs + (inkSample2.TimeMs - inkSample.TimeMs) * num8, null);
						range.Insert(i + 1, new InkNode(position, inkNode.Radius + (inkNode2.Radius - inkNode.Radius) * num8, 0.5f));
						break;
					}
				}
				double num9 = 0.0;
				for (int num10 = range.Count - 1; num10 >= num4; num10--)
				{
					if (num10 < range.Count - 1)
					{
						double num11 = num9;
						val = range[num10 + 1].Position - range[num10].Position;
						num9 = num11 + val.Length;
					}
					if (num9 >= num7)
					{
						break;
					}
					double num12 = 1.0 - num6 * 0.82 * InkMetrics.SmoothStep(1.0 - num9 / num7);
					range[num10] = range[num10] with
					{
						Radius = range[num10].Radius * num12
					};
				}
				return range.ToArray();
			}
		}
		return range.ToArray();
	}

	private InkNode[] RenderModeledTail()
	{
		List<InkNode> nodes = _nodes.GetRange(_stableStart, _nodes.Count - _stableStart);
		List<InkSample> range = _samples.GetRange(_stableStart, _samples.Count - _stableStart);
		if (!_completed)
		{
			foreach (GoogleInkModel.PointWithSample item in _model.Preview(_displayTime))
			{
				nodes.Add(item.Node);
				range.Add(item.Sample);
			}
		}
		if (nodes.Count > 1)
		{
			List<InkSample> rawSamples = _rawSamples;
			if (!rawSamples[rawSamples.Count - 1].DevicePressure.HasValue)
			{
				int num = nodes.Count - 1;
				double timeMs = range[range.Count - 1].TimeMs;
				while (num > 0 && range[num - 1].TimeMs >= timeMs - 55.0)
				{
					num--;
				}
				double[] array = new double[nodes.Count];
				for (int num2 = nodes.Count - 2; num2 >= num; num2--)
				{
					int num3 = num2;
					double num4 = array[num2 + 1];
					Vector val = nodes[num2 + 1].Position - nodes[num2].Position;
					array[num3] = num4 + val.Length;
				}
				double num5 = nodes.Skip(num).Max((InkNode n) => n.Radius);
				double num6 = Math.Max(0.0, _displayTime - _lastMovementTime);
				double num7 = 1.0 - InkMetrics.SmoothStep(num6 / 55.0);
				double num8 = array[num] * num7;
				double num9 = 1.0 - 0.7 * InkMetrics.SmoothStep(array[num] / Math.Max(1E-05, 4.0 * num5)) * num7;
				if (num8 > 1E-05)
				{
					for (int num10 = num; num10 < nodes.Count; num10++)
					{
						nodes[num10] = nodes[num10] with
						{
							Radius = nodes[num10].Radius * (1.0 - (1.0 - num9) * InkMetrics.SmoothStep(1.0 - array[num10] / num8))
						};
					}
				}
				for (int num11 = 1; num11 < nodes.Count; num11++)
				{
					LimitRadius(num11 - 1, num11);
				}
				for (int num12 = nodes.Count - 2; num12 >= 1; num12--)
				{
					LimitRadius(num12 + 1, num12);
				}
			}
		}
		_renderedSamples = range.ToArray();
		return nodes.ToArray();
		void LimitRadius(int from, int to)
		{
			Vector val2 = nodes[to].Position - nodes[from].Position;
			double num13 = val2.Length * 0.95;
			nodes[to] = nodes[to] with
			{
				Radius = nodes[from].Radius + Math.Clamp(nodes[to].Radius - nodes[from].Radius, 0.0 - num13, num13)
			};
		}
	}

	public static DrawingAttributes Attributes(BrushSettings settings)
	{
		return new DrawingAttributes
		{
			Color = settings.Color,
			Width = settings.Width,
			Height = settings.Width,
			FitToCurve = false,
			IgnorePressure = (settings.Kind != BrushKind.NativePressure),
			StylusTip = (StylusTip)1
		};
	}

	private static bool Valid(InkSample sample)
	{
		Point val = sample.Position;
		if (double.IsFinite(val.X))
		{
			val = sample.Position;
			if (double.IsFinite(val.Y))
			{
				val = sample.ScreenPosition;
				if (double.IsFinite(val.X))
				{
					val = sample.ScreenPosition;
					if (double.IsFinite(val.Y))
					{
						val = sample.Position;
						if (Math.Abs(val.X) < 10000000.0)
						{
							val = sample.Position;
							if (Math.Abs(val.Y) < 10000000.0 && double.IsFinite(sample.TimeMs))
							{
								if (sample.DevicePressure.HasValue)
								{
									if (float.IsFinite(sample.DevicePressure.Value))
									{
										float? devicePressure = sample.DevicePressure;
										if (devicePressure.HasValue)
										{
											float valueOrDefault = devicePressure.GetValueOrDefault();
											if (valueOrDefault >= 0f)
											{
												return valueOrDefault <= 1f;
											}
										}
										return false;
									}
									return false;
								}
								return true;
							}
						}
					}
				}
			}
		}
		return false;
	}
}
