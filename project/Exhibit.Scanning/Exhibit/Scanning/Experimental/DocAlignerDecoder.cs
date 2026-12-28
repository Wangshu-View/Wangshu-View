using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using OpenCvSharp;

namespace Exhibit.Scanning.Experimental;

public static class DocAlignerDecoder
{
	public static float[] Preprocess(Mat source)
	{
		if (source.Empty() || source.Type() != MatType.CV_8UC3 || source.Total() > 40000000)
		{
			throw new ArgumentException("Expected BGR8 within 40MP");
		}
		Mat val = new Mat();
		try
		{
			Cv2.Resize(source, val, new Size(256, 256), 0.0, 0.0, (InterpolationFlags)1);
			return Channels(val);
		}
		finally
		{
			((IDisposable)val)?.Dispose();
		}
	}

	public static float[] PreprocessInset(Mat source)
	{
		if (source.Empty() || source.Type() != MatType.CV_8UC3 || source.Total() > 40000000)
		{
			throw new ArgumentException("Expected BGR8 within 40MP");
		}
		Mat val = new Mat();
		try
		{
			Mat val2 = new Mat(256, 256, MatType.CV_32FC1);
			try
			{
				Mat val3 = new Mat(256, 256, MatType.CV_32FC1);
				try
				{
					int num = (int)((double)source.Width * 0.15);
					int num2 = (int)((double)source.Height * 0.15);
					for (int i = 0; i < 256; i++)
					{
						for (int j = 0; j < 256; j++)
						{
							val2.Set<float>(i, j, (float)(((double)j + 0.5) * ((double)source.Width + 2.0 * (double)num) / 256.0 - 0.5 - (double)num));
							val3.Set<float>(i, j, (float)(((double)i + 0.5) * ((double)source.Height + 2.0 * (double)num2) / 256.0 - 0.5 - (double)num2));
						}
					}
					Cv2.Remap(source, val, val2, val3, (InterpolationFlags)1, (BorderTypes)0, new Scalar(30.0, 30.0, 30.0), (AlgorithmHint)0);
					return Channels(val);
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

	public static Point2f FromInset(Point2f p, Size sourceSize)
	{
		if (sourceSize.Width < 2 || sourceSize.Height < 2 || (long)sourceSize.Width * (long)sourceSize.Height > 40000000 || !float.IsFinite(p.X) || !float.IsFinite(p.Y))
		{
			throw new ArgumentException("Finite point and source size within 40MP required.");
		}
		return new Point2f((float)(((double)p.X + 0.5) * ((double)sourceSize.Width + 2.0 * (double)(int)((double)sourceSize.Width * 0.15)) / (double)sourceSize.Width - (double)(int)((double)sourceSize.Width * 0.15) - 0.5), (float)(((double)p.Y + 0.5) * ((double)sourceSize.Height + 2.0 * (double)(int)((double)sourceSize.Height * 0.15)) / (double)sourceSize.Height - (double)(int)((double)sourceSize.Height * 0.15) - 0.5));
	}

	private static float[] Channels(Mat resized)
	{
		float[] array = new float[196608];
		for (int i = 0; i < 256; i++)
		{
			for (int j = 0; j < 256; j++)
			{
				Vec3b val = resized.At<Vec3b>(i, j);
				int num = i * 256 + j;
				array[num] = (float)(int)val.Item0 / 255f;
				array[65536 + num] = (float)(int)val.Item1 / 255f;
				array[131072 + num] = (float)(int)val.Item2 / 255f;
			}
		}
		return array;
	}

	public static DecodedHeatmaps Decode(float[] values, int heatmapWidth, int heatmapHeight, Size originalSize)
	{
		if (heatmapWidth < 1 || heatmapHeight < 1 || values.Length != 4L * (long)heatmapWidth * heatmapHeight || originalSize.Width < 2 || originalSize.Height < 2 || (long)originalSize.Width * (long)originalSize.Height > 40000000)
		{
			throw new ArgumentException("Invalid heatmap dimensions");
		}
		List<Point2f> list = new List<Point2f>();
		float[] array = new float[4];
		Point[][] source = default;
		HierarchyIndex[] array4 = default;
		for (int i = 0; i < 4; i++)
		{
			Mat val = new Mat(heatmapHeight, heatmapWidth, MatType.CV_32FC1);
			try
			{
				float num = 0f;
				for (int j = 0; j < heatmapHeight; j++)
				{
					for (int k = 0; k < heatmapWidth; k++)
					{
						float num2 = values[i * heatmapWidth * heatmapHeight + j * heatmapWidth + k];
						if (!float.IsFinite(num2) || num2 < 0f || num2 > 1f)
						{
							return new DecodedHeatmaps(Array.Empty<Point2f>(), array);
						}
						val.Set<float>(j, k, num2);
						num = Math.Max(num, num2);
					}
				}
				array[i] = num;
				Mat val2 = new Mat();
				try
				{
					Mat val3 = new Mat(originalSize, MatType.CV_8UC1);
					try
					{
						Mat val4 = new Mat();
						try
						{
							Cv2.Resize(val, val2, originalSize, 0.0, 0.0, (InterpolationFlags)1);
							int width = originalSize.Width;
							int height = originalSize.Height;
							float[] array2 = new float[width];
							byte[] array3 = new byte[width];
							for (int l = 0; l < height; l++)
							{
								Marshal.Copy(val2.Ptr(l), array2, 0, width);
								for (int m = 0; m < width; m++)
								{
									array3[m] = (byte)((!(array2[m] < 0.3f)) ? ((byte)(array2[m] * 255f)) : 0);
								}
								Marshal.Copy(array3, 0, val3.Ptr(l), width);
							}
							Cv2.Threshold(val3, val4, 0.0, 255.0, (ThresholdTypes)8);
							Cv2.FindContours(val4, out source, out array4, (RetrievalModes)0, (ContourApproximationModes)2, null);
							Point[][] array5 = source.Where((Point[] c) => c.Length >= 3 && Math.Abs(Cv2.ContourArea((IEnumerable<Point>)c, false)) > 0.0).ToArray();
							if (array5.Length != 0)
							{
								double max = array5.Max((Point[] c) => Math.Abs(Cv2.ContourArea((IEnumerable<Point>)c, false)));
								Point[][] array6 = array5.Where((Point[] c) => Math.Abs(Cv2.ContourArea((IEnumerable<Point>)c, false)) == max).ToArray();
								if (array6.Length == 1)
								{
									Moments val5 = Cv2.Moments((IEnumerable<Point>)array6[0], false);
									list.Add(new Point2f((float)(val5.M10 / (val5.M00 + 1E-05)), (float)(val5.M01 / (val5.M00 + 1E-05))));
								}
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
		return new DecodedHeatmaps((list.Count == 4) ? list.ToArray() : Array.Empty<Point2f>(), array);
	}
}
