using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.ML.OnnxRuntime;
using OpenCvSharp;

namespace Exhibit.Scanning.Experimental;

public static class ScanExperiment
{
	public static Analysis Analyze(Mat original, CancellationToken ct = default(CancellationToken), Action<string>? progress = null)
	{
		ValidateImage(original);
		ct.ThrowIfCancellationRequested();
		Analysis analysis;
		try
		{
			analysis = DocAlignerDetector.TryAnalyze(original, ct, progress);
		}
		catch (OnnxRuntimeException ex)
		{
			OnnxRuntimeException ex2 = ex;
			ct.ThrowIfCancellationRequested();
			progress?.Invoke("detect-traditional-fallback");
			return AnalyzeTraditional(original, ct) with
			{
				Backend = "opencv-traditional-inference-fallback",
				Reason = "Model inference unavailable: " + ((Exception)(object)ex2).Message
			};
		}
		if ((object)analysis?.Recommended != null)
		{
			return analysis;
		}
		Analysis analysis2 = AnalyzeTraditional(original, ct);
		Analysis analysis3;
		if ((object)analysis2.Recommended == null)
		{
			analysis3 = analysis;
			if ((object)analysis3 == null)
			{
				return analysis2;
			}
		}
		else
		{
			analysis3 = analysis2 with
			{
				Backend = (((object)analysis == null) ? "opencv-traditional" : "opencv-traditional-model-uncertain-fallback")
			};
		}
		return analysis3;
	}

	public static Analysis AnalyzeTraditional(Mat original, CancellationToken ct = default(CancellationToken))
	{
		ValidateImage(original);
		ct.ThrowIfCancellationRequested();
		double num = Math.Min(1.0, 1280.0 / (double)Math.Max(original.Width, original.Height));
		Mat small = new Mat();
		try
		{
			Cv2.Resize(original, small, new Size(Math.Max(2, (int)Math.Round((double)original.Width * num)), Math.Max(2, (int)Math.Round((double)original.Height * num))), 0.0, 0.0, (InterpolationFlags)3);
			Mat val = new Mat();
			try
			{
				Mat val2 = new Mat();
				try
				{
					Cv2.CvtColor(small, val, (ColorConversionCodes)6, 0, (AlgorithmHint)0);
					Cv2.GaussianBlur(val, val, new Size(3, 3), 0.0, 0.0, (BorderTypes)4, (AlgorithmHint)0);
					Cv2.Canny(val, val2, 40.0, 120.0, 3, false);
					Point[][] collection = default;
					HierarchyIndex[] array = default;
					Cv2.FindContours(val2, out collection, out array, (RetrievalModes)0, (ContourApproximationModes)2, null);
					List<Point[]> list = new List<Point[]>(collection);
					Mat val3 = new Mat();
					try
					{
						int[] array2 = new int[5] { 80, 110, 140, 170, 200 };
						Point[][] array3 = default;
						foreach (int num2 in array2)
						{
							ct.ThrowIfCancellationRequested();
							Cv2.Threshold(val, val3, (double)num2, 255.0, (ThresholdTypes)0);
							Cv2.FindContours(val3, out array3, out array, (RetrievalModes)0, (ContourApproximationModes)2, null);
							Point[][] array4 = array3;
							foreach (Point[] array5 in array4)
							{
								if (!(Math.Abs(Cv2.ContourArea((IEnumerable<Point>)array5, false)) < (double)small.Total() * 0.12))
								{
									list.Add(Cv2.ConvexHull((IEnumerable<Point>)array5, false));
								}
							}
						}
						List<Candidate> list2 = new List<Candidate>();
						foreach (Point[] item in list)
						{
							ct.ThrowIfCancellationRequested();
							Point[] array6 = Cv2.ApproxPolyDP((IEnumerable<Point>)item, 0.02 * Cv2.ArcLength((IEnumerable<Point>)item, true), true);
							if (array6.Length != 4 || !Cv2.IsContourConvex((IEnumerable<Point>)array6))
							{
								continue;
							}
							double num3 = Math.Abs(Cv2.ContourArea((IEnumerable<Point>)array6, false)) / ((double)small.Width * (double)small.Height);
							if (num3 < 0.12 || array6.Any((Point p) =>
							{
								return p.X <= 2 || p.Y <= 2 || p.X >= small.Width - 3 || p.Y >= small.Height - 3;
							}))
							{
								continue;
							}
							Point2f center = new Point2f((float)array6.Average((Point p) =>
							{
								return p.X;
							}), (float)array6.Average((Point p) =>
							{
								return p.Y;
							}));
							Point[] sorted = array6.OrderBy((Point p) =>
							{
								return Math.Atan2((float)p.Y - center.Y, (float)p.X - center.X);
							}).ToArray();
							int first = Array.IndexOf(sorted, sorted.MinBy((Point p) =>
							{
								return p.X + p.Y;
							}));
							Point2f[] corners = Enumerable.Range(0, 4).Select((int num5) =>
							{
								return sorted[(first + num5) % 4];
							}).Select((Func<Point, Point2f>)((Point p) =>
							{
								return new Point2f((float)(((double)p.X + 0.5) * (double)original.Width / (double)small.Width - 0.5), (float)(((double)p.Y + 0.5) * (double)original.Height / (double)small.Height - 0.5));
							}))
								.ToArray();
							double tolerance = Math.Sqrt((double)original.Width * (double)original.Width + (double)original.Height * (double)original.Height) * 0.015;
							int num4 = list2.FindIndex((Candidate c) => c.Corners.Zip(corners).All(((Point2f First, Point2f Second) p) =>
							{
								return Distance(p.First, p.Second) < tolerance;
							}));
							if (num4 < 0)
							{
								list2.Add(new Candidate(corners, num3));
							}
							else if (num3 > list2[num4].Score)
							{
								list2[num4] = new Candidate(corners, num3);
							}
						}
						Candidate[] array7 = list2.OrderByDescending((Candidate c) => c.Score).ToArray();
						if (array7.Length == 0)
						{
							return new Analysis(null, array7, "NoReliableBoundary");
						}
						if (array7.Length > 1 && array7[1].Score > array7[0].Score * 0.8)
						{
							return new Analysis(null, array7, "AmbiguousPages");
						}
						return new Analysis(array7[0], array7, null);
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
			if (small != null)
			{
				((IDisposable)small).Dispose();
			}
		}
	}

	public static Mat Correct(Mat original, Point2f[] corners, ScanPreset preset, int maxEdge = 6000, long maxPixels = 24000000L, CancellationToken ct = default(CancellationToken))
	{
		return Correct(original, corners, ScanOptions.For(preset), maxEdge, maxPixels, ct);
	}

	public static Mat Correct(Mat original, Point2f[] corners, ScanOptions options, int maxEdge = 6000, long maxPixels = 24000000L, CancellationToken ct = default(CancellationToken))
	{
		ValidateImage(original);
		options.Validate();
		if (maxEdge < 2 || maxPixels < 4)
		{
			throw new ArgumentOutOfRangeException("maxEdge");
		}
		if (corners.Length != 4 || corners.Any((Point2f p) =>
		{
			return !float.IsFinite(p.X) || !float.IsFinite(p.Y) || p.X < 0f || p.Y < 0f || p.X > (float)(original.Width - 1) || p.Y > (float)(original.Height - 1);
		}))
		{
			throw new ArgumentException("Four finite in-image corners required.", "corners");
		}
		for (int num = 0; num < 4; num++)
		{
			Point2f val = corners[num];
			Point2f val2 = corners[(num + 1) % 4];
			Point2f val3 = corners[(num + 2) % 4];
			if ((double)(val2.X - val.X) * (double)(val3.Y - val2.Y) - (double)(val2.Y - val.Y) * (double)(val3.X - val2.X) <= 1.0 || Distance(val, val2) < 2.0)
			{
				throw new ArgumentException("Convex clockwise non-degenerate corners required.", "corners");
			}
		}
		double num2 = Math.Max(Distance(corners[0], corners[1]), Distance(corners[2], corners[3])) + 1.0;
		double num3 = Math.Max(Distance(corners[1], corners[2]), Distance(corners[3], corners[0])) + 1.0;
		double num4 = Math.Min(1.0, Math.Min((double)maxEdge / Math.Max(num2, num3), Math.Sqrt((double)maxPixels / (num2 * num3))));
		int num5 = (int)Math.Floor(num2 * num4);
		int num6 = (int)Math.Floor(num3 * num4);
		if (num5 < 2 || num6 < 2)
		{
			throw new ArgumentException("Output budget too small.");
		}
		ct.ThrowIfCancellationRequested();
		Mat perspectiveTransform = Cv2.GetPerspectiveTransform((IEnumerable<Point2f>)corners, (IEnumerable<Point2f>)new Point2f[4]
		{
			new Point2f(0f, 0f),
			new Point2f((float)(num5 - 1), 0f),
			new Point2f((float)(num5 - 1), (float)(num6 - 1)),
			new Point2f(0f, (float)(num6 - 1))
		});
		try
		{
			Mat val4 = new Mat();
			try
			{
				Cv2.WarpPerspective(original, val4, perspectiveTransform, new Size(num5, num6), (InterpolationFlags)1, (BorderTypes)0, null, (AlgorithmHint)0);
				ct.ThrowIfCancellationRequested();
				ApplyPreset(val4, options, ct);
				ct.ThrowIfCancellationRequested();
				return val4;
			}
			catch
			{
				((CvObject)val4).Dispose();
				throw;
			}
		}
		finally
		{
			((IDisposable)perspectiveTransform)?.Dispose();
		}
	}

	public static void ApplyPreset(Mat image, ScanOptions options, CancellationToken ct = default(CancellationToken), Action<PaperLightReport>? report = null, DocResPaperLight? paperLight = null)
	{
		ValidateImage(image);
		options.Validate();
		ct.ThrowIfCancellationRequested();
		if (options.Preset == ScanPreset.OriginalColor)
		{
			return;
		}
		if (options.Preset == ScanPreset.Clean && options.DocResPaperLight)
		{
			PaperLightReport obj = (paperLight ?? DocResPaperLight.Shared).TryApply(image, ct);
			report?.Invoke(obj);
		}
		double num = Math.Min(1.0, 640.0 / (double)Math.Max(image.Width, image.Height));
		Mat val = new Mat();
		try
		{
			Mat val2 = new Mat();
			try
			{
				Mat val3 = new Mat();
				try
				{
					Mat val4 = new Mat();
					try
					{
						Cv2.Resize(image, val, new Size(Math.Max(2, (int)Math.Round((double)image.Width * num)), Math.Max(2, (int)Math.Round((double)image.Height * num))), 0.0, 0.0, (InterpolationFlags)3);
						Cv2.CvtColor(val, val2, (ColorConversionCodes)6, 0, (AlgorithmHint)0);
						int num2 = Math.Max(3, (int)((double)Math.Min(val.Width, val.Height) * 0.025));
						Mat structuringElement = Cv2.GetStructuringElement((MorphShapes)2, new Size(num2 * 2 + 1, num2 * 2 + 1));
						try
						{
							Cv2.MorphologyEx(val2, val3, (MorphTypes)3, structuringElement, null, 1, (BorderTypes)0, null);
							Cv2.GaussianBlur(val3, val3, new Size(0, 0), (double)num2, 0.0, (BorderTypes)4, (AlgorithmHint)0);
							Cv2.Resize(val3, val4, image.Size(), 0.0, 0.0, (InterpolationFlags)1);
							int width = image.Width;
							int height = image.Height;
							byte[] array = new byte[width * 3];
							byte[] array2 = new byte[width];
							for (int i = 0; i < height; i++)
							{
								if (i % 64 == 0)
								{
									ct.ThrowIfCancellationRequested();
								}
								Marshal.Copy(image.Ptr(i), array, 0, array.Length);
								Marshal.Copy(val4.Ptr(i), array2, 0, array2.Length);
								for (int j = 0; j < width; j++)
								{
									int num3 = j * 3;
									byte b = array[num3];
									byte b2 = array[num3 + 1];
									byte b3 = array[num3 + 2];
									double num4 = 0.114 * (double)(int)b + 0.587 * (double)(int)b2 + 0.299 * (double)(int)b3;
									int num5 = Math.Max(100, (int)array2[j]);
									double num6 = options.PaperBrightness * Math.Pow(Math.Clamp(num4 / (double)num5, 0.0, 1.06), 1.0 + options.InkStrength);
									if (options.Preset == ScanPreset.Clean)
									{
										double num7 = Math.Clamp((num4 / (double)num5 - 0.1) / 0.82, 0.0, 1.0);
										num7 = num7 * num7 * (3.0 - 2.0 * num7);
										double num8 = options.PaperBrightness * Math.Pow(num7, 1.0 + 2.0 * options.InkStrength);
										int num9 = Math.Max(b3, Math.Max(b2, b)) - Math.Min(b3, Math.Min(b2, b));
										double num10 = Math.Clamp(1.0 - (double)num9 / 40.0, 0.0, 1.0);
										num6 = num10 * num8 + (1.0 - num10) * num6;
									}
									double num11 = ((num4 < 1.0) ? 1.0 : Math.Clamp(((1.0 - options.BackgroundStrength) * num4 + options.BackgroundStrength * num6) / num4, (options.Preset == ScanPreset.Clean) ? 0.15 : 0.65, (options.Preset == ScanPreset.Clean) ? 2.5 : 1.6));
									byte b4 = Math.Max(b3, Math.Max(b2, b));
									if (b4 > 0)
									{
										num11 = Math.Min(num11, 250.0 / (double)(int)b4);
									}
									int num12 = b4 - Math.Min(b3, Math.Min(b2, b));
									double num13 = options.Warmth * Math.Clamp(1.0 - (double)num12 / 25.0, 0.0, 1.0) * Math.Clamp((num4 / (double)num5 - 0.7) / 0.25, 0.0, 1.0);
									array[num3] = (byte)Math.Clamp((int)Math.Round((double)(int)b * num11 * (1.0 - 0.045 * num13)), 0, 255);
									array[num3 + 1] = (byte)Math.Clamp((int)Math.Round((double)(int)b2 * num11 * (1.0 - 0.015 * num13)), 0, 255);
									array[num3 + 2] = (byte)Math.Clamp((int)Math.Round((double)(int)b3 * num11), 0, 255);
								}
								Marshal.Copy(array, 0, image.Ptr(i), array.Length);
							}
						}
						finally
						{
							((IDisposable)structuringElement)?.Dispose();
						}
					}
					finally
					{
						((IDisposable)val4)?.Dispose();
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

	private static double Distance(Point2f a, Point2f b)
	{
		return Math.Sqrt(Math.Pow(a.X - b.X, 2.0) + Math.Pow(a.Y - b.Y, 2.0));
	}

	private static void ValidateImage(Mat image)
	{
		if (image.Empty() || image.Type() != MatType.CV_8UC3 || image.Width < 2 || image.Height < 2 || image.Total() > 40000000)
		{
			throw new ArgumentException("Already oriented BGR8 image of 2..40MP bounds required.");
		}
	}
}
