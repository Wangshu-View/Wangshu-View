using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using Exhibit.App.Assistant;
using Exhibit.App.Diagnostics;
using Exhibit.App.Scanning;

namespace Exhibit.App;

internal static class Program
{
	[Serializable]
	[CompilerGenerated]
	private sealed class _003C_003Ec
	{
		public static readonly _003C_003Ec _003C_003E9 = new _003C_003Ec();

		public static DispatcherUnhandledExceptionEventHandler _003C_003E9__0_0;

		internal void _003CMain_003Eb__0_0(object _, DispatcherUnhandledExceptionEventArgs e)
		{
			CrashJournal.Write("dispatcher", e.Exception);
		}
	}

	[STAThread]
	public static int Main(string[] args)
	{
		if (args != null && args.Length == 1 && args[0] == "--assistant")
		{
			return ClassroomAssistant.Run();
		}
		if (args.Length == 0)
		{
			StartupTimingJournal.Begin();
		}
		CrashJournal.Initialize();
		int num = args.Length;
		bool flag = (uint)(num - 1) <= 1u;
		if (flag && args[0] == "--collect-diagnostics")
		{
			try
			{
				string text = DiagnosticBundle.Create((args.Length == 2) ? args[1] : null);
				if (args.Length == 1)
				{
					MessageBox.Show("诊断包已保存在：\n" + text + "\n\n包含日志、设置和依赖校验，不含照片。", "望舒展台");
				}
				num = 0;
			}
			catch (Exception ex)
			{
				CrashJournal.Write("diagnostic-export", ex);
				if (args.Length == 1)
				{
					MessageBox.Show("诊断包未能保存：" + ex.Message, "望舒展台");
				}
				num = 1;
			}
		}
		else
		{
			if (args != null && args.Length == 2 && args[0] == "--scan-worker")
			{
				string s = args[1];
				if (int.TryParse(s, out var result))
				{
					SetErrorMode(32771u);
					SetDefaultDllDirectories(4096u);
					return ScanWorkerServer.RunAsync(result).GetAwaiter().GetResult();
				}
			}
			App app = new App();
			DispatcherUnhandledExceptionEventHandler val = _003C_003Ec._003C_003E9__0_0;
			if (val == null)
			{
				DispatcherUnhandledExceptionEventHandler val2 = (object _, DispatcherUnhandledExceptionEventArgs e) =>
				{
					CrashJournal.Write("dispatcher", e.Exception);
				};
				_003C_003Ec._003C_003E9__0_0 = val2;
				val = val2;
			}
			((Application)app).DispatcherUnhandledException += val;
			try
			{
				// 应用资源（主题、控件样式）先加载完成；启动卡片改在 OnStartup 的主 UI 线程创建，
				// 避免与后台线程并发解析同一 ResourceDictionary。
				app.InitializeComponent();
				int num2 = ((Application)app).Run();
				num = ((num2 == 0) ? Environment.ExitCode : num2);
			}
			finally
			{
				app.EndStartupCard();
				StartupTimingJournal.Flush();
			}
		}
		return num;
	}

	[DllImport("kernel32.dll")]
	private static extern uint SetErrorMode(uint mode);

	[DllImport("kernel32.dll", SetLastError = true)]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static extern bool SetDefaultDllDirectories(uint flags);
}
