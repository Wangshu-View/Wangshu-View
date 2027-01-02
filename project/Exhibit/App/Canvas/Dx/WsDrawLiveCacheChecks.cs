using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using Exhibit.App.Annotations;

namespace Exhibit.App.Canvas.Dx;

/// <summary>
/// 实时层缓存回归自检：--wsdraw-livecache &lt;report.json&gt;。
/// 不依赖指针注入与 DX：直接用 InkBuilder 喂长笔迹样本（多次越过 96 节点的稳定前缀阈值），逐帧校验：
///  1) 段覆盖：实时层实例必须覆盖所有相邻节点段，尤其是稳定前缀与尾段的跨边界段 (stable-1 → stable)。
///     尾段若从 stable 起算，这条段谁都不产出 → 书写中笔迹固定缺一段（断墨），stable 前移后才瞬间接上；
///  2) 增量契约：前 firstChanged 个实例必须与上一帧一致（原生只覆盖尾段，前缀保留）。
/// </summary>
internal static class WsDrawLiveCacheChecks
{
	private const int SampleCount = 260;

	private sealed class CaseResult
	{
		public string Name = "";

		public int Frames;

		public int MaxStable;

		public int MaxInstances;

		public int Missing;

		public string FirstMissing = "";

		public int PrefixMismatch;

		public bool Pass;
	}

	private static bool Near(double a, double b)
	{
		return Math.Abs(a - b) <= 0.001;
	}

	private static bool HasSegment(float[] buf, int instances, InkNode a, InkNode b)
	{
		for (int k = 0; k < instances; k++)
		{
			int o = k * WsDrawInkBridge.FloatsPerInstance;
			if (Near(buf[o], a.Position.X) && Near(buf[o + 1], a.Position.Y) && Near(buf[o + 2], b.Position.X) && Near(buf[o + 3], b.Position.Y))
			{
				return true;
			}
		}
		return false;
	}

	private static CaseResult RunCase(string name, BrushKind kind, PointerSource source, bool pressure)
	{
		CaseResult r = new CaseResult { Name = name };
		Color color = Color.FromRgb(22, 120, 240);
		InkBuilder builder = new InkBuilder(new BrushSettings(kind, color, 6.0), source, 1.0, 1.0);
		WsDrawLiveCache cache = new WsDrawLiveCache();
		List<InkNode> nodes = new List<InkNode>();
		float[] prev = Array.Empty<float>();
		int prevTotal = 0;
		try
		{
			for (int s = 0; s < SampleCount; s++)
			{
				// 快速曲线书写：约 125Hz、每帧 ~14px（节点间距大，跨边界段缺失时肉眼可见）
				double x = 120.0 + s * 14.0 + Math.Sin(s * 0.3) * 40.0;
				double y = 520.0 + Math.Sin(s * 0.15) * 180.0 + Math.Cos(s * 0.37) * 60.0;
				double t = s * 8.0;
				float? p = pressure ? (float?)(0.3 + 0.5 * Math.Abs(Math.Sin(s * 0.21))) : null;
				Point pos = new Point(x, y);
				InkSample one = new InkSample(pos, pos, t, p);
				builder.Append(new InkSample[] { one });
				nodes.Clear();
				builder.CopyRenderedNodes(nodes);
				int stable = builder.RenderedStableCount;
				if (prevTotal > 0)
				{
					prev = new float[prevTotal * WsDrawInkBridge.FloatsPerInstance];
					Array.Copy(cache.Floats, prev, prev.Length);
				}
				int total = cache.Update(nodes, stable, color, out int firstChanged);
				float[] buf = cache.Floats;
				r.Frames++;
				if (stable > r.MaxStable)
				{
					r.MaxStable = stable;
				}
				if (total > r.MaxInstances)
				{
					r.MaxInstances = total;
				}
				for (int i = 0; i + 1 < nodes.Count; i++)
				{
					InkNode a = nodes[i];
					InkNode b = nodes[i + 1];
					if (a.Radius <= 0.01 && b.Radius <= 0.01)
					{
						continue;
					}
					if (!HasSegment(buf, total, a, b))
					{
						r.Missing++;
						if (r.FirstMissing.Length == 0)
						{
							r.FirstMissing = string.Format(CultureInfo.InvariantCulture, "s={0},stable={1},seg={2}->{3}", s, stable, i, i + 1);
						}
					}
				}
				if (prevTotal > 0)
				{
					// 原生只覆盖 [firstChanged, total)，此前的前缀必须原样保留
					int limit = Math.Min(firstChanged, Math.Min(prevTotal, total));
					for (int k = 0; k < limit * WsDrawInkBridge.FloatsPerInstance; k++)
					{
						if (buf[k] != prev[k])
						{
							r.PrefixMismatch++;
							break;
						}
					}
				}
				prevTotal = total;
			}
		}
		finally
		{
			builder.Dispose();
		}
		r.Pass = r.Missing == 0 && r.PrefixMismatch == 0 && r.MaxStable >= 96 && r.MaxInstances > 0;
		return r;
	}

	public static Task<int> RunAsync(string reportPath)
	{
		StringBuilder log = new StringBuilder();
		bool pass = true;
		string error = "";
		try
		{
			CaseResult[] cases = new CaseResult[]
			{
				RunCase("hard-pen", BrushKind.Hard, PointerSource.Pen, true),
				RunCase("hard-touch", BrushKind.Hard, PointerSource.Touch, false),
				RunCase("soft-pen", BrushKind.Soft, PointerSource.Pen, true),
				RunCase("soft-mouse", BrushKind.Soft, PointerSource.Mouse, false)
			};
			foreach (CaseResult c in cases)
			{
				pass = pass && c.Pass;
				log.AppendFormat(CultureInfo.InvariantCulture, "[{0} pass={1} frames={2} maxStable={3} maxInst={4} missing={5} prefixMismatch={6}{7}] ", c.Name, c.Pass, c.Frames, c.MaxStable, c.MaxInstances, c.Missing, c.PrefixMismatch, (c.FirstMissing.Length > 0) ? (" firstMissing=" + c.FirstMissing) : "");
			}
		}
		catch (Exception ex)
		{
			error = ex.ToString();
			pass = false;
		}
		string text = (pass ? "PASS " : "FAIL ") + log + ((error.Length > 0) ? (" ERR " + error) : "");
		File.WriteAllText(reportPath, text, new UTF8Encoding(false));
		return Task.FromResult(pass ? 0 : 1);
	}
}
