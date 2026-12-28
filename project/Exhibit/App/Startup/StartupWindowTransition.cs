using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Exhibit.App.Diagnostics;

namespace Exhibit.App.Startup;

internal static class StartupWindowTransition
{
	private const int DwmwaCloak = 13;

	internal static bool TryCloak(Window window)
	{
		try
		{
			IntPtr window2 = new WindowInteropHelper(window).EnsureHandle();
			int value = 1;
			return DwmSetWindowAttribute(window2, 13, ref value, 4) == 0;
		}
		catch (Exception error)
		{
			CrashJournal.Write("startup-transition", error);
			return false;
		}
	}

	internal static void Reveal(Window window)
	{
		IntPtr handle = new WindowInteropHelper(window).Handle;
		int value = 0;
		int num = DwmSetWindowAttribute(handle, 13, ref value, 4);
		if (num != 0)
		{
			Marshal.ThrowExceptionForHR(num);
		}
		window.Activate();
	}

	[DllImport("dwmapi.dll")]
	private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
}
