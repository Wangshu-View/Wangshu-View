using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;
using Microsoft.ML.OnnxRuntime;
using OpenCvSharp;

namespace Exhibit.Scanning.Experimental;

public sealed class DocResPaperLight : IDisposable
{
	public const string ModelSha256 = "3550A6CB9AB5ABF1C96A41C245A7D5C64EF3D683934C289EAF054B8114CD1861";

	private const int Side = 128;

	private const int Plane = 16384;

	private readonly string _modelPath;

	private readonly SemaphoreSlim _gate = new SemaphoreSlim(1, 1);

	private readonly Timer _idleTimer;

	private readonly TimeSpan _idleTimeout;

	private InferenceSession? _session;

	private string? _failure;

	private volatile bool _disposed;

	public static DocResPaperLight Shared { get; } = new DocResPaperLight(Path.Combine(AppContext.BaseDirectory, "Models", "docres-128-fp32.onnx"));

	internal bool HasCachedSession => Volatile.Read(ref _session) != null;

	public DocResPaperLight(string modelPath, TimeSpan? idleTimeout = null)
	{
		_modelPath = Path.GetFullPath(modelPath);
		_idleTimeout = idleTimeout ?? TimeSpan.FromSeconds(20L);
		if (_idleTimeout <= TimeSpan.Zero)
		{
			throw new ArgumentOutOfRangeException("idleTimeout");
		}
		_idleTimer = new Timer((object? _) =>
		{
			EvictIdle();
		}, null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
	}

	private void ArmIdle()
	{
		try
		{
			if (!_disposed)
			{
				_idleTimer.Change(_idleTimeout, Timeout.InfiniteTimeSpan);
			}
		}
		catch (ObjectDisposedException)
		{
		}
	}

	private void EvictIdle()
	{
		if (_disposed)
		{
			return;
		}
		if (!_gate.Wait(0))
		{
			ArmIdle();
			return;
		}
		try
		{
			InferenceSession? session = _session;
			if (session != null)
			{
				session.Dispose();
			}
			_session = null;
		}
		finally
		{
			_gate.Release();
		}
	}

	private InferenceSession? Session(CancellationToken ct)
	{
		if (_session != null || _failure != null)
		{
			return _session;
		}
		ct.ThrowIfCancellationRequested();
		if (!File.Exists(_modelPath))
		{
			_failure = "model-missing";
			return null;
		}
		using (FileStream source = File.OpenRead(_modelPath))
		{
			if (Convert.ToHexString(SHA256.HashData(source)) != "3550A6CB9AB5ABF1C96A41C245A7D5C64EF3D683934C289EAF054B8114CD1861")
			{
				_failure = "model-hash-mismatch";
				return null;
			}
		}
		ct.ThrowIfCancellationRequested();
		SessionOptions val = new SessionOptions
		{
			IntraOpNumThreads = 4,
			InterOpNumThreads = 1,
			ExecutionMode = (ExecutionMode)0,
			GraphOptimizationLevel = (GraphOptimizationLevel)99,
			EnableCpuMemArena = false,
			EnableMemoryPattern = false
		};
		try
		{
			val.AddSessionConfigEntry("session.intra_op.allow_spinning", "0");
			val.AddSessionConfigEntry("session.inter_op.allow_spinning", "0");
			_session = new InferenceSession(_modelPath, val);
			if (!_session.InputMetadata.TryGetValue("image_and_prompt", out var value) || !MemoryExtensions.SequenceEqual<int>(value.Dimensions, new int[4] { 1, 6, 128, 128 }) || !_session.OutputMetadata.TryGetValue("restored", out var value2) || !MemoryExtensions.SequenceEqual<int>(value2.Dimensions, new int[4] { 1, 3, 128, 128 }))
			{
				_session.Dispose();
				_session = null;
				_failure = "model-shape-mismatch";
			}
			return _session;
		}
		finally
		{
			((IDisposable)val)?.Dispose();
		}
	}

	public PaperLightReport TryApply(Mat image, CancellationToken ct = default(CancellationToken))
	{
		if (image.Empty() || image.Type() != MatType.CV_8UC3)
		{
			throw new ArgumentException("Oriented BGR8 image required.", "image");
		}
		Stopwatch total = Stopwatch.StartNew();
		double prepareMs = 0.0;
		double loadMs = 0.0;
		double inferMs = 0.0;
		double transferMs = 0.0;
		if (Math.Min(image.Width, image.Height) < 32)
		{
			return Report(applied: false, "unreliable", "input-too-small");
		}
		_gate.Wait(ct);
		try
		{
			ObjectDisposedException.ThrowIf(_disposed, this);
			_idleTimer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
			Stopwatch stopwatch = Stopwatch.StartNew();
			InferenceSession val = Session(ct);
			loadMs = stopwatch.Elapsed.TotalMilliseconds;
			if (val == null)
			{
				return Report(applied: false, "fallback", _failure ?? "model-unavailable");
			}
			ct.ThrowIfCancellationRequested();
			stopwatch.Restart();
			(float[] Tensor, byte[] ModelImage) tuple = Prepare(image, ct);
			float[] item = tuple.Tensor;
			byte[] item2 = tuple.ModelImage;
			prepareMs = stopwatch.Elapsed.TotalMilliseconds;
			OrtValue val2 = OrtValue.CreateTensorValueFromMemory<float>(item, new long[4] { 1L, 6L, 128L, 128L });
			try
			{
				RunOptions run = new RunOptions();
				try
				{
					using (ct.Register(() =>
					{
						run.Terminate = true;
					}))
					{
						stopwatch.Restart();
						float[] prediction;
						try
						{
							IDisposableReadOnlyCollection<OrtValue> val3 = val.Run(run, (IReadOnlyCollection<string>)new string[1] { "image_and_prompt" }, (IReadOnlyCollection<OrtValue>)new OrtValue[1] { val2 }, (IReadOnlyCollection<string>)new string[1] { "restored" });
							try
							{
								OrtTensorTypeAndShapeInfo tensorTypeAndShape = ((IReadOnlyList<OrtValue>)val3)[0].GetTensorTypeAndShape();
								if (!MemoryExtensions.SequenceEqual<long>(tensorTypeAndShape.Shape, new long[4] { 1L, 3L, 128L, 128L }))
								{
									return Report(applied: false, "unreliable", "output-shape-mismatch");
								}
								prediction = ((IReadOnlyList<OrtValue>)val3)[0].GetTensorDataAsSpan<float>().ToArray();
							}
							finally
							{
								((IDisposable)val3)?.Dispose();
							}
						}
						catch (OnnxRuntimeException) when (ct.IsCancellationRequested)
						{
							throw new OperationCanceledException(ct);
						}
						inferMs = stopwatch.Elapsed.TotalMilliseconds;
						ct.ThrowIfCancellationRequested();
						if (!ValidPrediction(prediction))
						{
							return Report(applied: false, "unreliable", "invalid-model-output");
						}
						stopwatch.Restart();
						(float[], Size)? tuple2 = BuildGain(image, item2, prediction, ct);
						if (!tuple2.HasValue)
						{
							return Report(applied: false, "unreliable", "invalid-paper-surface");
						}
						ApplyGain(image, tuple2.Value.Item1, tuple2.Value.Item2, ct);
						transferMs = stopwatch.Elapsed.TotalMilliseconds;
						return Report(applied: true, "applied");
					}
				}
				finally
				{
					if (run != null)
					{
						((IDisposable)run).Dispose();
					}
				}
			}
			finally
			{
				((IDisposable)val2)?.Dispose();
			}
		}
		catch (OperationCanceledException)
		{
			throw;
		}
		catch (Exception ex2) when ((ex2 is IOException || ex2 is UnauthorizedAccessException || ex2 is OnnxRuntimeException || ex2 is OpenCVException || ex2 is DllNotFoundException || ex2 is BadImageFormatException || ex2 is TypeInitializationException || ex2 is InvalidDataException) ? true : false)
		{
			InferenceSession? session = _session;
			if (session != null)
			{
				session.Dispose();
			}
			_session = null;
			_failure = "model-unavailable";
			return Report(applied: false, "fallback", ex2.GetType().Name + ": " + ex2.Message);
		}
		finally
		{
			if (_session != null)
			{
				ArmIdle();
			}
			_gate.Release();
		}
		PaperLightReport Report(bool applied, string status, string? reason = null)
		{
			return new PaperLightReport(applied, status, reason, prepareMs, loadMs, inferMs, transferMs, total.Elapsed.TotalMilliseconds);
		}
	}

	internal static (float[] Tensor, byte[] ModelImage) Prepare(Mat image, CancellationToken ct)
	{
		Mat val = new Mat();
		try
		{
			Cv2.Resize(image, val, new Size(1024, 1024), 0.0, 0.0, (InterpolationFlags)1);
			Mat[] array = Cv2.Split(val);
			Mat[] array2 = new Mat[3];
			try
			{
				Mat structuringElement = Cv2.GetStructuringElement((MorphShapes)0, new Size(7, 7));
				try
				{
					for (int i = 0; i < 3; i++)
					{
						ct.ThrowIfCancellationRequested();
						Mat val2 = new Mat();
						try
						{
							Mat val3 = new Mat();
							try
							{
								Mat val4 = new Mat();
								try
								{
									Cv2.Dilate(array[i], val2, structuringElement, null, 1, (BorderTypes)0, null);
									Cv2.MedianBlur(val2, val3, 21);
									Cv2.Absdiff(array[i], val3, val4);
									Cv2.BitwiseNot(val4, val4, default(InputArray));
									array2[i] = new Mat();
									Cv2.Normalize(val4, array2[i], 0.0, 255.0, (NormTypes)32, 0, default(InputArray));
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
					Mat val5 = new Mat();
					try
					{
						Mat val6 = new Mat();
						try
						{
							Mat val7 = new Mat();
							try
							{
								Mat val8 = new Mat();
								try
								{
									Cv2.Merge((ReadOnlySpan<Mat>)array2, val5);
									Cv2.Resize(val5, val6, image.Size(), 0.0, 0.0, (InterpolationFlags)1);
									ct.ThrowIfCancellationRequested();
									Cv2.Resize(val6, val7, new Size(128, 128), 0.0, 0.0, (InterpolationFlags)1);
									Cv2.Resize(image, val8, new Size(128, 128), 0.0, 0.0, (InterpolationFlags)1);
									byte[] array3 = new byte[49152];
									byte[] array4 = new byte[49152];
									Marshal.Copy(val8.Data, array3, 0, array3.Length);
									Marshal.Copy(val7.Data, array4, 0, array4.Length);
									float[] array5 = new float[98304];
									for (int j = 0; j < 16384; j++)
									{
										for (int k = 0; k < 3; k++)
										{
											array5[k * 16384 + j] = (float)(int)array3[j * 3 + k] / 255f;
											array5[(k + 3) * 16384 + j] = (float)(int)array4[j * 3 + k] / 255f;
										}
									}
									return (Tensor: array5, ModelImage: array3);
								}
								finally
								{
									((IDisposable)val8)?.Dispose();
								}
							}
							finally
							{
								((IDisposable)val7)?.Dispose();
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
					((IDisposable)structuringElement)?.Dispose();
				}
			}
			finally
			{
				Mat[] array6 = array;
				for (int l = 0; l < array6.Length; l++)
				{
					((CvObject)array6[l]).Dispose();
				}
				array6 = array2;
				foreach (Mat obj in array6)
				{
					if (obj != null)
					{
						((CvObject)obj).Dispose();
					}
				}
			}
		}
		finally
		{
			((IDisposable)val)?.Dispose();
		}
	}

	internal static bool ValidPrediction(float[] prediction)
	{
		if (prediction.Length != 49152)
		{
			return false;
		}
		int num = 0;
		foreach (float num2 in prediction)
		{
			if (!float.IsFinite(num2))
			{
				return false;
			}
			if (num2 < -0.25f || num2 > 1.25f)
			{
				num++;
			}
		}
		return num <= prediction.Length / 100;
	}

	internal static (float[] Values, Size Size)? BuildGain(Mat source, byte[] modelImage, float[] prediction, CancellationToken ct)
	{
		float[] array = new float[49152];
		for (int i = 0; i < 16384; i++)
		{
			for (int j = 0; j < 3; j++)
			{
				int val = Math.Clamp((int)(Math.Clamp(prediction[j * 16384 + i], 0f, 1f) * 255f), 0, 255);
				array[i * 3 + j] = (float)(int)modelImage[i * 3 + j] / (float)Math.Max(val, 1);
			}
		}
		Mat val2 = new Mat(source.Size(), MatType.CV_8UC3);
		try
		{
			Reconstruct(source, val2, array, ct);
			double num = Math.Min(1.0, 256.0 / (double)Math.Max(source.Width, source.Height));
			Size val3 = new Size(Math.Max(1, (int)Math.Round((double)source.Width * num)), Math.Max(1, (int)Math.Round((double)source.Height * num)));
			Mat val4 = PaperLevel(source, val3);
			try
			{
				Mat val5 = PaperLevel(val2, val3);
				try
				{
					((CvObject)val2).Dispose();
					float[] array2 = new float[val3.Width * val3.Height];
					float[] array3 = new float[array2.Length];
					Marshal.Copy(val4.Data, array2, 0, array2.Length);
					Marshal.Copy(val5.Data, array3, 0, array3.Length);
					if (array2.Average() < 40f || array3.Average() < 80f)
					{
						return null;
					}
					for (int k = 0; k < array2.Length; k++)
					{
						array3[k] = (float)Math.Clamp(Math.Min(array3[k], 244f) / Math.Max(array2[k], 80f), 0.9, 1.6);
					}
					return (array3, val3);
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
			((IDisposable)val2)?.Dispose();
		}
	}

	private static Mat PaperLevel(Mat image, Size size)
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
					Mat structuringElement = Cv2.GetStructuringElement((MorphShapes)2, new Size(9, 9));
					try
					{
						Mat val4 = new Mat();
						try
						{
							Cv2.Resize(image, val, size, 0.0, 0.0, (InterpolationFlags)3);
							Cv2.CvtColor(val, val2, (ColorConversionCodes)6, 0, (AlgorithmHint)0);
							Cv2.MorphologyEx(val2, val3, (MorphTypes)3, structuringElement, null, 1, (BorderTypes)0, null);
							val3.ConvertTo(val4, MatType.CV_32FC1, 1.0, 0.0);
							Cv2.GaussianBlur(val4, val4, new Size(0, 0), 2.5, 0.0, (BorderTypes)4, (AlgorithmHint)0);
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
						((IDisposable)structuringElement)?.Dispose();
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

	private static (int[] Low, int[] High, float[] Weight) Axis(int destination, int source)
	{
		int[] array = new int[destination];
		int[] array2 = new int[destination];
		float[] array3 = new float[destination];
		for (int i = 0; i < destination; i++)
		{
			double num = Math.Clamp(((double)i + 0.5) * (double)source / (double)destination - 0.5, 0.0, source - 1);
			array[i] = (int)num;
			array2[i] = Math.Min(source - 1, array[i] + 1);
			array3[i] = (float)(num - (double)array[i]);
		}
		return (Low: array, High: array2, Weight: array3);
	}

	private static float Sample(float[] data, int width, int channels, int channel, int x0, int x1, float wx, int y0, int y1, float wy)
	{
		float num = data[(y0 * width + x0) * channels + channel];
		float num2 = data[(y0 * width + x1) * channels + channel];
		float num3 = data[(y1 * width + x0) * channels + channel];
		float num4 = data[(y1 * width + x1) * channels + channel];
		return (num + (num2 - num) * wx) * (1f - wy) + (num3 + (num4 - num3) * wx) * wy;
	}

	private static void Reconstruct(Mat source, Mat appearance, float[] ratio, CancellationToken ct)
	{
		int width = source.Width;
		int height = source.Height;
		(int[], int[], float[]) tuple = Axis(width, 128);
		(int[], int[], float[]) tuple2 = Axis(height, 128);
		byte[] array = new byte[width * 3];
		for (int i = 0; i < height; i++)
		{
			if (i % 32 == 0)
			{
				ct.ThrowIfCancellationRequested();
			}
			Marshal.Copy(source.Ptr(i), array, 0, array.Length);
			for (int j = 0; j < width; j++)
			{
				for (int k = 0; k < 3; k++)
				{
					float val = Sample(ratio, 128, 3, k, tuple.Item1[j], tuple.Item2[j], tuple.Item3[j], tuple2.Item1[i], tuple2.Item2[i], tuple2.Item3[i]);
					array[j * 3 + k] = (byte)Math.Clamp((int)((float)(int)array[j * 3 + k] / Math.Max(val, 1E-05f)), 0, 255);
				}
			}
			Marshal.Copy(array, 0, appearance.Ptr(i), array.Length);
		}
	}

	private static void ApplyGain(Mat source, float[] gain, Size size, CancellationToken ct)
	{
		int width = source.Width;
		int height = source.Height;
		(int[], int[], float[]) tuple = Axis(width, size.Width);
		(int[], int[], float[]) tuple2 = Axis(height, size.Height);
		byte[] array = new byte[width * 3];
		for (int i = 0; i < height; i++)
		{
			if (i % 32 == 0)
			{
				ct.ThrowIfCancellationRequested();
			}
			Marshal.Copy(source.Ptr(i), array, 0, array.Length);
			for (int j = 0; j < width; j++)
			{
				float val = Sample(gain, size.Width, 1, 0, tuple.Item1[j], tuple.Item2[j], tuple.Item3[j], tuple2.Item1[i], tuple2.Item2[i], tuple2.Item3[i]);
				int num = j * 3;
				byte val2 = Math.Max(array[num], Math.Max(array[num + 1], array[num + 2]));
				val = Math.Min(val, 250f / (float)Math.Max((int)val2, 1));
				for (int k = 0; k < 3; k++)
				{
					array[num + k] = (byte)Math.Clamp((int)Math.Round((float)(int)array[num + k] * val), 0, 255);
				}
			}
			Marshal.Copy(array, 0, source.Ptr(i), array.Length);
		}
	}

	public void Dispose()
	{
		_disposed = true;
		_idleTimer.Dispose();
		_gate.Wait();
		try
		{
			InferenceSession? session = _session;
			if (session != null)
			{
				session.Dispose();
			}
			_session = null;
		}
		finally
		{
			_gate.Release();
		}
	}
}
