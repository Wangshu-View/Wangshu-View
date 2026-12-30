using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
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
							EnhancePixels(image, val4, options, ct);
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


	/// <summary>
	/// 向量化前的高耗时逐像素循环优化：直接用指针读写像素、按行并行，并把两次 Math.Pow 换成
	/// 4096 档查找表（误差小于 0.1 灰阶）。保持原有提亮/净化/暖纸公式不变。
	/// </summary>
	private static unsafe void EnhancePixels(Mat image, Mat paperMap, ScanOptions options, CancellationToken ct)
	{
		int width = image.Width;
		int height = image.Height;
		long stride = image.Step();
		long paperStride = paperMap.Step();
		byte* data = (byte*)image.Data;
		byte* paper = (byte*)paperMap.Data;
		const int LutSize = 4096;
		double[] primaryLut = new double[LutSize];
		double[] cleanLut = new double[LutSize];
		double exponent = 1.0 + options.InkStrength;
		double cleanExponent = 1.0 + 2.0 * options.InkStrength;
		for (int i = 0; i < LutSize; i++)
		{
			double t = (double)i / (LutSize - 1);
			primaryLut[i] = options.PaperBrightness * Math.Pow(t * 1.06, exponent);
			cleanLut[i] = options.PaperBrightness * Math.Pow(t, cleanExponent);
		}
		bool clean = options.Preset == ScanPreset.Clean;
		double backgroundStrength = options.BackgroundStrength;
		double warmth = options.Warmth;
		double lowClamp = clean ? 0.15 : 0.65;
		double highClamp = clean ? 2.5 : 1.6;
		double scaleLut = (LutSize - 1) / 1.06;
		double scaleClean = LutSize - 1;
		Parallel.For(0, height, new ParallelOptions
		{
			CancellationToken = ct,
			MaxDegreeOfParallelism = Math.Min(Environment.ProcessorCount, 8)
		}, delegate(int row)
		{
			if ((row & 63) == 0)
			{
				ct.ThrowIfCancellationRequested();
			}
			byte* line = data + row * stride;
			byte* bg = paper + row * paperStride;
			for (int j = 0; j < width; j++)
			{
				int idx = j * 3;
				byte b = line[idx];
				byte g = line[idx + 1];
				byte r = line[idx + 2];
				double luma = 0.114 * (double)(int)b + 0.587 * (double)(int)g + 0.299 * (double)(int)r;
				int paperValue = bg[j];
				if (paperValue < 100)
				{
					paperValue = 100;
				}
				double raw = luma / (double)paperValue;
				double ratio = raw;
				if (ratio < 0.0)
				{
					ratio = 0.0;
				}
				else if (ratio > 1.06)
				{
					ratio = 1.06;
				}
				int lutIndex = (int)(ratio * scaleLut + 0.5);
				if (lutIndex < 0)
				{
					lutIndex = 0;
				}
				else if (lutIndex >= LutSize)
				{
					lutIndex = LutSize - 1;
				}
				double tone = primaryLut[lutIndex];
				int maxChannel = r > g ? (int)r : (int)g;
				if (b > maxChannel)
				{
					maxChannel = b;
				}
				int minChannel = r < g ? (int)r : (int)g;
				if (b < minChannel)
				{
					minChannel = b;
				}
				int satDiff = maxChannel - minChannel;
				if (clean)
				{
					double t = (raw - 0.1) / 0.82;
					if (t < 0.0)
					{
						t = 0.0;
					}
					else if (t > 1.0)
					{
						t = 1.0;
					}
					t = t * t * (3.0 - 2.0 * t);
					int ci = (int)(t * scaleClean + 0.5);
					if (ci < 0)
					{
						ci = 0;
					}
					else if (ci >= LutSize)
					{
						ci = LutSize - 1;
					}
					double chroma = 1.0 - (double)satDiff / 40.0;
					if (chroma < 0.0)
					{
						chroma = 0.0;
					}
					else if (chroma > 1.0)
					{
						chroma = 1.0;
					}
					tone = chroma * cleanLut[ci] + (1.0 - chroma) * tone;
				}
				double scale;
				if (luma < 1.0)
				{
					scale = 1.0;
				}
				else
				{
					scale = ((1.0 - backgroundStrength) * luma + backgroundStrength * tone) / luma;
					if (scale < lowClamp)
					{
						scale = lowClamp;
					}
					else if (scale > highClamp)
					{
						scale = highClamp;
					}
				}
				if (maxChannel > 0)
				{
					double cap = 250.0 / (double)maxChannel;
					if (scale > cap)
					{
						scale = cap;
					}
				}
				double warm = warmth * Math.Clamp(1.0 - (double)satDiff / 25.0, 0.0, 1.0) * Math.Clamp((raw - 0.7) / 0.25, 0.0, 1.0);
				int outB = (int)Math.Round((double)(int)b * scale * (1.0 - 0.045 * warm));
				if (outB < 0)
				{
					outB = 0;
				}
				else if (outB > 255)
				{
					outB = 255;
				}
				int outG = (int)Math.Round((double)(int)g * scale * (1.0 - 0.015 * warm));
				if (outG < 0)
				{
					outG = 0;
				}
				else if (outG > 255)
				{
					outG = 255;
				}
				int outR = (int)Math.Round((double)(int)r * scale);
				if (outR < 0)
				{
					outR = 0;
				}
				else if (outR > 255)
				{
					outR = 255;
				}
				line[idx] = (byte)outB;
				line[idx + 1] = (byte)outG;
				line[idx + 2] = (byte)outR;
			}
		});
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
