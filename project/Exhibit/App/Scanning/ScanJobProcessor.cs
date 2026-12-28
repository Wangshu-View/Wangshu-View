using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Exhibit.Scanning.Experimental;
using OpenCvSharp;

namespace Exhibit.App.Scanning;

internal static class ScanJobProcessor
{
	public static ScanVersion Process(ScanJob job, Dictionary<string, double> stages, CancellationToken ct, Action<string> progress, bool bypassModels = false, DocResPaperLight? paperLight = null)
	{
		Stopwatch stopwatch = Stopwatch.StartNew();
		job.Options.Validate();
		progress("decode-header");
		if (new FileInfo(job.Source).Length > 128000000)
		{
			throw new NotSupportedException("原图超过128MB预算");
		}
		int num = 1;
		using (FileStream fileStream = File.OpenRead(job.Source))
		{
			BitmapFrame val = BitmapDecoder.Create((Stream)fileStream, (BitmapCreateOptions)2, (BitmapCacheOption)2).Frames[0];
			if ((long)((BitmapSource)val).PixelWidth * (long)((BitmapSource)val).PixelHeight > 40000000)
			{
				throw new NotSupportedException("原图超过4000万像素");
			}
			ImageMetadata metadata = ((ImageSource)val).Metadata;
			BitmapMetadata val2 = (BitmapMetadata)(object)((metadata is BitmapMetadata) ? metadata : null);
			if (val2 != null)
			{
				try
				{
					object query = val2.GetQuery("/app1/ifd/{ushort=274}");
					if (query != null)
					{
						num = Convert.ToInt32(query);
					}
				}
				catch (NotSupportedException)
				{
				}
			}
		}
		if ((num < 1 || num > 8) ? true : false)
		{
			throw new NotSupportedException("方向标记无效");
		}
		byte[] array = File.ReadAllBytes(job.Source);
		string sourceHash = Convert.ToHexString(SHA256.HashData(array));
		ct.ThrowIfCancellationRequested();
		progress("decode-pixels");
		Mat val3 = Cv2.ImDecode(array, (ImreadModes)(-1));
		try
		{
			if (val3.Empty() || val3.Depth() != 0 || (long)val3.Width * (long)val3.Height > 40000000)
			{
				throw new NotSupportedException("只支持8位图像及4000万像素以内输入");
			}
			int width = val3.Width;
			int height = val3.Height;
			Mat val4 = ToBgr(val3);
			try
			{
				Mat val5 = Orient(val4, num);
				try
				{
					((CvObject)val4).Dispose();
					((CvObject)val3).Dispose();
					stages["decodeOrientationMs"] = stopwatch.Elapsed.TotalMilliseconds;
					stopwatch.Restart();
					ct.ThrowIfCancellationRequested();
					progress("detect");
					Analysis analysis = (bypassModels ? ScanExperiment.AnalyzeTraditional(val5, ct) : ScanExperiment.Analyze(val5, ct, progress));
					job.DetectionBackend = analysis.Backend;
					job.DetectionNote = analysis.Reason;
					stages["detectMs"] = stopwatch.Elapsed.TotalMilliseconds;
					stopwatch.Restart();
					if (bypassModels)
					{
						analysis = analysis with
						{
							Backend = analysis.Backend + "-worker-recovery",
							Reason = "Model worker terminated; traditional detection used. " + analysis.Reason
						};
					}
					if ((object)analysis.Recommended == null)
					{
						Point2f[] corners = new Point2f[4]
						{
							new Point2f(0f, 0f),
							new Point2f((float)(val5.Width - 1), 0f),
							new Point2f((float)(val5.Width - 1), (float)(val5.Height - 1)),
							new Point2f(0f, (float)(val5.Height - 1))
						};
						analysis = analysis with
						{
							Recommended = new Candidate(corners, 0.0),
							Backend = analysis.Backend + "-uncropped-no-boundary-v1",
							Reason = "未确定纸面边界，已保留整幅继续处理。" + analysis.Reason
						};
					}
					job.DetectionBackend = analysis.Backend;
					job.DetectionNote = analysis.Reason;
					Point2f[] corners2 = analysis.Recommended.Corners;
					progress("warp");
					Mat val6 = ScanExperiment.Correct(val5, corners2, ScanPreset.OriginalColor, 6000, 24000000L, ct);
					try
					{
						stages["warpMs"] = stopwatch.Elapsed.TotalMilliseconds;
						stopwatch.Restart();
						((CvObject)val5).Dispose();
						progress(job.Options.DocResPaperLight ? "enhance-docres" : "enhance");
						ScanOptions options = (bypassModels ? (job.Options with
						{
							DocResPaperLight = false
						}) : job.Options);
						if (bypassModels && job.Options.DocResPaperLight)
						{
							job.PaperLight = new PaperLightReport(Applied: false, "fallback", "model-worker-terminated");
						}
						ScanExperiment.ApplyPreset(val6, options, ct, (PaperLightReport report) =>
						{
							job.PaperLight = report;
						}, paperLight);
						stages["enhanceMs"] = stopwatch.Elapsed.TotalMilliseconds;
						stopwatch.Restart();
						progress("encode");
						byte[] array2 = default;
						if (!Cv2.ImEncode(".png", val6, out array2, (ImageEncodingParam[])null))
						{
							throw new IOException("编码失败");
						}
						stages["encodeMs"] = stopwatch.Elapsed.TotalMilliseconds;
						stopwatch.Restart();
						ct.ThrowIfCancellationRequested();
						progress("save-pending");
						string path = ScanQueue.Manifest(job.Root, job.Source);
						Directory.CreateDirectory(Path.GetDirectoryName(path));
						string text = Path.Combine(Path.GetDirectoryName(path), job.Id.ToString() + ".png");
						string path2 = text + ".pending";
						try
						{
							using (FileStream fileStream2 = new FileStream(path2, FileMode.CreateNew, FileAccess.Write, FileShare.None))
							{
								fileStream2.Write(array2);
								fileStream2.Flush(flushToDisk: true);
							}
							ct.ThrowIfCancellationRequested();
							Mat warp = Cv2.GetPerspectiveTransform((IEnumerable<Point2f>)corners2, (IEnumerable<Point2f>)new Point2f[4]
							{
								new Point2f(0f, 0f),
								new Point2f((float)(val6.Width - 1), 0f),
								new Point2f((float)(val6.Width - 1), (float)(val6.Height - 1)),
								new Point2f(0f, (float)(val6.Height - 1))
							});
							try
							{
								double[] h = (from i in Enumerable.Range(0, 9)
									select warp.At<double>(i / 3, i % 3)).ToArray();
								double[] o = OrientationMatrix(width, height, num);
								double[] array3 = (from i in Enumerable.Range(0, 9)
									select Enumerable.Range(0, 3).Sum((int k) => h[i / 3 * 3 + k] * o[k * 3 + i % 3])).ToArray();
								Mat val7 = new Mat(3, 3, MatType.CV_64FC1);
								try
								{
									for (int num2 = 0; num2 < 9; num2++)
									{
										val7.Set<double>(num2 / 3, num2 % 3, array3[num2]);
									}
									Mat inverse = val7.Inv((DecompTypes)0).ToMat();
									try
									{
										ScanOptions options2 = job.Options;
										int orientation = num;
										Func<Point2f, double[]> selector = (Point2f p) =>
										{
											return new double[2] { p.X, p.Y };
										};
										ScanVersion result = new ScanVersion(text, sourceHash, options2, orientation, corners2.Select(selector).ToArray(), DateTimeOffset.UtcNow, val6.Width, val6.Height, array3, (from i in Enumerable.Range(0, 9)
											select inverse.At<double>(i / 3, i % 3)).ToArray()) with
										{
											Algorithm = analysis.Backend,
											DetectionNote = analysis.Reason,
											PaperLight = job.PaperLight
										};
										stages["saveMs"] = stopwatch.Elapsed.TotalMilliseconds;
										return result;
									}
									finally
									{
										if (inverse != null)
										{
											((IDisposable)inverse).Dispose();
										}
									}
								}
								finally
								{
									((IDisposable)val7)?.Dispose();
								}
							}
							finally
							{
								if (warp != null)
								{
									((IDisposable)warp).Dispose();
								}
							}
						}
						catch
						{
							if (File.Exists(path2))
							{
								File.Delete(path2);
							}
							throw;
						}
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
		finally
		{
			((IDisposable)val3)?.Dispose();
		}
	}

	private static Mat Orient(Mat source, int o)
	{
		if (o == 1)
		{
			return new Mat(source, new Rect(0, 0, source.Width, source.Height));
		}
		Mat val = new Mat();
		try
		{
			switch (o)
			{
			case 1:
				source.CopyTo(val, default(InputArray));
				break;
			case 2:
				Cv2.Flip(source, val, (FlipMode)1);
				break;
			case 3:
				Cv2.Rotate(source, val, (RotateFlags)1);
				break;
			case 4:
				Cv2.Flip(source, val, (FlipMode)0);
				break;
			case 5:
				Cv2.Transpose(source, val);
				break;
			case 6:
				Cv2.Rotate(source, val, (RotateFlags)0);
				break;
			case 7:
				Cv2.Transpose(source, val);
				Cv2.Flip(val, val, (FlipMode)(-1));
				break;
			case 8:
				Cv2.Rotate(source, val, (RotateFlags)2);
				break;
			}
			return val;
		}
		catch
		{
			((CvObject)val).Dispose();
			throw;
		}
	}

	private static Mat ToBgr(Mat decoded)
	{
		if (decoded.Channels() == 3)
		{
			return new Mat(decoded, new Rect(0, 0, decoded.Width, decoded.Height));
		}
		Mat val = new Mat();
		try
		{
			if (decoded.Channels() == 4)
			{
				Mat val2 = new Mat();
				try
				{
					Cv2.ExtractChannel(decoded, val2, 3);
					double num = default;
					double num2 = default;
					Cv2.MinMaxLoc(val2, out num, out num2);
					if (num < 255.0)
					{
						throw new NotSupportedException("暂不处理透明图像");
					}
					Cv2.CvtColor(decoded, val, (ColorConversionCodes)1, 0, (AlgorithmHint)0);
				}
				finally
				{
					((IDisposable)val2)?.Dispose();
				}
			}
			else
			{
				if (decoded.Channels() != 1)
				{
					throw new NotSupportedException("图像通道不支持");
				}
				Cv2.CvtColor(decoded, val, (ColorConversionCodes)8, 0, (AlgorithmHint)0);
			}
			return val;
		}
		catch
		{
			((CvObject)val).Dispose();
			throw;
		}
	}

	private static double[] OrientationMatrix(int w, int h, int o)
	{
		return o switch
		{
			1 => new double[9] { 1.0, 0.0, 0.0, 0.0, 1.0, 0.0, 0.0, 0.0, 1.0 }, 
			2 => new double[9]
			{
				-1.0,
				0.0,
				w - 1,
				0.0,
				1.0,
				0.0,
				0.0,
				0.0,
				1.0
			}, 
			3 => new double[9]
			{
				-1.0,
				0.0,
				w - 1,
				0.0,
				-1.0,
				h - 1,
				0.0,
				0.0,
				1.0
			}, 
			4 => new double[9]
			{
				1.0,
				0.0,
				0.0,
				0.0,
				-1.0,
				h - 1,
				0.0,
				0.0,
				1.0
			}, 
			5 => new double[9] { 0.0, 1.0, 0.0, 1.0, 0.0, 0.0, 0.0, 0.0, 1.0 }, 
			6 => new double[9]
			{
				0.0,
				-1.0,
				h - 1,
				1.0,
				0.0,
				0.0,
				0.0,
				0.0,
				1.0
			}, 
			7 => new double[9]
			{
				0.0,
				-1.0,
				h - 1,
				-1.0,
				0.0,
				w - 1,
				0.0,
				0.0,
				1.0
			}, 
			8 => new double[9]
			{
				0.0,
				1.0,
				0.0,
				-1.0,
				0.0,
				w - 1,
				0.0,
				0.0,
				1.0
			}, 
			_ => throw new ArgumentOutOfRangeException("o"), 
		};
	}
}
