using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace Exhibit.App.Canvas.Dx;

/// <summary>
/// 阶段② 空气域自检：--wsdraw-airspace &lt;report.json&gt;。
/// 验证 WsDrawAirspacePopup：浮层搬入透明 Popup 后，空区域点击穿透到 DX 原生子窗口（WindowFromPoint 实测），
/// 可见控件仍接收点击、按键可转发、窗口移动后 Popup 跟随；退出后浮层还原到原层级。
/// </summary>
internal static class WsDrawAirspaceChecks
{
	private const uint WM_MOUSEMOVE = 0x0200;
	private const uint WM_LBUTTONDOWN = 0x0201;
	private const uint WM_LBUTTONUP = 0x0202;
	private const int MK_LBUTTON = 0x0001;

	[StructLayout(LayoutKind.Sequential)]
	private struct POINT
	{
		public int X;
		public int Y;
	}

	[DllImport("user32.dll")]
	private static extern IntPtr WindowFromPoint(POINT pt);

	[DllImport("user32.dll")]
	private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);

	[DllImport("user32.dll", SetLastError = true)]
	private static extern bool PostMessageW(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

	[DllImport("user32.dll")]
	private static extern bool SetCursorPos(int x, int y);

	[DllImport("user32.dll")]
	private static extern bool GetCursorPos(out POINT pt);

	[DllImport("user32.dll")]
	private static extern void mouse_event(uint flags, uint dx, uint dy, uint data, UIntPtr extraInfo);

	private struct RECT
	{
		public int Left;
		public int Top;
		public int Right;
		public int Bottom;
	}

	private static IntPtr MakeLParam(int x, int y)
	{
		return (IntPtr)(((y & 0xFFFF) << 16) | (x & 0xFFFF));
	}

	private static POINT ScreenPoint(Visual v, Point p)
	{
		Point s = v.PointToScreen(p);
		return new POINT { X = (int)Math.Round(s.X), Y = (int)Math.Round(s.Y) };
	}

	public static async Task<int> RunAsync(string reportPath)
	{
		Application? app = Application.Current;
		Window window = new Window
		{
			Width = 900,
			Height = 620,
			Left = 120,
			Top = 120,
			WindowStartupLocation = WindowStartupLocation.Manual,
			Title = "WSDraw 0.2.0-dev 空气域自检",
			Background = Brushes.WhiteSmoke,
			Topmost = true
		};
		Grid root = new Grid();
		root.Name = "Root";
		WsDrawCanvasHost dx = new WsDrawCanvasHost();
		root.Children.Add(dx);

		Grid layer = new Grid();
		layer.Name = "Layer";
		Border status = new Border
		{
			Width = 160,
			Height = 28,
			HorizontalAlignment = HorizontalAlignment.Left,
			VerticalAlignment = VerticalAlignment.Top,
			Margin = new Thickness(12, 12, 0, 0),
			Background = new SolidColorBrush(Color.FromArgb(240, 34, 51, 68)),
			Child = new TextBlock
			{
				Text = "状态文本",
				Foreground = Brushes.White,
				VerticalAlignment = VerticalAlignment.Center,
				HorizontalAlignment = HorizontalAlignment.Center
			}
		};
		layer.Children.Add(status);
		int clicked = 0;
		Button btnTest = new Button
		{
			Content = "测试按钮",
			Width = 120,
			Height = 40,
			Margin = new Thickness(10, 8, 0, 8),
			HorizontalAlignment = HorizontalAlignment.Left,
			Background = new SolidColorBrush(Color.FromRgb(236, 240, 247))
		};
		btnTest.Click += delegate
		{
			clicked++;
		};
		Border bar = new Border
		{
			Height = 56,
			VerticalAlignment = VerticalAlignment.Bottom,
			Background = new SolidColorBrush(Color.FromRgb(42, 53, 80)),
			Child = new StackPanel
			{
				Orientation = Orientation.Horizontal,
				Children = { btnTest }
			}
		};
		layer.Children.Add(bar);
		Border square = new Border
		{
			Width = 80,
			Height = 50,
			HorizontalAlignment = HorizontalAlignment.Left,
			VerticalAlignment = VerticalAlignment.Top,
			Margin = new Thickness(700, 120, 0, 0),
			Background = new SolidColorBrush(Color.FromRgb(136, 68, 34))
		};
		layer.Children.Add(square);
		root.Children.Add(layer);
		window.Content = root;
		window.Show();
		window.Activate();

		WsDrawAirspacePopup popup = new WsDrawAirspacePopup(window, root, layer);
		Key forwardedKey = Key.None;
		popup.KeyForwarded = delegate(KeyEventArgs e)
		{
			forwardedKey = e.Key;
		};
		int layerIndexBefore = root.Children.IndexOf(layer);

		string error = "";
		bool movedIntoPopup = false;
		bool transparentHitsDx = false;
		bool buttonHitsPopup = false;
		IntPtr transparentHit = IntPtr.Zero;
		IntPtr buttonHit = IntPtr.Zero;
		IntPtr popupHwnd = IntPtr.Zero;
		bool clickWorks = false;
		bool keyForwardWorks = false;
		bool dxInputWorks = false;
		bool moveFollowWorks = false;
		double moveDx = -1, moveDy = -1;
		bool transparentHitsDxAfterMove = false;
		bool buttonHitsPopupAfterMove = false;
		bool restored = false;
		bool squareHitsDxAfterRestore = false;
		bool pass = false;
		string pngPath = Path.ChangeExtension(Path.GetFullPath(reportPath), null) + "_airspace.png";

		try
		{
			await app.Dispatcher.InvokeAsync((Action)(() =>
			{
			}), DispatcherPriority.Loaded);
			dx.SetClearColor(0xFF1B2030u);
			if (!dx.Start())
			{
				throw new InvalidOperationException("wsd_start 失败");
			}
			int st = await Task.Run(() => dx.WaitReady(3000));
			if (st != 1)
			{
				throw new InvalidOperationException("渲染线程未就绪：" + st);
			}
			await Task.Delay(200);
			IntPtr mainHwnd = new WindowInteropHelper(window).Handle;
			IntPtr dxHwnd = dx.CanvasHandle;

			popup.SetActive(true);
			await Task.Delay(300);
			root.UpdateLayout();
			movedIntoPopup = popup.IsActive && popup.IsLayerOpen && layer.Parent is Grid && layer.Parent != root;
			popupHwnd = (PresentationSource.FromVisual(layer) as HwndSource)?.Handle ?? IntPtr.Zero;

			// 1) 空区域点击应穿透到 DX 子窗口；按钮像素应命中 Popup 窗口
			transparentHit = WindowFromPoint(ScreenPoint(root, new Point(430.0, 200.0)));
			transparentHitsDx = transparentHit == dxHwnd;
			Point bc = btnTest.TranslatePoint(new Point(btnTest.ActualWidth / 2.0, btnTest.ActualHeight / 2.0), root);
			Point bs = btnTest.TranslatePoint(new Point(btnTest.ActualWidth / 2.0, btnTest.ActualHeight / 2.0), root);
			buttonHit = WindowFromPoint(ScreenPoint(root, bs));
			buttonHitsPopup = popupHwnd != IntPtr.Zero && buttonHit == popupHwnd;

			// 2) 真实鼠标点击 Popup 里的按钮（移动光标到按钮屏幕坐标 → 左键按下/抬起 → 还原光标）
			if (popupHwnd != IntPtr.Zero)
			{
				GetCursorPos(out POINT saved);
				{
					POINT bs3 = ScreenPoint(root, btnTest.TranslatePoint(new Point(btnTest.ActualWidth / 2.0, btnTest.ActualHeight / 2.0), root));
					SetCursorPos(bs3.X, bs3.Y);
					await Task.Delay(90);
					mouse_event(0x0002, 0, 0, 0, UIntPtr.Zero); // LEFTDOWN
					await Task.Delay(45);
					mouse_event(0x0004, 0, 0, 0, UIntPtr.Zero); // LEFTUP
					await Task.Delay(220);
					SetCursorPos(saved.X, saved.Y);
				}
				clickWorks = clicked >= 1;
			}

			// 3) 按键转发：模拟浮层内按键事件
			KeyEventArgs kea = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(layer) ?? PresentationSource.FromVisual(window), 0, Key.Z)
			{
				RoutedEvent = Keyboard.PreviewKeyDownEvent
			};
			btnTest.RaiseEvent(kea);
			keyForwardWorks = forwardedKey == Key.Z;

			// 4) 透明区域仍然能直接向 DX 子窗口投递书写输入
			{
				dx.PollInput(new System.Collections.Generic.List<WsDrawInputEvent>());
				PostMessageW(dxHwnd, WM_LBUTTONDOWN, (IntPtr)MK_LBUTTON, MakeLParam(450, 220));
				await Task.Delay(20);
				PostMessageW(dxHwnd, WM_MOUSEMOVE, (IntPtr)MK_LBUTTON, MakeLParam(480, 240));
				await Task.Delay(20);
				PostMessageW(dxHwnd, WM_MOUSEMOVE, (IntPtr)MK_LBUTTON, MakeLParam(510, 260));
				await Task.Delay(20);
				PostMessageW(dxHwnd, WM_LBUTTONUP, IntPtr.Zero, MakeLParam(540, 280));
				await Task.Delay(180);
				System.Collections.Generic.List<WsDrawInputEvent> evs = new System.Collections.Generic.List<WsDrawInputEvent>();
				dx.PollInput(evs);
				dxInputWorks = evs.Count >= 4;
			}

			// 5) 窗口移动：Popup 应跟随（Popup 窗口矩形跟随主窗口；穿透/命中仍正确）
			window.Left += 60.0;
			window.Top += 30.0;
			await Task.Delay(350);
			root.UpdateLayout();
			if (popupHwnd != IntPtr.Zero && GetWindowRect(popupHwnd, out RECT pr))
			{
				POINT origin = ScreenPoint(root, new Point(0.0, 0.0));
				moveDx = Math.Abs(pr.Left - origin.X);
				moveDy = Math.Abs(pr.Top - origin.Y);
				moveFollowWorks = moveDx <= 3.0 && moveDy <= 3.0;
			}
			transparentHit = WindowFromPoint(ScreenPoint(root, new Point(430.0, 200.0)));
			transparentHitsDxAfterMove = transparentHit == dxHwnd;
			Point bs2 = btnTest.TranslatePoint(new Point(btnTest.ActualWidth / 2.0, btnTest.ActualHeight / 2.0), root);
			buttonHitsPopupAfterMove = WindowFromPoint(ScreenPoint(root, bs2)) == popupHwnd;

			// 6) 退出：浮层还原到 Root 原层级，Popup 关闭，原位置重新被 DX 子窗口占据
			popup.SetActive(false);
			await Task.Delay(200);
			restored = !popup.IsActive && !popup.IsLayerOpen && layer.Parent == root && root.Children.IndexOf(layer) == layerIndexBefore;
			Point sq = new Point(740.0, 145.0);
			squareHitsDxAfterRestore = WindowFromPoint(ScreenPoint(root, sq)) == dxHwnd;

			pass = movedIntoPopup && transparentHitsDx && buttonHitsPopup && clickWorks && keyForwardWorks && dxInputWorks && moveFollowWorks && transparentHitsDxAfterMove && buttonHitsPopupAfterMove && restored && squareHitsDxAfterRestore;
			if (!pass)
			{
				error = "moved=" + movedIntoPopup + " transparentDx=" + transparentHitsDx + "(" + transparentHit + "/" + dxHwnd + ") buttonPopup=" + buttonHitsPopup + "(" + buttonHit + "/" + popupHwnd + ") click=" + clicked + " key=" + keyForwardWorks + " dxInput=" + dxInputWorks + " moveFollow=" + moveFollowWorks + "(" + moveDx.ToString("0.0") + "," + moveDy.ToString("0.0") + ") transAfterMove=" + transparentHitsDxAfterMove + " btnAfterMove=" + buttonHitsPopupAfterMove + " restored=" + restored + " squareDxAfter=" + squareHitsDxAfterRestore;
			}
		}
		catch (Exception ex)
		{
			error = ex.Message;
			pass = false;
		}

		StringBuilder json = new StringBuilder();
		json.Append("{\n");
		json.Append("  \"error\": \"" + error.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\",\n");
		json.Append($"  \"pass\": {(pass ? "true" : "false")},\n");
		json.Append($"  \"movedIntoPopup\": {(movedIntoPopup ? "true" : "false")},\n");
		json.Append($"  \"transparentHitsDx\": {(transparentHitsDx ? "true" : "false")},\n");
		json.Append($"  \"buttonHitsPopup\": {(buttonHitsPopup ? "true" : "false")},\n");
		json.Append($"  \"clickWorks\": {(clickWorks ? "true" : "false")}, \"clicked\": {clicked},\n");
		json.Append($"  \"keyForwardWorks\": {(keyForwardWorks ? "true" : "false")},\n");
		json.Append($"  \"dxInputWorks\": {(dxInputWorks ? "true" : "false")},\n");
		json.Append($"  \"moveFollowWorks\": {(moveFollowWorks ? "true" : "false")}, \"moveDx\": {moveDx:0.0}, \"moveDy\": {moveDy:0.0},\n");
		json.Append($"  \"transparentHitsDxAfterMove\": {(transparentHitsDxAfterMove ? "true" : "false")},\n");
		json.Append($"  \"buttonHitsPopupAfterMove\": {(buttonHitsPopupAfterMove ? "true" : "false")},\n");
		json.Append($"  \"restored\": {(restored ? "true" : "false")},\n");
		json.Append($"  \"squareHitsDxAfterRestore\": {(squareHitsDxAfterRestore ? "true" : "false")}\n");
		json.Append("}\n");
		Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(reportPath)) ?? ".");
		File.WriteAllText(reportPath, json.ToString(), Encoding.UTF8);
		popup.Dispose();
		dx.Stop();
		window.Close();
		return pass ? 0 : 1;
	}
}
