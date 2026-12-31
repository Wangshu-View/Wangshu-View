using System.Windows;
using Exhibit.App.Assistant;

namespace Exhibit.App;
public partial class MainWindow
{
    internal void AttachClassroomAssistant()
    {
        var shutdown = new CancellationTokenSource();
        Closed += (_, _) => shutdown.Cancel();
        _ = Task.Run(async () =>
        {
            var server = AssistantConfig.Serve(".main", action =>
            {
                if (!DeckButtons.IsAction(action)) return "ignored";
                if (!Dispatcher.HasShutdownStarted) Dispatcher.BeginInvoke(() => HandleDeckKey(action));
                return "ok";
            }, shutdown.Token);
            try
            {
                await Task.Delay(2200, shutdown.Token);
                var options = AssistantConfig.Load();
                // With login preloading enabled, Windows owns startup. Do not repeatedly
                // launch a second copy when a login prompt is pending or was declined.
                if (!options.Frozen && !options.Preload && options.Listen &&
                    await AssistantConfig.Request(".control", "status", 400) is null && !shutdown.IsCancellationRequested)
                    AssistantConfig.Start();
            }
            catch (OperationCanceledException) { }
            catch (Exception error) { Diagnostics.CrashJournal.Write("assistant-open", error); }
            await server;
        });
    }

    private async void HandleDeckKey(string action)
    {
        if (_closingCamera || !IsVisible || !IsEnabled) return;
        if (action == "打开望舒")
        {
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Maximized;
            Activate();
            return;
        }
        if (!IsActive || WindowState == WindowState.Minimized || Album.IsBusy || Album.IsMulti) return;
        switch (action)
        {
            case "快门" when !_photoMode: await ReleaseShutterAsync(); break;
            case "上一页" when _photoMode: NavigatePage(-1); break;
            case "下一页" when _photoMode: NavigatePage(1); break;
            case "返回实况" when _photoMode: ReturnLive(this, new RoutedEventArgs()); break;
        }
    }
}
