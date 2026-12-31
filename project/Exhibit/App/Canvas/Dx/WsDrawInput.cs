using System;

namespace Exhibit.App.Canvas.Dx;

/// <summary>原生输入事件类型。</summary>
internal enum WsDrawInputType
{
	Down = 0,
	Move = 1,
	Up = 2,
	Cancel = 3
}

/// <summary>原生输入指针类型。</summary>
internal enum WsDrawPointerKind
{
	Mouse = 0,
	Touch = 1,
	Pen = 2
}

/// <summary>
/// 原生侧采集的一条输入事件（由 wsd_poll_input 取出，每条 12 个 float）。
/// 坐标是 DX 子窗口客户区的物理像素（与渲染 view 同一坐标系）；TimeMs 对指针来自系统 PerformanceCount（真实采样时刻），鼠标为到达时刻。
/// </summary>
internal readonly struct WsDrawInputEvent
{
	public const int FloatsPerEvent = 12;

	public readonly WsDrawInputType Type;

	public readonly WsDrawPointerKind Kind;

	public readonly int PointerId;

	public readonly int Flags;

	public readonly float X;

	public readonly float Y;

	public readonly float Pressure;

	public readonly double TimeMs;

	public readonly bool IsHistory;

	public readonly int FrameId;

	public readonly float ContactW;

	public readonly float ContactH;

	public WsDrawInputEvent(float[] buffer, int index)
	{
		int o = index * FloatsPerEvent;
		Type = (WsDrawInputType)(int)buffer[o];
		Kind = (WsDrawPointerKind)(int)buffer[o + 1];
		PointerId = (int)buffer[o + 2];
		Flags = (int)buffer[o + 3];
		X = buffer[o + 4];
		Y = buffer[o + 5];
		Pressure = buffer[o + 6];
		TimeMs = buffer[o + 7];
		IsHistory = buffer[o + 8] != 0f;
		FrameId = (int)buffer[o + 9];
		ContactW = buffer[o + 10];
		ContactH = buffer[o + 11];
	}

	public bool IsEraser => (Flags & 1) != 0;

	public bool Canceled => (Flags & 2) != 0;

	public bool InContact => (Flags & 4) != 0;

	/// <summary>掌托事件：触摸接触尺寸超过阈值（原生不画墨、不进手势；由托管决定是否执行手掌擦除或忽略）。</summary>
	public bool IsPalm => (Flags & 8) != 0;
}

/// <summary>实时层统计（wsd_live_stats）：当前是否在写、是否已收笔待提交、实例数、版本、提交延迟与帧数。</summary>
internal readonly struct WsDrawLiveStats
{
	public readonly bool Active;

	public readonly bool Finished;

	public readonly int Instances;

	public readonly double Version;

	public readonly double LatLastMs;

	public readonly double LatMaxMs;

	public readonly double Frames;

	public readonly bool StyleSet;

	public readonly double LatArrLastMs;

	public readonly double LatArrMaxMs;

	public WsDrawLiveStats(double[] s)
	{
		Active = s[0] != 0.0;
		Finished = s[1] != 0.0;
		Instances = (int)s[2];
		Version = s[3];
		LatLastMs = s[4];
		LatMaxMs = s[5];
		Frames = s[6];
		StyleSet = s[7] != 0.0;
		LatArrLastMs = s.Length > 9 ? s[8] : 0.0;
		LatArrMaxMs = s.Length > 9 ? s[9] : 0.0;
	}
}

/// <summary>两指手势统计（wsd_gesture_stats）。</summary>
internal readonly struct WsDrawGestureStats
{
	public readonly long Gestures;

	public readonly bool Active;

	public readonly float LastScale;

	public readonly float LastPanX;

	public readonly float LastPanY;

	public readonly ulong ViewVersion;

	public readonly long TouchCancels;

	public readonly int ActiveTouches;

	public WsDrawGestureStats(double[] s)
	{
		Gestures = (long)s[0];
		Active = s[1] != 0.0;
		LastScale = (float)s[2];
		LastPanX = (float)s[3];
		LastPanY = (float)s[4];
		ViewVersion = (ulong)s[5];
		TouchCancels = (long)s[6];
		ActiveTouches = (int)s[7];
	}
}
