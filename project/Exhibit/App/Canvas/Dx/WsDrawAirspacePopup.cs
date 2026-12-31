using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace Exhibit.App.Canvas.Dx;

/// <summary>
/// 阶段② 空气域处理：DX 画布接管期间，把主界面浮层（InterfaceLayer：工具条、状态条、停靠弹层）整体搬到
/// 一个与主窗口工作区同尺寸的透明分层顶层窗口（WS_POPUP + WS_EX_LAYERED + WS_EX_NOACTIVATE，由 HwndSource 直接承载）。
/// 空区域 alpha=0，Windows 分层窗口命中测试把鼠标放行给下面的 DX 原生子窗口（点击穿透）；只有控件像素被拦截。
/// 用 HwndSource 而不是 WPF Popup：实测 Popup 初次布局把子元素约束在本机 1920×810（默认窗口的高 75%），
/// 子元素再高也会被裁成 810；直接用 HwndSource 可任意尺寸并保持 NOACTIVATE（点浮层不会让主窗口失活）。
/// </summary>
internal sealed class WsDrawAirspacePopup : IDisposable
{
	private const int WS_POPUP = unchecked((int)0x80000000);
	private const int WS_EX_TOOLWINDOW = 0x00000080;
	private const int WS_EX_NOACTIVATE = 0x08000000;
	private const int SW_SHOWNOACTIVATE = 4;
	private const int SW_HIDE = 0;
	private const uint SWP_NOZORDER = 0x0004;
	private const uint SWP_NOACTIVATE = 0x0010;

	[DllImport("user32.dll")]
	private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

	[DllImport("user32.dll")]
	private static extern bool ShowWindow(IntPtr hwnd, int cmd);

	private readonly Window _owner;

	private readonly Panel _host;

	private readonly FrameworkElement _layer;

	private HwndSource? _source;

	private Grid? _wrap;

	private Panel? _origParent;

	private int _origIndex;

	private bool _active;

	private bool _ownerHooks;

	private bool _hiddenForMinimize;

	private FrameworkElement? _extra;

	private FrameworkElement? _anchor;

	private Grid? _extraWrap;

	public bool IsActive => _active;

	/// <summary>附加浮层（例如对比模式的窗格隔框/角标/标题条），定位到 anchor 元素矩形；可为 null。</summary>
	public FrameworkElement? ExtraLayer => _extra;

	/// <summary>附加浮层是否需要重新布局（窗口摆放后回调）。</summary>
	public Action? ExtraLayout { get; set; }

	/// <summary>浮层窗口是否已创建并显示。</summary>
	public bool IsLayerOpen => _source != null && _source.RootVisual != null;

	/// <summary>浮层内按键转发给主窗口。</summary>
	public Action<KeyEventArgs>? KeyForwarded { get; set; }

	internal string Diag { get; private set; } = "";

	public WsDrawAirspacePopup(Window owner, Panel host, FrameworkElement layer)
	{
		_owner = owner;
		_host = host;
		_layer = layer;
	}

	/// <summary>设置/清除附加浮层及其锚定元素（界面缩放不影响锚点所在网格坐标系）。</summary>
	public void SetExtra(FrameworkElement? extra, FrameworkElement? anchor)
	{
		if (ReferenceEquals(_extra, extra) && ReferenceEquals(_anchor, anchor))
		{
			return;
		}
		DetachExtra();
		_extra = extra;
		_anchor = anchor;
		if (_active)
		{
			AttachExtra();
			ForcePlace();
		}
	}

	private void AttachExtra()
	{
		if (_wrap == null || _extra == null || _extraWrap != null)
		{
			return;
		}
		Grid host = new Grid
		{
			HorizontalAlignment = HorizontalAlignment.Left,
			VerticalAlignment = VerticalAlignment.Top,
			IsHitTestVisible = true
		};
		host.Children.Add(_extra);
		_wrap.Children.Add(host);
		_extraWrap = host;
	}

	private void DetachExtra()
	{
		if (_extraWrap != null)
		{
			if (_extra != null)
			{
				_extraWrap.Children.Remove(_extra);
			}
			_wrap?.Children.Remove(_extraWrap);
			_extraWrap = null;
		}
	}

	public void SetActive(bool on)
	{
		if (on == _active)
		{
			return;
		}
		if (on)
		{
			Activate();
		}
		else
		{
			Deactivate();
		}
	}

	private void Activate()
	{
		if (_layer.Parent is not Panel parent)
		{
			return;
		}
		_origParent = parent;
		_origIndex = parent.Children.IndexOf(_layer);
		parent.Children.Remove(_layer);
		Grid? wrap = null;
		HwndSource? src = null;
		try
		{
			wrap = new Grid();
			wrap.Children.Add(_layer);
			HwndSourceParameters hp = new HwndSourceParameters("WsDrawAirspaceLayer")
			{
				WindowStyle = WS_POPUP,
				ExtendedWindowStyle = WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE,
				UsesPerPixelOpacity = true,
				PositionX = 0,
				PositionY = 0,
				Width = 1,
				Height = 1
			};
			IntPtr ownerHwnd = new WindowInteropHelper(_owner).Handle;
			if (ownerHwnd != IntPtr.Zero)
			{
				hp.ParentWindow = ownerHwnd;
			}
			src = new HwndSource(hp);
			src.RootVisual = wrap;
			_wrap = wrap;
			_source = src;
			if (!_ownerHooks)
			{
				_ownerHooks = true;
				_owner.SizeChanged += OnOwnerLayout;
				_owner.LocationChanged += OnOwnerLayout;
				_owner.StateChanged += OnOwnerState;
				_layer.PreviewKeyDown += OnLayerKeyDown;
			}
			_active = true;
			AttachExtra();
			ForcePlace();
			ShowWindow(src.Handle, SW_SHOWNOACTIVATE);
			_hiddenForMinimize = false;
			wrap.UpdateLayout();
			ForcePlace();
		}
		catch (Exception)
		{
			_active = false;
			if (_ownerHooks)
			{
				_ownerHooks = false;
				_owner.SizeChanged -= OnOwnerLayout;
				_owner.LocationChanged -= OnOwnerLayout;
				_owner.StateChanged -= OnOwnerState;
				_layer.PreviewKeyDown -= OnLayerKeyDown;
			}
			if (src != null)
			{
				src.RootVisual = null;
				src.Dispose();
			}
			if (wrap != null)
			{
				wrap.Children.Remove(_layer);
			}
			_source = null;
			_wrap = null;
			_origParent.Children.Insert(Math.Min(_origIndex, _origParent.Children.Count), _layer);
			throw;
		}
	}

	private void Deactivate()
	{
		_active = false;
		if (_ownerHooks)
		{
			_ownerHooks = false;
			_owner.SizeChanged -= OnOwnerLayout;
			_owner.LocationChanged -= OnOwnerLayout;
			_owner.StateChanged -= OnOwnerState;
			_layer.PreviewKeyDown -= OnLayerKeyDown;
		}
		HwndSource? src = _source;
		_source = null;
		if (src != null)
		{
			ShowWindow(src.Handle, SW_HIDE);
			src.RootVisual = null;
			src.Dispose();
		}
		DetachExtra();
		if (_wrap != null)
		{
			_wrap.Children.Remove(_layer);
			_wrap = null;
		}
		if (_origParent != null && _layer.Parent == null)
		{
			_origParent.Children.Insert(Math.Min(_origIndex, _origParent.Children.Count), _layer);
		}
		_origParent = null;
		_hiddenForMinimize = false;
	}

	internal void ForcePlaceNow()
	{
		ForcePlace();
	}

	private void OnOwnerLayout(object? sender, EventArgs e)
	{
		if (!_active)
		{
			return;
		}
		ForcePlace();
	}

	private void OnOwnerState(object? sender, EventArgs e)
	{
		HwndSource? src = _source;
		if (!_active || src == null)
		{
			return;
		}
		if (_owner.WindowState == WindowState.Minimized)
		{
			if (!_hiddenForMinimize)
			{
				_hiddenForMinimize = true;
				ShowWindow(src.Handle, SW_HIDE);
			}
			return;
		}
		if (_hiddenForMinimize)
		{
			_hiddenForMinimize = false;
			ForcePlace();
			ShowWindow(src.Handle, SW_SHOWNOACTIVATE);
		}
		ForcePlace();
	}

	/// <summary>把浮层窗口的物理矩形直接对齐到 _host 的屏幕矩形（主窗口移动/缩放/最大化时同步）。</summary>
	private void ForcePlace()
	{
		HwndSource? src = _source;
		if (src == null || src.Handle == IntPtr.Zero || _host.ActualWidth <= 0.0 || _host.ActualHeight <= 0.0)
		{
			return;
		}
		DpiScale dpi = VisualTreeHelper.GetDpi(_host);
		Point origin = _host.PointToScreen(new Point(0.0, 0.0));
		int x = (int)Math.Round(origin.X);
		int y = (int)Math.Round(origin.Y);
		int w = (int)Math.Round(_host.ActualWidth * dpi.DpiScaleX);
		int h = (int)Math.Round(_host.ActualHeight * dpi.DpiScaleY);
		Diag = "target=" + x + "," + y + "," + w + "," + h + " hwnd=" + src.Handle;
		SetWindowPos(src.Handle, IntPtr.Zero, x, y, w, h, SWP_NOZORDER | SWP_NOACTIVATE);
		if (_extraWrap != null && _extra != null && _anchor != null && _host.IsAncestorOf(_anchor))
		{
			Point ap = _anchor.TransformToVisual(_host).Transform(new Point(0.0, 0.0));
			_extraWrap.Margin = new Thickness(Math.Round(ap.X), Math.Round(ap.Y), 0.0, 0.0);
			_extraWrap.Width = Math.Round(_anchor.ActualWidth);
			_extraWrap.Height = Math.Round(_anchor.ActualHeight);
		}
		ExtraLayout?.Invoke();
	}

	private void OnLayerKeyDown(object sender, KeyEventArgs e)
	{
		KeyForwarded?.Invoke(e);
	}

	public void Dispose()
	{
		if (_active)
		{
			Deactivate();
		}
	}
}
