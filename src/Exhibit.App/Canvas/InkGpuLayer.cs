using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Ink;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Exhibit.App.Annotations;

namespace Exhibit.App.Canvas;

/// <summary>
/// GPU 墨迹层（参考 Inkeys3 Draw3）：原生 D3D9Ex 渲染器 + D3DImage 直连 WPF。
/// 已提交笔迹几何常驻 GPU 动态顶点缓冲（新增增量追加），实时笔迹单独一条缓冲；
/// 每次重绘只有两次 DrawPrimitive（已提交 + 实时），片元用胶囊 SDF 解析抗锯齿。
/// 设备不可用（无 GPU / 远程桌面 / 非 Windows）时由 TryCreate 返回 null，回退 InkBitmapLayer。
/// </summary>
internal sealed class InkGpuLayer : InkLayerBase, IDisposable
{
	private const string Dll = "WangshuInkGpu.dll";

	private static bool _probed;

	private static bool _available;

	[DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
	private static extern int wsg_available();

	[DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
	private static extern IntPtr wsg_last_error();

	[DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
	private static extern IntPtr wsg_target_create(int width, int height);

	[DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
	private static extern void wsg_target_destroy(IntPtr target);

	[DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
	private static extern IntPtr wsg_target_surface(IntPtr target);

	[DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
	private static extern int wsg_target_resize(IntPtr target, int width, int height);

	[DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
	private static extern void wsg_set_view(IntPtr target, float scaleX, float scaleY, float offsetX, float offsetY);

	[DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
	private static extern int wsg_set_committed(IntPtr target, ref float verts, int vertexCount);

	[DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
	private static extern int wsg_append_committed(IntPtr target, ref float verts, int vertexCount);

	[DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
	private static extern int wsg_clear_committed(IntPtr target);

	[DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
	private static extern int wsg_set_live(IntPtr target, ref float verts, int vertexCount);

	[DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
	private static extern int wsg_render(IntPtr target);

	[DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
	private static extern int wsg_build_vertices(float[] nodes, int nodeCount, uint argb, [Out] float[]? outFloats, int outCapacityFloats);

	public static bool IsSupported
	{
		get
		{
			if (_probed)
			{
				return _available;
			}
			_probed = true;
			try
			{
				_available = wsg_available() == 1;
			}
			catch
			{
				_available = false;
			}
			return _available;
		}
	}

	public static string? ProbeError
	{
		get
		{
			try
			{
				IntPtr p = wsg_last_error();
				return (p == IntPtr.Zero) ? null : Marshal.PtrToStringAnsi(p);
			}
			catch
			{
				return null;
			}
		}
	}

	public static InkGpuLayer? TryCreate()
	{
		try
		{
			if (Environment.GetEnvironmentVariable("WS_INK_CPU") == "1")
			{
				return null;
			}
			// GPU 路径目前为实验开关：D3DImage 在多画布（对比模式）与虚拟显示适配器下会与 WPF 渲染线程互等卡死，
			// 默认关闭，始终使用稳定的分层位图层 InkBitmapLayer；只有显式设置 WS_INK_GPU=1 才启用。
			if (Environment.GetEnvironmentVariable("WS_INK_GPU") != "1")
			{
				return null;
			}
			if ((RenderCapability.Tier >> 16) == 0)
			{
				return null;
			}
			if (!IsSupported)
			{
				return null;
			}
			InkGpuLayer layer = new InkGpuLayer();
			if (!layer.Init())
			{
				layer.Dispose();
				return null;
			}
			return layer;
		}
		catch
		{
			return null;
		}
	}

	private readonly D3DImage _image = new D3DImage();

	private readonly List<float> _accum = new List<float>();

	private readonly List<CachedInkStroke> _pendingAdds = new List<CachedInkStroke>();

	private readonly List<InkNode> _liveNodeList = new List<InkNode>(256);

	private float[] _strokeNodes = Array.Empty<float>();

	private float[] _scratchVerts = Array.Empty<float>();

	private IntPtr _target;

	private IntPtr _surface;

	private int _pixelWidth = 1;

	private int _pixelHeight = 1;

	private double _dpiX = 1.0;

	private double _dpiY = 1.0;

	private double _width;

	private double _height;

	private Matrix _view = Matrix.Identity;

	private StrokeCollection? _strokes;

	private bool _fullDirty = true;

	private bool _regionDirty;

	private float _dummy;

	private bool _disposed;

	private bool _hasLive;

	private bool _rebind;

	private bool _renderPosted;

	private bool _renderInProgress;

	public override DrawingVisual Visual { get; } = new DrawingVisual();

	public override bool IsGpuBacked => true;

	public override bool RequiresViewBake => false;

	public override bool HasPendingWork => _fullDirty || _regionDirty || _pendingAdds.Count > 0;

	public override bool HasStrokesForView => _strokes != null && _strokes.Count > 0;

	public override bool IsViewStale => _target == IntPtr.Zero || _pixelWidth != ExpectedWidth() || _pixelHeight != ExpectedHeight();

	public bool HasLive => _hasLive;

	private bool Init()
	{
		_target = wsg_target_create(1, 1);
		if (_target == IntPtr.Zero)
		{
			return false;
		}
		_image.IsFrontBufferAvailableChanged += OnFrontBufferChanged;
		return true;
	}

	private void OnFrontBufferChanged(object? sender, DependencyPropertyChangedEventArgs e)
	{
		if (_disposed)
		{
			return;
		}
		if (_image.IsFrontBufferAvailable)
		{
			_rebind = true;
			RequestRender();
		}
	}

	private int ExpectedWidth()
	{
		return Math.Max(1, (int)Math.Ceiling(_width * _dpiX));
	}

	private int ExpectedHeight()
	{
		return Math.Max(1, (int)Math.Ceiling(_height * _dpiY));
	}

	public override void Warmup()
	{
		// 设备在 Init 时已创建；此处无需预热。
	}

	public override void Attach(StrokeCollection? strokes, Rect pageClip)
	{
		_strokes = strokes;
		_fullDirty = true;
		_regionDirty = false;
		_pendingAdds.Clear();
	}

	public override void SetPageClip(Rect pageClip)
	{
		// GPU 层的笔迹坐标在写入时已被限制在页内，无需额外裁剪。
	}

	public override void NotifyAdded(CachedInkStroke stroke)
	{
		if (_fullDirty)
		{
			return;
		}
		_pendingAdds.Add(stroke);
	}

	public override void NotifyDirty(Rect canvasBounds)
	{
		if (_fullDirty)
		{
			return;
		}
		_regionDirty = true;
	}

	public override void NotifyFullDirty()
	{
		_fullDirty = true;
		_regionDirty = false;
		_pendingAdds.Clear();
	}

	public override void NotifyView(Matrix view, double width, double height, double dpiX, double dpiY)
	{
		_view = view;
		_width = width;
		_height = height;
		_dpiX = dpiX;
		_dpiY = dpiY;
		if (_target != IntPtr.Zero && _pixelWidth == ExpectedWidth() && _pixelHeight == ExpectedHeight())
		{
			ApplyView();
		}
	}

	private void ApplyView()
	{
		if (_target == IntPtr.Zero)
		{
			return;
		}
		wsg_set_view(_target, (float)(_view.M11 * _dpiX), (float)(_view.M22 * _dpiY), (float)(_view.OffsetX * _dpiX), (float)(_view.OffsetY * _dpiY));
	}

	private void EnsureTarget()
	{
		int w = ExpectedWidth();
		int h = ExpectedHeight();
		if (_target == IntPtr.Zero)
		{
			_target = wsg_target_create(w, h);
			if (_target == IntPtr.Zero)
			{
				return;
			}
			_pixelWidth = w;
			_pixelHeight = h;
			_rebind = true;
			return;
		}
		if (w != _pixelWidth || h != _pixelHeight)
		{
			if (wsg_target_resize(_target, w, h) == 1)
			{
				_pixelWidth = w;
				_pixelHeight = h;
				_rebind = true;
			}
		}
	}

	private void BindSurfaceNow()
	{
		if (_disposed || _target == IntPtr.Zero || _renderInProgress)
		{
			return;
		}
		IntPtr surf = wsg_target_surface(_target);
		if (surf == IntPtr.Zero || !_image.IsFrontBufferAvailable)
		{
			return;
		}
		try
		{
			if (_surface != surf || _rebind)
			{
				_rebind = false;
				_image.Lock();
				try
				{
					_image.SetBackBuffer(D3DResourceType.IDirect3DSurface9, surf);
				}
				finally
				{
					_image.Unlock();
				}
				_surface = surf;
			}
			using (DrawingContext dc = Visual.RenderOpen())
			{
				dc.DrawImage(_image, new Rect(0.0, 0.0, _pixelWidth / _dpiX, _pixelHeight / _dpiY));
			}
		}
		catch
		{
		}
	}

	public override void Flush()
	{
		if (_disposed)
		{
			return;
		}
		if (_strokes == null)
		{
			if (_target != IntPtr.Zero)
			{
				wsg_clear_committed(_target);
			}
			_pendingAdds.Clear();
			_fullDirty = false;
			_regionDirty = false;
			RenderedStrokes = 0;
			EnsureTarget();
			ApplyView();
			RequestRender();
			return;
		}
		EnsureTarget();
		if (_target == IntPtr.Zero)
		{
			return;
		}
		ApplyView();
		int kind = -1;
		Stopwatch clock = Stopwatch.StartNew();
		if (_fullDirty)
		{
			RebuildCommitted();
			_fullDirty = false;
			_regionDirty = false;
			_pendingAdds.Clear();
			kind = 0;
		}
		else if (_regionDirty)
		{
			RebuildCommitted();
			_regionDirty = false;
			_pendingAdds.Clear();
			kind = 2;
		}
		else if (_pendingAdds.Count > 0)
		{
			AppendPending();
			_pendingAdds.Clear();
			kind = 1;
		}
		if (kind >= 0)
		{
			RenderedStrokes = _strokes.Count;
			clock.Stop();
			NoteBake(kind, clock.Elapsed.TotalMilliseconds);
		}
		RequestRender();
	}

	/// <summary>把 D3D 重绘排到 WPF 渲染回调之外执行：绝不能在 CompositionTarget.Rendering / 输入事件里同步 Lock，否则会与渲染线程互等导致卡死。</summary>
	private void RequestRender()
	{
		if (_disposed || _target == IntPtr.Zero || _renderPosted)
		{
			return;
		}
		_renderPosted = true;
		try
		{
			Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Render, new Action(RenderNow));
		}
		catch
		{
			_renderPosted = false;
		}
	}

	private void RenderNow()
	{
		_renderPosted = false;
		if (_disposed || _target == IntPtr.Zero || _renderInProgress)
		{
			return;
		}
		BindSurfaceNow();
		if (_surface == IntPtr.Zero || !_image.IsFrontBufferAvailable)
		{
			return;
		}
		try
		{
			_renderInProgress = true;
			_image.Lock();
			try
			{
				if (wsg_render(_target) == 1)
				{
					_image.AddDirtyRect(new Int32Rect(0, 0, _pixelWidth, _pixelHeight));
				}
			}
			finally
			{
				_image.Unlock();
			}
		}
		catch
		{
		}
		finally
		{
			_renderInProgress = false;
		}
	}

	private void RebuildCommitted()
	{
		_accum.Clear();
		if (_strokes != null)
		{
			foreach (Stroke stroke in _strokes)
			{
				if (stroke is CachedInkStroke cached)
				{
					AppendStrokeTo(cached, _accum);
				}
			}
		}
		ref float first = ref ((_accum.Count > 0) ? ref MemoryMarshal.GetReference(CollectionsMarshal.AsSpan(_accum)) : ref _dummy);
		wsg_set_committed(_target, ref first, _accum.Count / 12);
	}

	private void AppendPending()
	{
		_accum.Clear();
		for (int i = 0; i < _pendingAdds.Count; i++)
		{
			AppendStrokeTo(_pendingAdds[i], _accum);
		}
		if (_accum.Count > 0)
		{
			ref float first = ref MemoryMarshal.GetReference(CollectionsMarshal.AsSpan(_accum));
			wsg_append_committed(_target, ref first, _accum.Count / 12);
		}
	}

	private void AppendStrokeTo(CachedInkStroke stroke, List<float> output)
	{
		InkNode[] nodes = stroke.Record.Nodes;
		int count = nodes.Length;
		if (count == 0)
		{
			return;
		}
		if (_strokeNodes.Length < count * 3)
		{
			_strokeNodes = new float[count * 3];
		}
		for (int i = 0; i < count; i++)
		{
			InkNode node = nodes[i];
			_strokeNodes[i * 3] = (float)node.Position.X;
			_strokeNodes[i * 3 + 1] = (float)node.Position.Y;
			_strokeNodes[i * 3 + 2] = (float)node.Radius;
		}
		BuildInto(stroke.Record.Settings.Color, count, output);
	}

	private void BuildInto(Color color, int nodeCount, List<float> output)
	{
		uint argb = (uint)((color.A << 24) | (color.R << 16) | (color.G << 8) | color.B);
		int capacity = nodeCount * 12 * 12 + 64;
		if (_scratchVerts.Length < capacity)
		{
			_scratchVerts = new float[Math.Max(capacity, _scratchVerts.Length * 2)];
		}
		int written = 0;
		try
		{
			written = wsg_build_vertices(_strokeNodes, nodeCount, argb, _scratchVerts, _scratchVerts.Length);
		}
		catch
		{
			written = 0;
		}
		if (written <= 0)
		{
			return;
		}
		int start = output.Count;
		CollectionsMarshal.SetCount(output, start + written);
		_scratchVerts.AsSpan(0, written).CopyTo(CollectionsMarshal.AsSpan(output).Slice(start));
	}

	/// <summary>实时笔迹：由当前 InkBuilder（稳定前缀 + 渲染尾段含预测/笔锋）生成顶点并立即重绘。</summary>
	public void SetLiveFromBuilder(InkBuilder? builder)
	{
		if (_disposed || _target == IntPtr.Zero)
		{
			_hasLive = false;
			return;
		}
		if (builder == null)
		{
			ClearLive();
			return;
		}
		_liveNodeList.Clear();
		builder.CopyRenderedNodes(_liveNodeList);
		int count = _liveNodeList.Count;
		if (count == 0)
		{
			ClearLive();
			return;
		}
		if (_strokeNodes.Length < count * 3)
		{
			_strokeNodes = new float[count * 3];
		}
		for (int i = 0; i < count; i++)
		{
			InkNode node = _liveNodeList[i];
			_strokeNodes[i * 3] = (float)node.Position.X;
			_strokeNodes[i * 3 + 1] = (float)node.Position.Y;
			_strokeNodes[i * 3 + 2] = (float)node.Radius;
		}
		_accum.Clear();
		BuildInto(builder.Settings.Color, count, _accum);
		if (_accum.Count == 0)
		{
			ClearLive();
			return;
		}
		ref float first = ref MemoryMarshal.GetReference(CollectionsMarshal.AsSpan(_accum));
		wsg_set_live(_target, ref first, _accum.Count / 12);
		_hasLive = true;
		EnsureTarget();
		ApplyView();
		RequestRender();
	}

	public void ClearLive()
	{
		_hasLive = false;
		if (_disposed || _target == IntPtr.Zero)
		{
			return;
		}
		wsg_set_live(_target, ref _dummy, 0);
		RequestRender();
	}

	public void Dispose()
	{
		if (_disposed)
		{
			return;
		}
		_disposed = true;
		try
		{
			_image.IsFrontBufferAvailableChanged -= OnFrontBufferChanged;
		}
		catch
		{
		}
		if (_target != IntPtr.Zero)
		{
			wsg_target_destroy(_target);
			_target = IntPtr.Zero;
		}
		_surface = IntPtr.Zero;
	}
}
