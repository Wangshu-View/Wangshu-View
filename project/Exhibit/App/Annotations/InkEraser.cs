using System;
using System.Collections.Generic;
using System.Windows;

namespace Exhibit.App.Annotations;

internal static class InkEraser
{
	public static CachedInkStroke[]? Cut(CachedInkStroke stroke, Point a, Point b, double radius)
	{
		RecordedInk record = stroke.Record;
		if (record.Nodes.Length == 1)
		{
			if (!(Distance(record.Nodes[0].Position, a, b) <= radius + record.Nodes[0].Radius))
			{
				return null;
			}
			return Array.Empty<CachedInkStroke>();
		}
		if (!Intersects(record.Nodes, a, b, radius))
		{
			return null;
		}
		List<CachedInkStroke> fragments = new List<CachedInkStroke>();
		List<InkSample> samples = new List<InkSample>();
		List<InkNode> nodes = new List<InkNode>();
		bool flag = false;
		for (int i = 0; i < record.Nodes.Length - 1; i++)
		{
			InkNode p = record.Nodes[i];
			InkNode q = record.Nodes[i + 1];
			List<double> list = Boundaries(p, q, a, b, radius);
			for (int j = 0; j < list.Count - 1; j++)
			{
				double num = list[j];
				double num2 = list[j + 1];
				if (!(num2 - num < 1E-09))
				{
					double num3 = (num + num2) / 2.0;
					if (Distance(p.Position + (q.Position - p.Position) * num3, a, b) <= radius + p.Radius + (q.Radius - p.Radius) * num3)
					{
						flag = true;
						Flush();
					}
					else
					{
						Append(i, num);
						Append(i, num2);
					}
				}
			}
		}
		Flush();
		if (!flag)
		{
			return null;
		}
		return fragments.ToArray();
		void Append(int segment, double t)
		{
			InkNode inkNode = record.Nodes[segment];
			InkNode inkNode2 = record.Nodes[segment + 1];
			Point val = inkNode.Position + (inkNode2.Position - inkNode.Position) * t;
			if (nodes.Count > 0)
			{
				List<InkNode> list2 = nodes;
				Vector val2 = list2[list2.Count - 1].Position - val;
				if (val2.LengthSquared < 1E-12)
				{
					return;
				}
			}
			InkSample inkSample = record.Samples[segment];
			InkSample inkSample2 = record.Samples[segment + 1];
			float? devicePressure = inkSample.DevicePressure;
			float? num4;
			if (devicePressure.HasValue)
			{
				float valueOrDefault = devicePressure.GetValueOrDefault();
				devicePressure = inkSample2.DevicePressure;
				if (devicePressure.HasValue)
				{
					float valueOrDefault2 = devicePressure.GetValueOrDefault();
					num4 = (float)((double)valueOrDefault + (double)(valueOrDefault2 - valueOrDefault) * t);
					goto IL_010e;
				}
			}
			num4 = null;
			goto IL_010e;
			IL_010e:
			float? devicePressure2 = num4;
			nodes.Add(new InkNode(val, inkNode.Radius + (inkNode2.Radius - inkNode.Radius) * t, (float)((double)inkNode.Pressure + (double)(inkNode2.Pressure - inkNode.Pressure) * t)));
			samples.Add(new InkSample(inkSample.Position + (inkSample2.Position - inkSample.Position) * t, inkSample.ScreenPosition + (inkSample2.ScreenPosition - inkSample.ScreenPosition) * t, inkSample.TimeMs + (inkSample2.TimeMs - inkSample.TimeMs) * t, devicePressure2));
		}
		void Flush()
		{
			if (nodes.Count > 1)
			{
				fragments.Add(InkBuilder.Restore(record with
				{
					Samples = samples.ToArray(),
					Nodes = nodes.ToArray(),
					RawSamples = null,
					StablePrefixCount = ((record.Algorithm >= 2) ? InkBuilder.StablePrefixForCount(nodes.Count) : 0)
				}));
			}
			nodes.Clear();
			samples.Clear();
		}
	}

	private static List<double> Boundaries(InkNode p, InkNode q, Point a, Point b, double radius)
	{
		Vector val = b - a;
		Vector val2 = q.Position - p.Position;
		double lengthSquared = val.LengthSquared;
		double num = ((lengthSquared > 1E-12) ? (Vector.Multiply(p.Position - a, val) / lengthSquared) : 0.0);
		double num2 = ((lengthSquared > 1E-12) ? (Vector.Multiply(val2, val) / lengthSquared) : 0.0);
		List<double> list = new List<double> { 0.0, 1.0 };
		if (Math.Abs(num2) > 1E-12)
		{
			AddRoot(list, (0.0 - num) / num2);
			AddRoot(list, (1.0 - num) / num2);
		}
		list.Sort();
		List<double> result = new List<double>(list);
		double num3 = radius + p.Radius;
		double num4 = q.Radius - p.Radius;
		for (int i = 0; i < list.Count - 1; i++)
		{
			double left = list[i];
			double right = list[i + 1];
			double num5 = num + num2 * (left + right) / 2.0;
			Vector val3 = p.Position - a;
			Vector val4 = val2;
			if (num5 >= 1.0)
			{
				val3 -= val;
			}
			else if (num5 > 0.0)
			{
				val3 -= val * num;
				val4 -= val * num2;
			}
			double num6 = val4.LengthSquared - num4 * num4;
			double num7 = 2.0 * (Vector.Multiply(val3, val4) - num3 * num4);
			double num8 = val3.LengthSquared - num3 * num3;
			if (Math.Abs(num6) < 1E-12)
			{
				if (Math.Abs(num7) > 1E-12)
				{
					Root((0.0 - num8) / num7);
				}
				continue;
			}
			double num9 = num7 * num7 - 4.0 * num6 * num8;
			if (num9 >= 0.0)
			{
				double num10 = Math.Sqrt(num9);
				Root((0.0 - num7 - num10) / (2.0 * num6));
				Root((0.0 - num7 + num10) / (2.0 * num6));
			}
			void Root(double root)
			{
				if (root > left && root < right)
				{
					AddRoot(result, root);
				}
			}
		}
		result.Sort();
		return result;
	}

	private static bool Intersects(InkNode[] nodes, Point a, Point b, double radius)
	{
		Rect val = new Rect(a, b);
		val.Inflate(radius, radius);
		for (int i = 0; i < nodes.Length - 1; i++)
		{
			InkNode p = nodes[i];
			InkNode q = nodes[i + 1];
			Rect val2 = new Rect(p.Position, q.Position);
			val2.Inflate(Math.Max(p.Radius, q.Radius), Math.Max(p.Radius, q.Radius));
			if (!val.IntersectsWith(val2))
			{
				continue;
			}
			List<double> list = Boundaries(p, q, a, b, radius);
			for (int j = 0; j < list.Count - 1; j++)
			{
				double num = (list[j] + list[j + 1]) / 2.0;
				if (Distance(p.Position + (q.Position - p.Position) * num, a, b) <= radius + p.Radius + (q.Radius - p.Radius) * num)
				{
					return true;
				}
			}
		}
		return false;
	}

	private static void AddRoot(List<double> roots, double value)
	{
		if (value > 0.0 && value < 1.0)
		{
			roots.Add(value);
		}
	}

	private static double Distance(Point p, Point a, Point b)
	{
		Vector val = b - a;
		double num = ((val.LengthSquared > 1E-12) ? Math.Clamp(Vector.Multiply(p - a, val) / val.LengthSquared, 0.0, 1.0) : 0.0);
		Vector val2 = p - (a + val * num);
		return val2.Length;
	}
}
