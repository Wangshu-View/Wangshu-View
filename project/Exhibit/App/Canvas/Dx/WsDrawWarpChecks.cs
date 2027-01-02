using System;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using Exhibit.App.Annotations;

namespace Exhibit.App.Canvas.Dx;

/// <summary>
/// WARP/无硬件路径自检：--wsdraw-warpcheck &lt;report.json&gt;。
/// 强制 WARP（wsd_force_warp）后：ShouldUseWsd 应判定为回退 Draw3（不接管 WSDraw）、
/// WsDrawZoomHost.ComputeWant 应为 false、无残留 DX 子窗口；解除强制后恢复硬件接管判定。
/// </summary>
internal static class WsDrawWarpChecks
{
	public static async Task<int> RunAsync(string reportPath)
	{
		Application? app = Application.Current;
		StringBuilder log = new StringBuilder();
		bool pass = false;
		bool warpForced = false;
		bool forceOff = false;
		bool fallsBack = false;
		bool hostNotActive = false;
		bool popupNotActive = false;
		bool released = false;
		bool hwBack = false;
		string error = "";
		string selected = "";
		bool hwDefault = false;
		MainWindow? window = null;
		try
		{
			await app!.Dispatcher.InvokeAsync((Action)(() => { }), DispatcherPriority.Loaded);

			// 1) 先确认默认（硬件）路径应接管
			hwDefault = WsDrawCanvasHost.ShouldUseWsd();
			selected = WsDrawCanvasHost.SelectedEngineName;
			log.Append("hwDefault=" + hwDefault + " selected=" + selected + "; ");

			// 2) 强制 WARP：选型应回退 Draw3（不接管）
			WsDrawCanvasHost.ForceWarp(true);
			warpForced = true;
			forceOff = !WsDrawCanvasHost.ShouldUseWsd();
			selected = WsDrawCanvasHost.SelectedEngineName;

			// 3) 真实窗口验证：不接管、无 DX 子窗口、无 Popup
			window = new MainWindow(false);
			window.Topmost = true;
			window.Show();
			window.Activate();
			await window.PrepareAnnotationReviewAsync();
			window.Surface.SelectAnnotationTool(AnnotationTool.Pen, window.Surface.InkSettings with { Kind = BrushKind.Hard });
			await Task.Delay(1500);
			fallsBack = !window.DxOverlayActiveForTest && !window.Surface.DxOverlayActive;
			hostNotActive = window.DxOverlayHost == null || !window.DxOverlayHost.IsActive;
			popupNotActive = !window.DxPopupActiveForTest;

			// 4) 解除强制：恢复硬件接管判定
			WsDrawCanvasHost.ForceWarp(false);
			released = WsDrawCanvasHost.ShouldUseWsd() == hwDefault;
			hwBack = hwDefault;

			log.Append("forceOff=" + forceOff + " fallsBack=" + fallsBack + " hostNotActive=" + hostNotActive
				+ " popupNotActive=" + popupNotActive + " released=" + released + " after=" + WsDrawCanvasHost.SelectedEngineName + "; ");
			pass = hwDefault && warpForced && forceOff && fallsBack && hostNotActive && popupNotActive && released;
			if (!pass)
			{
				error = log.ToString();
			}
		}
		catch (Exception ex)
		{
			error = ex.Message;
			pass = false;
		}
		finally
		{
			WsDrawCanvasHost.ForceWarp(false);
			window?.Close();
		}

		StringBuilder json = new StringBuilder();
		json.Append("{\n");
		json.Append("  \"error\": \"" + (error ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"") + "\",\n");
		json.Append($"  \"pass\": {(pass ? "true" : "false")},\n");
		json.Append($"  \"hwDefault\": {(hwDefault ? "true" : "false")}, \"warpForced\": {(warpForced ? "true" : "false")}, \"forceOff\": {(forceOff ? "true" : "false")},\n");
		json.Append($"  \"fallsBack\": {(fallsBack ? "true" : "false")}, \"hostNotActive\": {(hostNotActive ? "true" : "false")}, \"popupNotActive\": {(popupNotActive ? "true" : "false")},\n");
		json.Append($"  \"released\": {(released ? "true" : "false")}, \"hwBack\": {(hwBack ? "true" : "false")}, \"selected\": \"{((selected ?? "").Replace("\\", "\\\\").Replace("\"", "\\\""))}\"\n");
		json.Append("}\n");
		System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(reportPath)) ?? ".");
		System.IO.File.WriteAllText(reportPath, json.ToString(), Encoding.UTF8);
		return pass ? 0 : 1;
	}
}
