using System;
using System.Runtime.InteropServices;

namespace Exhibit.App.Canvas.Dx;

/// <summary>
/// 合成指针注入（CreateSyntheticPointerDevice + InjectSyntheticPointerInput），仅自检使用。
/// 注入触摸 / 笔输入到系统，由系统按屏幕坐标命中目标子窗口并产生真正的 WM_POINTER 消息。
/// </summary>
internal static class WsDrawSyntheticInput
{
	public const uint PT_TOUCH = 2;
	public const uint PT_PEN = 3;
	public const uint POINTER_FLAG_NEW = 0x00000001;
	public const uint POINTER_FLAG_INRANGE = 0x00000002;
	public const uint POINTER_FLAG_INCONTACT = 0x00000004;
	public const uint POINTER_FLAG_PRIMARY = 0x00002000;
	public const uint POINTER_FLAG_DOWN = 0x00010000;
	public const uint POINTER_FLAG_UPDATE = 0x00020000;
	public const uint POINTER_FLAG_UP = 0x00040000;

	public const uint DownFlags = POINTER_FLAG_DOWN | POINTER_FLAG_INRANGE | POINTER_FLAG_INCONTACT | POINTER_FLAG_PRIMARY | POINTER_FLAG_NEW;
	public const uint MoveFlags = POINTER_FLAG_UPDATE | POINTER_FLAG_INRANGE | POINTER_FLAG_INCONTACT | POINTER_FLAG_PRIMARY;

	// 实测（本机 Win10 22H2）：UP 帧不带 INCONTACT 时系统沿用上一帧坐标，必须带上
	public const uint UpFlags = POINTER_FLAG_UP | POINTER_FLAG_INRANGE | POINTER_FLAG_INCONTACT | POINTER_FLAG_PRIMARY;

	// 多指同时按下时只有第一指带 PRIMARY，其余指用不带 PRIMARY 的版本
	public const uint DownFlagsSecondary = POINTER_FLAG_DOWN | POINTER_FLAG_INRANGE | POINTER_FLAG_INCONTACT | POINTER_FLAG_NEW;
	public const uint MoveFlagsSecondary = POINTER_FLAG_UPDATE | POINTER_FLAG_INRANGE | POINTER_FLAG_INCONTACT;
	public const uint UpFlagsSecondary = POINTER_FLAG_UP | POINTER_FLAG_INRANGE | POINTER_FLAG_INCONTACT;

	/// <summary>一帧里的一个接触点（多指必须在同一帧一起送，缺位的接触会被系统抬掉）。</summary>
	public struct TouchContact
	{
		public uint PointerId;
		public uint Flags;
		public int ScreenX;
		public int ScreenY;
		public uint Pressure;
	}

	[DllImport("user32.dll", EntryPoint = "InjectSyntheticPointerInput", SetLastError = true)]
	private static extern unsafe bool InjectSyntheticPointerInputPtr(IntPtr device, POINTER_TYPE_INFO* pointerInfo, uint count);

	/// <summary>按“帧”注入一组同时存在的触摸接触点。</summary>
	public static unsafe bool InjectTouchFrame(IntPtr device, TouchContact[] contacts)
	{
		if (device == IntPtr.Zero || contacts == null || contacts.Length == 0)
		{
			return false;
		}
		POINTER_TYPE_INFO* arr = stackalloc POINTER_TYPE_INFO[contacts.Length];
		for (int i = 0; i < contacts.Length; i++)
		{
			TouchContact ct = contacts[i];
			arr[i] = default;
			arr[i].type = PT_TOUCH;
			arr[i].touch.pointerInfo.pointerType = PT_TOUCH;
			arr[i].touch.pointerInfo.pointerId = ct.PointerId;
			arr[i].touch.pointerInfo.pointerFlags = ct.Flags;
			arr[i].touch.pointerInfo.pixelX = ct.ScreenX;
			arr[i].touch.pointerInfo.pixelY = ct.ScreenY;
			arr[i].touch.pointerInfo.rawPixelX = ct.ScreenX;
			arr[i].touch.pointerInfo.rawPixelY = ct.ScreenY;
			arr[i].touch.touchFlags = 0;
			arr[i].touch.touchMask = 1 | 2 | 4;
			arr[i].touch.contactLeft = ct.ScreenX - 4;
			arr[i].touch.contactTop = ct.ScreenY - 4;
			arr[i].touch.contactRight = ct.ScreenX + 4;
			arr[i].touch.contactBottom = ct.ScreenY + 4;
			arr[i].touch.rawLeft = arr[i].touch.contactLeft;
			arr[i].touch.rawTop = arr[i].touch.contactTop;
			arr[i].touch.rawRight = arr[i].touch.contactRight;
			arr[i].touch.rawBottom = arr[i].touch.contactBottom;
			arr[i].touch.orientation = 0;
			arr[i].touch.pressure = ct.Pressure;
		}
		return InjectSyntheticPointerInputPtr(device, arr, (uint)contacts.Length);
	}

	[DllImport("user32.dll", SetLastError = true)]
	private static extern IntPtr CreateSyntheticPointerDevice(uint pointerType, uint maxCount, int mode);

	[DllImport("user32.dll", SetLastError = true)]
	private static extern bool InjectSyntheticPointerInput(IntPtr device, ref POINTER_TYPE_INFO pointerInfo, uint count);

	[DllImport("user32.dll")]
	private static extern void DestroySyntheticPointerDevice(IntPtr device);

	[StructLayout(LayoutKind.Sequential)]
	private struct POINTER_INFO
	{
		public uint pointerType;
		public uint pointerId;
		public uint frameId;
		public uint pointerFlags;
		public IntPtr sourceDevice;
		public IntPtr hwndTarget;
		public int pixelX;
		public int pixelY;
		public int himetricX;
		public int himetricY;
		public int rawPixelX;
		public int rawPixelY;
		public int rawHimetricX;
		public int rawHimetricY;
		public uint dwTime;
		public uint historyCount;
		public int inputData;
		public uint dwKeyStates;
		public ulong performanceCount;
		public int buttonChangeType;
	}

	[StructLayout(LayoutKind.Sequential)]
	private struct POINTER_TOUCH_INFO
	{
		public POINTER_INFO pointerInfo;
		public uint touchFlags;
		public uint touchMask;
		public int contactLeft;
		public int contactTop;
		public int contactRight;
		public int contactBottom;
		public int rawLeft;
		public int rawTop;
		public int rawRight;
		public int rawBottom;
		public uint orientation;
		public uint pressure;
	}

	[StructLayout(LayoutKind.Sequential)]
	private struct POINTER_PEN_INFO
	{
		public POINTER_INFO pointerInfo;
		public uint penFlags;
		public uint penMask;
		public uint pressure;
		public uint rotation;
		public int tiltX;
		public int tiltY;
	}

	[StructLayout(LayoutKind.Explicit, Size = 152)]
	private struct POINTER_TYPE_INFO
	{
		[FieldOffset(0)]
		public uint type;

		[FieldOffset(8)]
		public POINTER_TOUCH_INFO touch;

		[FieldOffset(8)]
		public POINTER_PEN_INFO pen;

		[FieldOffset(8)]
		public POINTER_INFO mouse;
	}

	public static IntPtr CreateTouchDevice(uint maxCount = 1)
	{
		return CreateSyntheticPointerDevice(PT_TOUCH, maxCount, 1);
	}

	public static IntPtr CreatePenDevice()
	{
		return CreateSyntheticPointerDevice(PT_PEN, 1, 1);
	}

	public static void Destroy(IntPtr device)
	{
		if (device != IntPtr.Zero)
		{
			DestroySyntheticPointerDevice(device);
		}
	}

	public static bool InjectTouch(IntPtr device, uint pointerId, uint flags, int screenX, int screenY, uint pressure)
	{
		POINTER_TYPE_INFO info = default;
		info.type = PT_TOUCH;
		info.touch.pointerInfo.pointerType = PT_TOUCH;
		info.touch.pointerInfo.pointerId = pointerId;
		info.touch.pointerInfo.pointerFlags = flags;
		info.touch.pointerInfo.pixelX = screenX;
		info.touch.pointerInfo.pixelY = screenY;
		info.touch.pointerInfo.rawPixelX = screenX;
		info.touch.pointerInfo.rawPixelY = screenY;
		info.touch.touchFlags = 0;
		info.touch.touchMask = 1 | 2 | 4; // 接触区 / 朝向 / 压感
		info.touch.contactLeft = screenX - 4;
		info.touch.contactTop = screenY - 4;
		info.touch.contactRight = screenX + 4;
		info.touch.contactBottom = screenY + 4;
		info.touch.rawLeft = info.touch.contactLeft;
		info.touch.rawTop = info.touch.contactTop;
		info.touch.rawRight = info.touch.contactRight;
		info.touch.rawBottom = info.touch.contactBottom;
		info.touch.orientation = 0;
		info.touch.pressure = pressure;
		return InjectSyntheticPointerInput(device, ref info, 1);
	}

	public const uint PEN_FLAG_INVERTED = 0x2;
	public const uint PEN_FLAG_ERASER = 0x4;

	public static bool InjectPen(IntPtr device, uint pointerId, uint flags, int screenX, int screenY, uint pressure, uint penFlags = 0)
	{
		POINTER_TYPE_INFO info = default;
		info.type = PT_PEN;
		info.pen.pointerInfo.pointerType = PT_PEN;
		info.pen.pointerInfo.pointerId = pointerId;
		info.pen.pointerInfo.pointerFlags = flags;
		info.pen.pointerInfo.pixelX = screenX;
		info.pen.pointerInfo.pixelY = screenY;
		info.pen.pointerInfo.rawPixelX = screenX;
		info.pen.pointerInfo.rawPixelY = screenY;
		info.pen.penFlags = penFlags;
		info.pen.penMask = 1 | 2 | 4 | 8; // 压感 / 旋转 / 倾斜
		info.pen.pressure = pressure;
		info.pen.rotation = 0;
		info.pen.tiltX = 0;
		info.pen.tiltY = 0;
		return InjectSyntheticPointerInput(device, ref info, 1);
	}
}
