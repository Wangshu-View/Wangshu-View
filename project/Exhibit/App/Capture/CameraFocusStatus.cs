using System;
using Windows.Media.Devices;

namespace Exhibit.App.Capture;

public sealed record CameraFocusStatus(bool Connected, bool ControlSupported, MediaCaptureFocusState? State, bool ChangesSupported = false, bool WaitSupported = false, string? Error = null)
{
	public bool ManualControlSupported { get; set; }

	public bool AutoControlSupported { get; set; }

	public bool? Automatic { get; set; }

	public bool IsFocused
	{
		get
		{
			if (Connected && Error == null)
			{
				return (int)State.GetValueOrDefault() == 3;
			}
			return false;
		}
	}

	public string Label
	{
		get
		{
			if (!Connected)
			{
				return "对焦状态 · 未连接";
			}
			return (Error == null) ? (State switch
			{
				(MediaCaptureFocusState)1L => "对焦状态 · 正在搜索", 
				(MediaCaptureFocusState)2L => "对焦状态 · 设备报告已合焦", 
				(MediaCaptureFocusState)0L => "对焦状态 · 已失焦", 
				(MediaCaptureFocusState)3L => "对焦状态 · 本次对焦失败", 
				_ => ManualControlSupported ? "对焦状态 · 可调焦距，未报告合焦状态" : "对焦状态 · 设备未报告有效状态", 
			}) : "对焦状态 · 读取不可用";
		}
	}
}
