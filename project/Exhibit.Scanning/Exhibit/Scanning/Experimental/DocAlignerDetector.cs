using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using Microsoft.ML.OnnxRuntime;
using OpenCvSharp;

namespace Exhibit.Scanning.Experimental;

internal static class DocAlignerDetector
{
	private static readonly object Gate = new object();

	private static InferenceSession? _session;

	private static bool _attempted;

	private static InferenceSession? Session()
	{
		if (_attempted)
		{
			return _session;
		}
		_attempted = true;
		string text = Path.Combine(AppContext.BaseDirectory, "Models", "lcnet100_h_e_bifpn_256_fp32.onnx");
		try
		{
			if (!File.Exists(text))
			{
				return null;
			}
			if (Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(text))) != "F4117B786E3A18470F3865C93F3C2BD69D9B998EDD60F385574A5C665E79594E")
			{
				return null;
			}
			SessionOptions val = new SessionOptions
			{
				IntraOpNumThreads = 1,
				InterOpNumThreads = 1
			};
			try
			{
				_session = new InferenceSession(text, val);
			}
			finally
			{
				((IDisposable)val)?.Dispose();
			}
		}
		catch (Exception ex) when ((ex is IOException || ex is UnauthorizedAccessException || ex is OnnxRuntimeException || ex is DllNotFoundException || ex is TypeInitializationException || ex is BadImageFormatException) ? true : false)
		{
			_session = null;
		}
		return _session;
	}

	internal static Analysis? TryAnalyze(Mat source, CancellationToken ct, Action<string>? progress = null)
	{
		lock (Gate)
		{
			ct.ThrowIfCancellationRequested();
			progress?.Invoke("detect-model-load");
			InferenceSession val = Session();
			if (val == null)
			{
				return null;
			}
			progress?.Invoke("detect-model-preprocess");
			DecodedHeatmaps decodedHeatmaps = Predict(val, DocAlignerDecoder.Preprocess(source), source.Size(), ct, progress);
			Point2f[] array = Quad(decodedHeatmaps.Corners, source);
			bool flag = false;
			if (array == null)
			{
				progress?.Invoke("detect-model-preprocess-inset");
				decodedHeatmaps = Predict(val, DocAlignerDecoder.PreprocessInset(source), source.Size(), ct, progress);
				array = Quad(decodedHeatmaps.Corners.Select((Point2f p) =>
				{
					return DocAlignerDecoder.FromInset(p, source.Size());
				}).ToArray(), source);
				flag = true;
			}
			if (array == null)
			{
				return new Analysis(null, Array.Empty<Candidate>(), "NoReliableModelCorners", "docaligner-lcnet100-v2");
			}
			progress?.Invoke("detect-refine");
			RefinementResult refinementResult = PaperEdgeRefiner.Refine(source, array, ct);
			if (DocumentExtentGuard.Evaluate(source, refinementResult.Corners, ct).ContinuesOutside)
			{
				Candidate candidate = new Candidate(new Point2f[4]
				{
					new Point2f(0f, 0f),
					new Point2f((float)(source.Width - 1), 0f),
					new Point2f((float)(source.Width - 1), (float)(source.Height - 1)),
					new Point2f(0f, (float)(source.Height - 1))
				}, decodedHeatmaps.Peaks.Min());
				return new Analysis(candidate, new Candidate[1] { candidate }, "PossibleDocumentContinuation: full frame retained", "docaligner-lcnet100-uncropped-v2");
			}
			if (flag && !refinementResult.Applied)
			{
				Candidate candidate2 = new Candidate(DocumentExtentGuard.ConservativeBounds(array, source.Size()), decodedHeatmaps.Peaks.Min());
				return new Analysis(candidate2, new Candidate[1] { candidate2 }, "StraightEdgesUncertain: enclosing region retained", "docaligner-lcnet100-inset-bounds-v2");
			}
			Candidate candidate3 = new Candidate(refinementResult.Corners, decodedHeatmaps.Peaks.Min());
			string backend = "docaligner-lcnet100-" + (flag ? "inset-" : "") + (refinementResult.Applied ? "paperedges" : "coarse") + "-v2";
			return new Analysis(candidate3, new Candidate[1] { candidate3 }, refinementResult.Applied ? null : refinementResult.Reason, backend);
		}
	}

	private static Point2f[]? Quad(Point2f[] corners, Mat source)
	{
		if (corners.Length != 4 || corners.Any((Point2f p) =>
		{
			return !float.IsFinite(p.X) || !float.IsFinite(p.Y) || p.X < 0f || p.Y < 0f || p.X > (float)(source.Width - 1) || p.Y > (float)(source.Height - 1);
		}))
		{
			return null;
		}
		Point2f center = new Point2f(corners.Average((Point2f p) =>
		{
			return p.X;
		}), corners.Average((Point2f p) =>
		{
			return p.Y;
		}));
		Point2f[] sorted = corners.OrderBy((Point2f p) =>
		{
			return Math.Atan2(p.Y - center.Y, p.X - center.X);
		}).ToArray();
		int start = Array.FindIndex(sorted, (Point2f p) =>
		{
			return p == sorted.MinBy((Point2f v) =>
			{
				return v.X + v.Y;
			});
		});
		Point2f[] quad = Enumerable.Range(0, 4).Select((int i) =>
		{
			return sorted[(start + i) % 4];
		}).ToArray();
		if (!Cv2.IsContourConvex((IEnumerable<Point2f>)quad) || Math.Abs(Cv2.ContourArea((IEnumerable<Point2f>)quad, false)) < (double)source.Total() * 0.05 || Enumerable.Range(0, 4).Any((int i) =>
		{
			return quad[i].DistanceTo(quad[(i + 1) % 4]) < 8.0;
		}))
		{
			return null;
		}
		return quad;
	}

	private static DecodedHeatmaps Predict(InferenceSession session, float[] tensor, Size size, CancellationToken ct, Action<string>? progress)
	{
		ct.ThrowIfCancellationRequested();
		OrtValue val = OrtValue.CreateTensorValueFromMemory<float>(tensor, new long[4] { 1L, 3L, 256L, 256L });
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
					progress?.Invoke("detect-model-inference");
					IDisposableReadOnlyCollection<OrtValue> val2;
					try
					{
						val2 = session.Run(run, (IReadOnlyCollection<string>)new string[1] { "img" }, (IReadOnlyCollection<OrtValue>)new OrtValue[1] { val }, (IReadOnlyCollection<string>)new string[1] { "heatmap" });
					}
					catch (OnnxRuntimeException) when (ct.IsCancellationRequested)
					{
						throw new OperationCanceledException(ct);
					}
					IDisposableReadOnlyCollection<OrtValue> val3 = val2;
					try
					{
						ct.ThrowIfCancellationRequested();
						OrtTensorTypeAndShapeInfo tensorTypeAndShape = ((IReadOnlyList<OrtValue>)val2)[0].GetTensorTypeAndShape();
						long[] shape = tensorTypeAndShape.Shape;
						if (shape.Length != 4 || shape[1] != 4)
						{
							return new DecodedHeatmaps(Array.Empty<Point2f>(), Array.Empty<float>());
						}
						progress?.Invoke("detect-heatmap");
						return DocAlignerDecoder.Decode(((IReadOnlyList<OrtValue>)val2)[0].GetTensorDataAsSpan<float>().ToArray(), (int)shape[3], (int)shape[2], size);
					}
					finally
					{
						((IDisposable)val3)?.Dispose();
					}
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
			((IDisposable)val)?.Dispose();
		}
	}
}
