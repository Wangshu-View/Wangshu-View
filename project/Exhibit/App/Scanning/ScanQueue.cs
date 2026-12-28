using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Exhibit.Scanning.Experimental;

namespace Exhibit.App.Scanning;

public sealed class ScanQueue : IAsyncDisposable
{
	private readonly Channel<ScanJob> _queue = Channel.CreateBounded<ScanJob>(new BoundedChannelOptions(16)
	{
		SingleReader = true,
		FullMode = BoundedChannelFullMode.Wait
	});

	private readonly CancellationTokenSource _shutdown = new CancellationTokenSource();

	private readonly Task _worker;

	private readonly DocResPaperLight? _paperLight;

	private readonly ScanProcessHost _host;

	public event Action<ScanJob>? Changed;

	public ScanQueue(DocResPaperLight? paperLight = null)
		: this(new ScanProcessHost(), paperLight)
	{
	}

	internal ScanQueue(ScanProcessHost host, DocResPaperLight? paperLight = null)
	{
		_host = host;
		_paperLight = paperLight;
		_worker = Task.Run((Func<Task?>)RunAsync);
	}

	internal void ObserveWorkerStages(Action<ScanJob>? observer)
	{
		_host.StageObserved = observer;
	}

	public bool TrySubmit(ScanJob job)
	{
		if (!_queue.Writer.TryWrite(job))
		{
			return false;
		}
		Notify(job);
		return true;
	}

	private void Notify(ScanJob job)
	{
		Action<ScanJob> action = Changed;
		if (action == null)
		{
			return;
		}
		Delegate[] invocationList = action.GetInvocationList();
		for (int i = 0; i < invocationList.Length; i++)
		{
			Action<ScanJob> action2 = (Action<ScanJob>)invocationList[i];
			try
			{
				action2(job);
			}
			catch (Exception ex)
			{
				ScanJournal.Event(job, "notification-error", ex.ToString());
			}
		}
	}

	public static string AssetKey(string path)
	{
		return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(path).ToUpperInvariant())));
	}

	public static string Manifest(string root, string source)
	{
		return Path.Combine(root, ".processed", AssetKey(source), "versions.json");
	}

	public static ScanVersion[] Versions(string root, string source)
	{
		try
		{
			return JsonSerializer.Deserialize<ScanVersion[]>(File.ReadAllText(Manifest(root, source))) ?? Array.Empty<ScanVersion>();
		}
		catch (Exception ex) when ((ex is IOException || ex is UnauthorizedAccessException || ex is JsonException) ? true : false)
		{
			return Array.Empty<ScanVersion>();
		}
	}

	private async Task RunAsync()
	{
		await foreach (ScanJob job in _queue.Reader.ReadAllAsync())
		{
			using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token, job.Cancellation.Token);
			Stopwatch watch = Stopwatch.StartNew();
			Dictionary<string, double> stages = new Dictionary<string, double>();
			Process process = Process.GetCurrentProcess();
			try
			{
				TimeSpan cpu = process.TotalProcessorTime;
				long peak = process.PrivateMemorySize64;
				CancellationTokenSource sampleStop = new CancellationTokenSource();
				try
				{
					Task sampler = Task.Run(async () =>
					{
						try
						{
							while (!sampleStop.IsCancellationRequested)
							{
								process.Refresh();
								peak = Math.Max(peak, process.PrivateMemorySize64);
								_host.SampleMemory(job);
								await Task.Delay(100, sampleStop.Token);
							}
						}
						catch (OperationCanceledException)
						{
						}
						catch (Exception ex5)
						{
							ScanJournal.Event(job, "sampler-error", ex5.Message);
						}
					});
					try
					{
						linked.Token.ThrowIfCancellationRequested();
						job.Options.Validate();
						job.State = "处理中";
						ScanJournal.Event(job, "start");
						Notify(job);
						ScanVersion scanVersion = ((_paperLight != null) ? ScanJobProcessor.Process(job, stages, linked.Token, (string stage) =>
						{
							job.LastStage = stage;
							ScanJournal.Event(job, "stage");
						}, bypassModels: false, _paperLight) : (await _host.RunAsync(job, stages, linked.Token)));
						ScanVersion result = scanVersion;
						linked.Token.ThrowIfCancellationRequested();
						job.LastStage = "publish";
						ScanJournal.Event(job, "stage");
						Publish(job, result, linked.Token);
						job.Result = result;
						job.State = "处理完成";
					}
					catch (OperationCanceledException)
					{
						job.State = "已取消，原图保留";
					}
					catch (Exception ex2)
					{
						ScanJob scanJob = job;
						if (scanJob.FailureDetail == null)
						{
							scanJob.FailureDetail = ex2.ToString();
						}
						job.State = "处理失败：" + ex2.Message;
					}
					finally
					{
						sampleStop.Cancel();
						await sampler;
						RemovePending(job);
						job.ProcessingMs = watch.Elapsed.TotalMilliseconds;
						job.PeakProcessMiB = (double)peak / 1048576.0;
						ScanJournal.Event(job, "finished", new { job.State, job.WorkerExitCode, job.RecoveryNote, job.FailureDetail });
						try
						{
							string text = Path.Combine(AppContext.BaseDirectory, "data", "diagnostics");
							Directory.CreateDirectory(text);
							File.AppendAllText(Path.Combine(text, "pipeline.jsonl"), JsonSerializer.Serialize(new
							{
								Utc = DateTimeOffset.UtcNow,
								Id = job.Id,
								State = job.State,
								Options = job.Options,
								QueueWaitMs = (DateTimeOffset.UtcNow - job.Enqueued).TotalMilliseconds - watch.Elapsed.TotalMilliseconds,
								TotalMs = watch.Elapsed.TotalMilliseconds,
								Algorithm = (job.Result?.Algorithm ?? job.DetectionBackend),
								DetectionNote = (job.Result?.DetectionNote ?? job.DetectionNote),
								PaperLight = job.PaperLight,
								Stages = stages,
								ProcessCpuMs = (process.TotalProcessorTime - cpu).TotalMilliseconds,
								SampledProcessPrivatePeakMiB = (double)peak / 1048576.0,
								PeakWorkerMiB = job.PeakWorkerMiB,
								WorkerProcessId = job.WorkerProcessId,
								WorkerExitCode = job.WorkerExitCode,
								LastStage = job.LastStage,
								RecoveryNote = job.RecoveryNote,
								FailureDetail = job.FailureDetail,
								Output = (((object)job.Result == null) ? ((long?)null) : new long?(new FileInfo(job.Result.Output).Length))
							}) + Environment.NewLine);
						}
						catch (Exception ex3) when ((ex3 is IOException || ex3 is UnauthorizedAccessException || ex3 is ArgumentException || ex3 is JsonException) ? true : false)
						{
						}
						Notify(job);
					}
				}
				finally
				{
					if (sampleStop != null)
					{
						((IDisposable)sampleStop).Dispose();
					}
				}
			}
			finally
			{
				if (process != null)
				{
					((IDisposable)process).Dispose();
				}
			}
		}
	}

	internal static string OutputPath(ScanJob job)
	{
		return Path.Combine(Path.GetDirectoryName(Manifest(job.Root, job.Source)), job.Id.ToString() + ".png");
	}

	internal static void RemovePending(ScanJob job)
	{
		try
		{
			File.Delete(OutputPath(job) + ".pending");
		}
		catch (Exception ex) when ((ex is IOException || ex is UnauthorizedAccessException) ? true : false)
		{
			ScanJournal.Event(job, "cleanup-error", ex.Message);
		}
	}

	private static void Publish(ScanJob job, ScanVersion result, CancellationToken ct)
	{
		string text = OutputPath(job);
		if (Path.GetFullPath(result.Output).Equals(text, StringComparison.OrdinalIgnoreCase) && !(result.Options != job.Options))
		{
			double[] sourceToOutput = result.SourceToOutput;
			if (sourceToOutput != null && sourceToOutput.Length == 9)
			{
				sourceToOutput = result.OutputToSource;
				if (sourceToOutput != null && sourceToOutput.Length == 9)
				{
					string text2 = Manifest(job.Root, job.Source);
					string text3 = text2 + "." + job.Id.ToString() + ".tmp";
					try
					{
						ct.ThrowIfCancellationRequested();
						File.Move(text + ".pending", text);
						ScanVersion[] value = Versions(job.Root, job.Source).Append(result).ToArray();
						File.WriteAllText(text3, JsonSerializer.Serialize(value));
						ct.ThrowIfCancellationRequested();
						File.Move(text3, text2, overwrite: true);
						return;
					}
					catch
					{
						File.Delete(text3);
						File.Delete(text);
						throw;
					}
				}
			}
		}
		throw new InvalidDataException("算法返回了无效结果，原图保留");
	}

	public async ValueTask DisposeAsync()
	{
		_queue.Writer.TryComplete();
		_shutdown.Cancel();
		try
		{
			await _worker;
		}
		finally
		{
			await _host.DisposeAsync();
			_shutdown.Dispose();
		}
	}
}
