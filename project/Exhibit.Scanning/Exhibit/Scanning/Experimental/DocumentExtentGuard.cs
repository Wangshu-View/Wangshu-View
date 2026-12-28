using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using OpenCvSharp;

namespace Exhibit.Scanning.Experimental;

public static class DocumentExtentGuard
{
	public static ExtentCheck Evaluate(Mat source, Point2f[] corners, CancellationToken ct = default(CancellationToken))
	{
		ct.ThrowIfCancellationRequested();
		if (source.Empty() || source.Type() != MatType.CV_8UC3 || source.Total() > 40000000 || corners.Length != 4 || corners.Any((Point2f p) =>
		{
			return !float.IsFinite(p.X) || !float.IsFinite(p.Y) || p.X < 0f || p.Y < 0f || p.X > (float)(source.Width - 1) || p.Y > (float)(source.Height - 1);
		}) || !Cv2.IsContourConvex((IEnumerable<Point2f>)corners))
		{
			throw new ArgumentException("Expected BGR8 and four finite convex in-image corners.");
		}
		for (int num = 0; num < 4; num++)
		{
			Point2f val = corners[num];
			Point2f val2 = corners[(num + 1) % 4];
			Point2f val3 = corners[(num + 2) % 4];
			if ((double)(val2.X - val.X) * (double)(val3.Y - val2.Y) - (double)(val2.Y - val.Y) * (double)(val3.X - val2.X) <= 1.0)
			{
				throw new ArgumentException("Clockwise non-degenerate corners required.");
			}
		}
		double num2 = Math.Min(1.0, 1000.0 / (double)Math.Max(source.Width, source.Height));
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
					Cv2.GaussianBlur(val4, val5, new Size(9, 9), 2.0, 0.0, (BorderTypes)4, (AlgorithmHint)0);
					Cv2.CvtColor(val4, val6, (ColorConversionCodes)6, 0, (AlgorithmHint)0);
					double sx = (double)val5.Width / (double)source.Width;
					double sy = (double)val5.Height / (double)source.Height;
					Point2f[] q = ((IEnumerable<Point2f>)corners).Select((Func<Point2f, Point2f>)((Point2f p) =>
					{
						return new Point2f((float)(((double)p.X + 0.5) * sx - 0.5), (float)(((double)p.Y + 0.5) * sy - 0.5));
					})).ToArray();
					double num3 = Enumerable.Range(0, 4).Min((int i) =>
					{
						return q[i].DistanceTo(q[(i + 1) % 4]);
					});
					if (num3 < 64.0)
					{
						return new ExtentCheck(ContinuesOutside: false, Array.Empty<ExtentEvidence>());
					}
					int[] array = TextRowsOutside(val6, q);
					List<ExtentEvidence> list = new List<ExtentEvidence>();
					for (int num4 = 0; num4 < 4; num4++)
					{
						ct.ThrowIfCancellationRequested();
						Point2f val7 = q[num4];
						Point2f val8 = q[(num4 + 1) % 4];
						double num5 = val7.DistanceTo(val8);
						double num6 = (double)(0f - (val8.Y - val7.Y)) / num5;
						double num7 = (double)(val8.X - val7.X) / num5;
						int num8 = 0;
						int num9 = 0;
						for (int num10 = 0; num10 < 48; num10++)
						{
							double num11 = 0.1 + 0.8 * (double)num10 / 47.0;
							double num12 = (double)val7.X + num11 * (double)(val8.X - val7.X);
							double num13 = (double)val7.Y + num11 * (double)(val8.Y - val7.Y);
							Vec3b? val9 = Sample(val5, num12 + num6 * num3 * 0.04, num13 + num7 * num3 * 0.04);
							if (!val9.HasValue)
							{
								continue;
							}
							double num14 = (double)(val9.Value.Item0 + val9.Value.Item1 + val9.Value.Item2) / 3.0;
							if (num14 < 100.0)
							{
								continue;
							}
							bool flag = true;
							bool flag2 = true;
							double[] array2 = new double[3] { 0.03, 0.07, 0.12 };
							foreach (double num16 in array2)
							{
								Vec3b? val10 = Sample(val5, num12 - num6 * num3 * num16, num13 - num7 * num3 * num16);
								if (!val10.HasValue)
								{
									flag2 = false;
									break;
								}
								double num17 = Math.Max(12.0, num14 * 0.1);
								if ((double)Math.Abs(val10.Value.Item0 - val9.Value.Item0) > num17 || (double)Math.Abs(val10.Value.Item1 - val9.Value.Item1) > num17 || (double)Math.Abs(val10.Value.Item2 - val9.Value.Item2) > num17)
								{
									flag = false;
								}
							}
							if (flag2)
							{
								num8++;
								if (flag)
								{
									num9++;
								}
							}
						}
						list.Add(new ExtentEvidence(num4, num8, num9, array[num4]));
					}
					return new ExtentCheck(list.Any((ExtentEvidence e) => e.ContinuingStations >= 16 && e.TextRows >= 8), list.ToArray());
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
	}

	public static Point2f[] ConservativeBounds(Point2f[] corners, Size sourceSize)
	{
		if (sourceSize.Width < 2 || sourceSize.Height < 2 || (long)sourceSize.Width * (long)sourceSize.Height > 40000000 || corners.Length != 4 || corners.Any((Point2f p) =>
		{
			return !float.IsFinite(p.X) || !float.IsFinite(p.Y) || p.X < 0f || p.Y < 0f || p.X > (float)(sourceSize.Width - 1) || p.Y > (float)(sourceSize.Height - 1);
		}))
		{
			throw new ArgumentException("An already valid in-frame candidate is required; predictions are never clamped.");
		}
		double num = Math.Max(2.0, Enumerable.Range(0, 4).Min((int i) =>
		{
			return corners[i].DistanceTo(corners[(i + 1) % 4]);
		}) * 0.01);
		float num2 = (float)Math.Max(0.0, Math.Floor((double)corners.Min((Point2f p) =>
		{
			return p.X;
		}) - num));
		float num3 = (float)Math.Max(0.0, Math.Floor((double)corners.Min((Point2f p) =>
		{
			return p.Y;
		}) - num));
		float num4 = (float)Math.Min(sourceSize.Width - 1, Math.Ceiling((double)corners.Max((Point2f p) =>
		{
			return p.X;
		}) + num));
		float num5 = (float)Math.Min(sourceSize.Height - 1, Math.Ceiling((double)corners.Max((Point2f p) =>
		{
			return p.Y;
		}) + num));
		return new Point2f[4]
		{
			new Point2f(num2, num3),
			new Point2f(num4, num3),
			new Point2f(num4, num5),
			new Point2f(num2, num5)
		};
	}

	private static int[] TextRowsOutside(Mat gray, Point2f[] q)
	{
		int num = (int)Math.Round((q[0].DistanceTo(q[1]) + q[2].DistanceTo(q[3])) / 2.0);
		int num2 = (int)Math.Round((q[0].DistanceTo(q[3]) + q[1].DistanceTo(q[2])) / 2.0);
		int shortest = Math.Min(num, num2);
		int num3 = (int)Math.Ceiling((double)shortest * 0.3);
		Mat perspectiveTransform = Cv2.GetPerspectiveTransform((IEnumerable<Point2f>)q, (IEnumerable<Point2f>)new Point2f[4]
		{
			new Point2f((float)num3, (float)num3),
			new Point2f((float)(num3 + num), (float)num3),
			new Point2f((float)(num3 + num), (float)(num3 + num2)),
			new Point2f((float)num3, (float)(num3 + num2))
		});
		try
		{
			Mat val = new Mat();
			try
			{
				Mat val2 = new Mat();
				try
				{
					Mat val3 = new Mat();
					try
					{
						Mat joined = new Mat();
						try
						{
							Cv2.WarpPerspective(gray, val, perspectiveTransform, new Size(num + num3 * 2 + 1, num2 + num3 * 2 + 1), (InterpolationFlags)1, (BorderTypes)0, Scalar.White, (AlgorithmHint)0);
							Mat structuringElement = Cv2.GetStructuringElement((MorphShapes)0, new Size(15, 15));
							try
							{
								Mat structuringElement2 = Cv2.GetStructuringElement((MorphShapes)0, new Size(Math.Max(3, (int)((double)shortest * 0.04)), 1));
								try
								{
									Cv2.MorphologyEx(val, val2, (MorphTypes)6, structuringElement, null, 1, (BorderTypes)0, null);
									Cv2.Threshold(val2, val3, 25.0, 255.0, (ThresholdTypes)0);
									Cv2.MorphologyEx(val3, joined, (MorphTypes)3, structuringElement2, null, 1, (BorderTypes)0, null);
									int num4 = Math.Max(2, (int)((double)shortest * 0.03));
									int num5 = Math.Max(3, (int)((double)shortest * 0.24));
									return ((IEnumerable<Rect>)new Rect[4]
									{
										new Rect(num3, num3 - num4 - num5, num, num5),
										new Rect(num3 + num + num4, num3, num5, num2),
										new Rect(num3, num3 + num2 + num4, num, num5),
										new Rect(num3 - num4 - num5, num3, num5, num2)
									}).Select((Func<Rect, int>)((Rect area) =>
									{
										Mat val4 = new Mat(joined, area);
										try
										{
											Point[][] source = default;
											HierarchyIndex[] array = default;
											Cv2.FindContours(val4, out source, out array, (RetrievalModes)0, (ContourApproximationModes)2, null);
											Rect[] array2 = ((IEnumerable<Point[]>)source).Select((Func<Point[], Rect>)Cv2.BoundingRect).Where((Rect r) =>
											{
												return (double)r.Width >= (double)shortest * 0.06 && r.Height >= 2 && (double)r.Height <= (double)shortest * 0.035 && (double)r.Width >= (double)r.Height * 2.3;
											}).OrderBy((Rect r) =>
											{
												return r.Y;
											})
												.ToArray();
											int num6 = 0;
											int num7 = -1000;
											Rect[] array3 = array2;
											foreach (Rect val5 in array3)
											{
												if ((double)(val5.Y - num7) >= (double)shortest * 0.02)
												{
													num6++;
													num7 = val5.Y;
												}
											}
											return num6;
										}
										finally
										{
											((IDisposable)val4)?.Dispose();
										}
									})).ToArray();
								}
								finally
								{
									((IDisposable)structuringElement2)?.Dispose();
								}
							}
							finally
							{
								((IDisposable)structuringElement)?.Dispose();
							}
						}
						finally
						{
							if (joined != null)
							{
								((IDisposable)joined).Dispose();
							}
						}
					}
					finally
					{
						((IDisposable)val3)?.Dispose();
					}
				}
				finally
				{
					((IDisposable)val2)?.Dispose();
				}
			}
			finally
			{
				((IDisposable)val)?.Dispose();
			}
		}
		finally
		{
			((IDisposable)perspectiveTransform)?.Dispose();
		}
	}

	private static Vec3b? Sample(Mat image, double x, double y)
	{
		if (x < 0.0 || y < 0.0 || x > (double)(image.Width - 1) || y > (double)(image.Height - 1))
		{
			return null;
		}
		return image.At<Vec3b>((int)Math.Round(y), (int)Math.Round(x));
	}
}
