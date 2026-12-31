using System.Runtime.InteropServices;
using Exhibit.App.Diagnostics;
using Exhibit.App.Scanning;

namespace Exhibit.App;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args is ["--assistant"]) return Assistant.ClassroomAssistant.Run();
        if (args.Length == 0) StartupTimingJournal.Begin();
        CrashJournal.Initialize();
        if(args.Length is 1 or 2&&args[0]=="--collect-diagnostics")
        {
            try
            {
                var result=DiagnosticBundle.Create(args.Length==2?args[1]:null);
                if(args.Length==1)System.Windows.MessageBox.Show("诊断包已保存在：\n"+result+"\n\n包含日志、设置和依赖校验，不含照片。","望舒展台");
                return 0;
            }
            catch(Exception error)
            {
                CrashJournal.Write("diagnostic-export",error);
                if(args.Length==1)System.Windows.MessageBox.Show("诊断包未能保存："+error.Message,"望舒展台");
                return 1;
            }
        }
        if(args is ["--scan-worker",var parentId]&&int.TryParse(parentId,out var parent))
        {
            // A failed native dependency must never open a modal WER dialog in class.
            SetErrorMode(0x0001|0x0002|0x8000);
            SetDefaultDllDirectories(0x00001000); // Application, explicitly added folders and System32; excludes arbitrary PATH DLLs.
            return ScanWorkerServer.RunAsync(parent).GetAwaiter().GetResult();
        }
        var app=new App();
        app.DispatcherUnhandledException+=(_,e)=>CrashJournal.Write("dispatcher",e.Exception);
        if (args.Length == 0) app.BeginStartupCard();
        try
        {
            app.InitializeComponent();
            var applicationExit=app.Run();
            return applicationExit==0?Environment.ExitCode:applicationExit;
        }
        finally
        {
            app.EndStartupCard();
            StartupTimingJournal.Flush();
        }
    }
    [DllImport("kernel32.dll")]private static extern uint SetErrorMode(uint mode);
    [DllImport("kernel32.dll",SetLastError=true)][return:MarshalAs(UnmanagedType.Bool)]private static extern bool SetDefaultDllDirectories(uint flags);
}
