using System.Windows;
using System.Windows.Ink;
using System.Windows.Media;
using Exhibit.App.Annotations;

namespace Exhibit.App.Canvas;

/// <summary>
/// 墨迹渲染层抽象（L2 已提交画布）。两种实现：
///   * InkGpuLayer —— 原生 D3D9Ex 渲染器，笔迹几何常驻 GPU 顶点缓冲，D3DImage 直连 WPF（默认，参考 Draw3 的 GPU 分层渲染）；
///   * InkBitmapLayer —— 纯托管位图回退（无 D3D 环境 / 强制 CPU 时使用）。
/// 两者共享同一套语义：新增笔迹增量提交（patch）、擦除/撤销按脏区重烘焙（region）、整层重建（full）。
/// </summary>
internal abstract class InkLayerBase
{
	public abstract DrawingVisual Visual { get; }

	public long PatchBakes { get; private set; }

	public long RegionBakes { get; private set; }

	public long FullBakes { get; private set; }

	public double TotalBakeMs { get; private set; }

	public double LastBakeMs { get; private set; }

	public int RenderedStrokes { get; protected set; }

	public abstract bool IsViewStale { get; }

	public abstract bool HasPendingWork { get; }

	public abstract bool HasStrokesForView { get; }

	public virtual bool IsGpuBacked => false;

	/// <summary>视图变化时是否需要延迟整体重烘焙（CPU 位图层为 true；GPU 层直接按新矩阵重绘，为 false）。</summary>
	public virtual bool RequiresViewBake => true;

	public abstract void Warmup();

	public abstract void Attach(StrokeCollection? strokes, Rect pageClip);

	public abstract void SetPageClip(Rect pageClip);

	public abstract void NotifyAdded(CachedInkStroke stroke);

	public abstract void NotifyDirty(Rect canvasBounds);

	public abstract void NotifyFullDirty();

	public abstract void NotifyView(Matrix view, double width, double height, double dpiX, double dpiY);

	public abstract void Flush();

	protected void NoteBake(int kind, double milliseconds)
	{
		if (kind == 0)
		{
			FullBakes++;
		}
		else if (kind == 1)
		{
			PatchBakes++;
		}
		else if (kind == 2)
		{
			RegionBakes++;
		}
		LastBakeMs = milliseconds;
		TotalBakeMs += milliseconds;
	}
}
