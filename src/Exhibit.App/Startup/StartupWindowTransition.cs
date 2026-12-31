using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Exhibit.App.Diagnostics;

namespace Exhibit.App.Startup;

internal static class StartupWindowTransition
{
    // DWM can compose the fully initialized window without exposing its
    // intermediate frames on the desktop. The startup card remains separate.
    private const int DwmwaCloak = 13;

    internal static bool TryCloak(Window window)
    {
        try
        {
            var handle = new WindowInteropHelper(window).EnsureHandle();
            var cloak = 1;
            return DwmSetWindowAttribute(handle, DwmwaCloak, ref cloak, sizeof(int)) == 0;
        }
        catch (Exception error)
        {
            CrashJournal.Write("startup-transition", error);
            return false;
        }
    }

    internal static void Reveal(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        var cloak = 0;
        var result = DwmSetWindowAttribute(handle, DwmwaCloak, ref cloak, sizeof(int));
        if (result != 0) Marshal.ThrowExceptionForHR(result);
        window.Activate();
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
}
