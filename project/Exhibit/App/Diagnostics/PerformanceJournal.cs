using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace Exhibit.App.Diagnostics;

internal sealed class PerformanceJournal : IDisposable
{
	private readonly DispatcherTimer _heartbeat;

	private readonly CancellationTokenSource _stop = new CancellationTokenSource();

	private readonly Func<object> _state;

	private string _snapshot = "{}";

	private long _lastHeartbeat = Stopwatch.GetTimestamp();

	private long _maxHeartbeatTicks;

	public PerformanceJournal(Dispatcher dispatcher, Func<object> state)
	{
		_state = state;
		_heartbeat = new DispatcherTimer((DispatcherPriority)5, dispatcher)
		{
			Interval = TimeSpan.FromMilliseconds(250L)
		};
		_heartbeat.Tick += Beat;
		_heartbeat.Start();
		Task.Run((Func<Task?>)SampleAsync);
	}

	private void Beat(object? sender, EventArgs e)
	{
		long timestamp = Stopwatch.GetTimestamp();
		long num = Interlocked.Exchange(ref _lastHeartbeat, timestamp);
		long num2 = timestamp - num;
		long num3;
		do
		{
			num3 = Interlocked.Read(ref _maxHeartbeatTicks);
		}
		while (num2 > num3 && Interlocked.CompareExchange(ref _maxHeartbeatTicks, num2, num3) != num3);
		Volatile.Write(ref _snapshot, JsonSerializer.Serialize(_state()));
	}

	private async Task SampleAsync()
	{
		using Process process = Process.GetCurrentProcess();
		long last = Stopwatch.GetTimestamp();
		TimeSpan cpu = process.TotalProcessorTime;
		string folder = Path.Combine(AppContext.BaseDirectory, "data", "diagnostics");
		string path = Path.Combine(folder, "performance.jsonl");
		try
		{
			while (true)
			{
				await Task.Delay(5000, _stop.Token);
				process.Refresh();
				long timestamp = Stopwatch.GetTimestamp();
				TimeSpan totalProcessorTime = process.TotalProcessorTime;
				using JsonDocument state = JsonDocument.Parse(Volatile.Read(ref _snapshot));
				string text = JsonSerializer.Serialize(new
				{
					Utc = DateTimeOffset.UtcNow,
					ProcessId = Environment.ProcessId,
					Build = typeof(App).Assembly.GetCustomAttributes(typeof(AssemblyInformationalVersionAttribute), inherit: false).Cast<AssemblyInformationalVersionAttribute>().FirstOrDefault()?.InformationalVersion,
					Runtime = RuntimeInformation.FrameworkDescription,
					CpuPercentAllCores = (totalProcessorTime - cpu).TotalSeconds / Stopwatch.GetElapsedTime(last, timestamp).TotalSeconds / (double)Environment.ProcessorCount * 100.0,
					PrivateMiB = (double)process.PrivateMemorySize64 / 1048576.0,
					WorkingSetMiB = (double)process.WorkingSet64 / 1048576.0,
					ManagedMiB = (double)GC.GetTotalMemory(forceFullCollection: false) / 1048576.0,
					Gen2Collections = GC.CollectionCount(2),
					ThreadPoolThreads = ThreadPool.ThreadCount,
					UiHeartbeatAgeMs = Math.Max(0.0, Stopwatch.GetElapsedTime(Interlocked.Read(ref _lastHeartbeat), timestamp).TotalMilliseconds),
					MaxUiHeartbeatIntervalMs = (double)Interlocked.Exchange(ref _maxHeartbeatTicks, 0L) * 1000.0 / (double)Stopwatch.Frequency,
					State = state.RootElement
				});
				cpu = totalProcessorTime;
				last = timestamp;
				try
				{
					Directory.CreateDirectory(folder);
					if (File.Exists(path) && new FileInfo(path).Length > 2000000)
					{
						File.Move(path, path + ".previous", overwrite: true);
					}
					await File.AppendAllTextAsync(path, text + Environment.NewLine, _stop.Token);
				}
				catch (Exception ex) when ((ex is IOException || ex is UnauthorizedAccessException) ? true : false)
				{
				}
			}
		}
		catch (OperationCanceledException)
		{
		}
	}

	public void Dispose()
	{
		_heartbeat.Stop();
		_heartbeat.Tick -= Beat;
		_stop.Cancel();
	}
}
