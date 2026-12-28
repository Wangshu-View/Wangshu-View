using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using OpenCvSharp;

namespace Exhibit.Scanning.Experimental;

public static class PaperEdgeRefiner
{
	private sealed record Sample(Point2f Point, double Along, double Contrast);

	private readonly record struct Line(double Nx, double Ny, double C)
	{
		public double At(Point2f p)
		{
			return Nx * (double)p.X + Ny * (double)p.Y + C;
		}
	}

	public static RefinementResult Refine(Mat source, Point2f[] coarse, CancellationToken ct = default(CancellationToken))
	{
		ct.ThrowIfCancellationRequested();
		if (source.Empty() || source.Type() != MatType.CV_8UC3 || source.Total() > 40000000)
		{
			throw new ArgumentException("Expected BGR8 image within 40MP budget.", "source");
		}
		if (coarse.Length != 4 || coarse.Any((Point2f p) =>
		{
			return !float.IsFinite(p.X) || !float.IsFinite(p.Y) || p.X < 0f || p.Y < 0f || p.X > (float)(source.Width - 1) || p.Y > (float)(source.Height - 1);
		}) || !Cv2.IsContourConvex((IEnumerable<Point2f>)coarse))
		{
			throw new ArgumentException("Four finite, convex, in-image clockwise points required.", "coarse");
		}
		for (int num = 0; num < 4; num++)
		{
			Point2f val = coarse[num];
			Point2f val2 = coarse[(num + 1) % 4];
			Point2f val3 = coarse[(num + 2) % 4];
			if ((val2.X - val.X) * (val3.Y - val2.Y) - (val2.Y - val.Y) * (val3.X - val2.X) <= 1f || Distance(val, val2) < 8.0)
			{
				throw new ArgumentException("Clockwise non-degenerate corners required.", "coarse");
			}
		}
		List<EdgeEvidence> evidence = new List<EdgeEvidence>();
		double num2 = Math.Min(1.0, 1600.0 / (double)Math.Max(source.Width, source.Height));
		Mat val4 = new Mat();
		try
		{
			Mat val5 = new Mat();
			try
			{
				Mat val6 = new Mat();
				try
				{
					Cv2.Resize(source, val4, new Size(Math.Max(2, (int)Math.Round((double)source.Width * num2)), Math.Max(2, (int)Math.Round((double)source.Height * num2))), 0.0, 0.0, (InterpolationFlags)3);
					Cv2.CvtColor(val4, val5, (ColorConversionCodes)6, 0, (AlgorithmHint)0);
					Cv2.GaussianBlur(val5, val5, new Size(5, 5), 1.0, 0.0, (BorderTypes)4, (AlgorithmHint)0);
					val5.ConvertTo(val6, MatType.CV_32FC1, 1.0, 0.0);
					int width = val6.Width;
					int height = val6.Height;
					float[] array = new float[width * height];
					Marshal.Copy(val6.Data, array, 0, array.Length);
					double sx = (double)width / (double)source.Width;
					double sy = (double)height / (double)source.Height;
					Point2f[] q = ((IEnumerable<Point2f>)coarse).Select((Func<Point2f, Point2f>)((Point2f p) =>
					{
						return new Point2f((float)(((double)p.X + 0.5) * sx - 0.5), (float)(((double)p.Y + 0.5) * sy - 0.5));
					})).ToArray();
					double shortest = Enumerable.Range(0, 4).Min((int i) =>
					{
						return Distance(q[i], q[(i + 1) % 4]);
					});
					double num3 = Math.Clamp(shortest * 0.18, 12.0, 180.0);
					double distance = Math.Clamp(shortest * 0.009, 3.0, 10.0);
					double tolerance = Math.Clamp(shortest * 0.006, 2.0, 5.0);
					List<Line> list = new List<Line>();
					for (int num4 = 0; num4 < 4; num4++)
					{
						ct.ThrowIfCancellationRequested();
						Point2f val7 = q[num4];
						Point2f val8 = q[(num4 + 1) % 4];
						double num5 = Distance(val7, val8);
						double num6 = (double)(0f - (val8.Y - val7.Y)) / num5;
						double num7 = (double)(val8.X - val7.X) / num5;
						List<Sample> list2 = new List<Sample>();
						for (int num8 = 0; num8 < 80; num8++)
						{
							double num9 = 0.06 + 0.88 * (double)num8 / 79.0;
							double num10 = (double)val7.X + num9 * (double)(val8.X - val7.X);
							double num11 = (double)val7.Y + num9 * (double)(val8.Y - val7.Y);
							double num12 = double.NegativeInfinity;
							Sample sample = null;
							for (int num13 = -(int)num3; (double)num13 <= num3; num13++)
							{
								double num14 = num10 + num6 * (double)num13;
								double num15 = num11 + num7 * (double)num13;
								double num16 = Plateau(array, width, height, num14, num15, num6, num7, distance);
								double num17 = Plateau(array, width, height, num14, num15, 0.0 - num6, 0.0 - num7, distance);
								if (!double.IsFinite(num16) || !double.IsFinite(num17) || num16 < 65.0 || num17 > num16 * 0.83)
								{
									continue;
								}
								double num18 = num16 - num17;
								if (!(num18 < 16.0))
								{
									double num19 = num18 - (double)Math.Abs(num13) * 0.025;
									if (num19 > num12)
									{
										num12 = num19;
										sample = new Sample(new Point2f((float)num14, (float)num15), num9, num18);
									}
								}
							}
							if ((object)sample != null)
							{
								list2.Add(sample);
							}
						}
						Line? line = Fit(list2, num6, num7, tolerance, ct);
						if (!line.HasValue)
						{
							evidence.Add(new EdgeEvidence(num4, 80, list2.Count, 0, 0.0, 0.0, "NoConsistentLine", null));
							list.Add(new Line(double.NaN, double.NaN, double.NaN));
							continue;
						}
						Line line2 = line.Value;
						Sample[] array2 = list2.Where((Sample s) =>
						{
							return Math.Abs(line2.At(s.Point)) <= tolerance;
						}).ToArray();
						double num20 = ((array2.Length == 0) ? 0.0 : (array2.Max((Sample s) => s.Along) - array2.Min((Sample s) => s.Along)));
						double num21 = ((array2.Length == 0) ? 0.0 : array2.Select((Sample s) => s.Contrast).Order().ElementAt(array2.Length / 2));
						bool flag = (double)array2.Length >= 44.0 && num20 >= 0.65 && num21 >= 20.0;
						evidence.Add(new EdgeEvidence(num4, 80, list2.Count, array2.Length, num20, num21, flag ? "Supported" : "InsufficientSupport", new double[3] { line2.Nx, line2.Ny, line2.C }));
						list.Add(flag ? line2 : new Line(double.NaN, double.NaN, double.NaN));
					}
					if (list.Any((Line l) => !double.IsFinite(l.C)))
					{
						return Keep("SomeEdgesUncertain: preserve model quad");
					}
					Point2f[] array3 = Intersect(list);
					if (array3 == null || !Cv2.IsContourConvex((IEnumerable<Point2f>)array3))
					{
						return Keep("InvalidIntersections");
					}
					if (array3.Zip(q).Any(((Point2f First, Point2f Second) p) =>
					{
						return Distance(p.First, p.Second) > shortest * 0.25;
					}))
					{
						return Keep("CorrectionTooLarge");
					}
					double num22 = Math.Abs(Cv2.ContourArea((IEnumerable<Point2f>)array3, false)) / Math.Abs(Cv2.ContourArea((IEnumerable<Point2f>)q, false));
					if ((num22 < 0.65 || num22 > 1.5) ? true : false)
					{
						return Keep("AreaChangeTooLarge");
					}
					double margin = Math.Max(2.0, shortest * 0.008);
					Point2f[] expanded = Intersect(list.Select((Line l) => l with
					{
						C = l.C + margin
					}).ToArray());
					if (expanded == null)
					{
						return Keep("InvalidSafetyMargin");
					}
					Point2f[] array4 = ((IEnumerable<Point2f>)expanded).Select((Func<Point2f, Point2f>)((Point2f p) =>
					{
						return new Point2f((float)(((double)p.X + 0.5) / sx - 0.5), (float)(((double)p.Y + 0.5) / sy - 0.5));
					})).ToArray();
					if (array4.Any((Point2f p) =>
					{
						return p.X < 0f || p.Y < 0f || p.X > (float)(source.Width - 1) || p.Y > (float)(source.Height - 1);
					}))
					{
						return Keep("SafetyMarginOutsideImage");
					}
					if (array3.Any((Point2f p) =>
					{
						return Cv2.PointPolygonTest((IEnumerable<Point2f>)expanded, p, false) < 0.0;
					}))
					{
						return Keep("SafetyContainmentFailed");
					}
					ct.ThrowIfCancellationRequested();
					return new RefinementResult(array4, Applied: true, "FourSupportedPaperEdgesWithOutwardMargin", evidence.ToArray(), margin / Math.Min(sx, sy));
				}
				finally
				{
					((IDisposable)val6)?.Dispose();
				}
			}
			finally
			{
				((IDisposable)val5)?.Dispose();
			}
		}
		finally
		{
			((IDisposable)val4)?.Dispose();
		}
		RefinementResult Keep(string why)
		{
			return new RefinementResult(coarse.ToArray(), Applied: false, why, evidence.ToArray(), 0.0);
		}
	}

	private static Line? Fit(List<Sample> samples, double nx, double ny, double tolerance, CancellationToken ct)
	{
		if (samples.Count < 20)
		{
			return null;
		}
		Line? best = null;
		double num = 0.0;
		for (int i = 0; i < samples.Count; i++)
		{
			if (i % 8 == 0)
			{
				ct.ThrowIfCancellationRequested();
			}
			for (int j = i + 1; j < samples.Count; j++)
			{
				if (samples[j].Along - samples[i].Along < 0.25)
				{
					continue;
				}
				Point2f point = samples[i].Point;
				Point2f point2 = samples[j].Point;
				double num2 = Distance(point, point2);
				if (num2 < 1.0)
				{
					continue;
				}
				double num3 = (double)(0f - (point2.Y - point.Y)) / num2;
				double num4 = (double)(point2.X - point.X) / num2;
				if (num3 * nx + num4 * ny < Math.Cos(Math.PI / 10.0))
				{
					continue;
				}
				Line value = new Line(num3, num4, (0.0 - num3) * (double)point.X - num4 * (double)point.Y);
				int num5 = 0;
				double num6 = 0.0;
				foreach (Sample sample in samples)
				{
					if (Math.Abs(value.At(sample.Point)) <= tolerance)
					{
						num5++;
						num6 += sample.Contrast;
					}
				}
				double num7 = (double)num5 + num6 * 0.0001;
				if (num7 > num)
				{
					num = num7;
					best = value;
				}
			}
		}
		if (!best.HasValue)
		{
			return null;
		}
		Point2f[] array = samples.Where((Sample s) =>
		{
			return Math.Abs(best.Value.At(s.Point)) <= tolerance;
		}).Select((Sample s) =>
		{
			return s.Point;
		}).ToArray();
		if (array.Length < 10)
		{
			return null;
		}
		Line2D val = Cv2.FitLine((IEnumerable<Point2f>)array, (DistanceTypes)7, 0.0, 0.01, 0.01);
		double num8 = 0.0 - val.Vy;
		double num9 = val.Vx;
		if (num8 * nx + num9 * ny < 0.0)
		{
			num8 = 0.0 - num8;
			num9 = 0.0 - num9;
		}
		if (num8 * nx + num9 * ny < Math.Cos(Math.PI / 10.0))
		{
			return null;
		}
		return new Line(num8, num9, (0.0 - num8) * val.X1 - num9 * val.Y1);
	}

	private static Point2f[]? Intersect(IReadOnlyList<Line> lines)
	{
		Point2f[] array = new Point2f[4];
		for (int i = 0; i < 4; i++)
		{
			Line line = lines[(i + 3) % 4];
			Line line2 = lines[i];
			double num = line.Nx * line2.Ny - line2.Nx * line.Ny;
			if (!double.IsFinite(num) || Math.Abs(num) < 0.2)
			{
				return null;
			}
			array[i] = new Point2f((float)((line.Ny * line2.C - line2.Ny * line.C) / num), (float)((line2.Nx * line.C - line.Nx * line2.C) / num));
		}
		return array;
	}

	private static double Plateau(float[] pixels, int width, int height, double x, double y, double nx, double ny, double distance)
	{
		double num = 0.0;
		for (int i = 0; i < 3; i++)
		{
			double num2 = 0.65 + 0.35 * (double)i;
			double num3 = x + nx * distance * num2;
			double num4 = y + ny * distance * num2;
			if (num3 < 0.0 || num4 < 0.0 || num3 >= (double)(width - 1) || num4 >= (double)(height - 1))
			{
				return double.NaN;
			}
			int num5 = (int)num3;
			int num6 = (int)num4;
			double num7 = num3 - (double)num5;
			double num8 = num4 - (double)num6;
			num += (1.0 - num8) * ((1.0 - num7) * (double)pixels[num6 * width + num5] + num7 * (double)pixels[num6 * width + num5 + 1]) + num8 * ((1.0 - num7) * (double)pixels[(num6 + 1) * width + num5] + num7 * (double)pixels[(num6 + 1) * width + num5 + 1]);
		}
		return num / 3.0;
	}

	private static double Distance(Point2f a, Point2f b)
	{
		return Math.Sqrt((double)(a.X - b.X) * (double)(a.X - b.X) + (double)(a.Y - b.Y) * (double)(a.Y - b.Y));
	}
}
