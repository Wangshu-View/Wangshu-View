using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Exhibit.App.Scanning;

internal sealed class ScanProcessHost : IAsyncDisposable
{
	private readonly SemaphoreSlim _gate = new SemaphoreSlim(1, 1);

	private readonly Timer _idle;

	private Process? _process;

	private Task<string>? _stderrTask;

	private bool _bypassModels;

	private bool _disposed;

	private int _completed;

	internal int? ProcessId
	{
		get
		{
			Process process = _process;
			if (process == null || process.HasExited)
			{
				return null;
			}
			return _process.Id;
		}
	}

	internal TimeSpan JobTimeout { get; set; } = TimeSpan.FromMinutes(2L);

	internal Action<ScanJob>? StageObserved { get; set; }

	public ScanProcessHost()
	{
		_idle = new Timer((object? _) =>
		{
			EvictIdle();
		}, null, -1, -1);
	}

	private void EvictIdle()
	{
		if (!_gate.Wait(0))
		{
			return;
		}
		try
		{
			if (!_disposed)
			{
				Stop();
			}
		}
		finally
		{
			_gate.Release();
		}
	}

	private void Start()
	{
		Process process = _process;
		if (process == null || process.HasExited)
		{
			Stop();
			string location = typeof(ScanQueue).Assembly.Location;
			string text = Environment.ProcessPath ?? throw new IOException("Cannot locate process host");
			ProcessStartInfo processStartInfo = new ProcessStartInfo
			{
				UseShellExecute = false,
				CreateNoWindow = true,
				RedirectStandardInput = true,
				RedirectStandardOutput = true,
				RedirectStandardError = true,
				WorkingDirectory = AppContext.BaseDirectory
			};
			if (Path.GetFileNameWithoutExtension(text).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
			{
				processStartInfo.FileName = text;
				processStartInfo.ArgumentList.Add(location);
			}
			else
			{
				processStartInfo.FileName = Path.ChangeExtension(location, ".exe");
			}
			processStartInfo.ArgumentList.Add("--scan-worker");
			processStartInfo.ArgumentList.Add(Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
			_completed = 0;
			_process = Process.Start(processStartInfo) ?? throw new IOException("无法启动算法进程");
			_process.StandardInput.AutoFlush = true;
			_stderrTask = DrainStderrAsync(_process.StandardError);
		}
	}

	private static async Task<string> DrainStderrAsync(StreamReader reader)
	{
		char[] buffer = new char[1024];
		string tail = "";
		try
		{
			int length;
			while ((length = await reader.ReadAsync(buffer)) > 0)
			{
				string text = tail + new string(buffer, 0, length);
				string text2;
				if (text.Length <= 8192)
				{
					text2 = text;
				}
				else
				{
					text2 = text.Substring(text.Length - 8192);
				}
				tail = text2;
			}
		}
		catch (Exception ex) when ((ex is IOException || ex is ObjectDisposedException) ? true : false)
		{
		}
		return tail;
	}

	public async Task<ScanVersion> RunAsync(ScanJob job, Dictionary<string, double> stages, CancellationToken ct)
	{
		await _gate.WaitAsync(ct);
		try
		{
			ObjectDisposedException.ThrowIf(_disposed, this);
			_idle.Change(-1, -1);
			for (int attempt = 0; attempt < 2; attempt++)
			{
				try
				{
					ScanVersion result = await ExchangeAsync(job, stages, ct);
					if (++_completed >= 16 || job.PeakWorkerMiB > 850.0)
					{
						Stop();
					}
					return result;
				}
				catch (ScanWorkerExitedException ex) when (attempt == 0 && !_bypassModels && (ex.Stage.StartsWith("detect", StringComparison.Ordinal) || ex.Stage == "enhance-docres"))
				{
					ct.ThrowIfCancellationRequested();
					_bypassModels = true;
					job.RecoveryNote = "模型进程异常，本次启动已改用传统检测";
					ScanJournal.Event(job, "retry-without-models", new
					{
						ExitCode = ex.Code,
						Stage = ex.Stage
					});
					ScanQueue.RemovePending(job);
					Stop();
				}
			}
			throw new IOException("算法进程恢复失败，原图保留");
		}
		finally
		{
			if (!_disposed)
			{
				_idle.Change(TimeSpan.FromSeconds(20L), Timeout.InfiniteTimeSpan);
			}
			_gate.Release();
		}
	}

	private async Task<ScanVersion> ExchangeAsync(ScanJob job, Dictionary<string, double> stages, CancellationToken ct)
	{
		ct.ThrowIfCancellationRequested();
		Start();
		Process process = _process;
		job.WorkerProcessId = process.Id;
		job.LastStage = "worker-start";
		if (_bypassModels)
		{
			job.RecoveryNote = "模型进程异常，本次启动已改用传统检测";
		}
		ScanJournal.Event(job, "worker-start", new
		{
			BypassModels = _bypassModels
		});
		using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
		timeout.CancelAfter(JobTimeout);
		try
		{
			await process.StandardInput.WriteLineAsync(JsonSerializer.Serialize(new ScanWorkerRequest(job.Id, job.Source, job.Root, job.Options, _bypassModels)).AsMemory(), timeout.Token);
			ScanWorkerMessage scanWorkerMessage;
			while (true)
			{
				string text = await process.StandardOutput.ReadLineAsync(timeout.Token);
				if (text == null)
				{
					throw await ExitedAsync(process, job);
				}
				if (!text.StartsWith("EXHIBIT_SCAN_V1:", StringComparison.Ordinal))
				{
					continue;
				}
				scanWorkerMessage = JsonSerializer.Deserialize<ScanWorkerMessage>(text.Substring("EXHIBIT_SCAN_V1:".Length)) ?? throw new InvalidDataException("Empty worker response");
				if (scanWorkerMessage.Id != job.Id)
				{
					throw new InvalidDataException("Wrong worker response ID");
				}
				job.PeakWorkerMiB = Math.Max(job.PeakWorkerMiB, scanWorkerMessage.PrivateMiB);
				if (scanWorkerMessage.Stages != null)
				{
					foreach (KeyValuePair<string, double> stage in scanWorkerMessage.Stages)
					{
						stages[stage.Key] = stage.Value;
					}
				}
				if (!(scanWorkerMessage.Kind == "stage"))
				{
					break;
				}
				job.LastStage = scanWorkerMessage.Stage ?? "unknown";
				ScanJournal.Event(job, "stage");
				StageObserved?.Invoke(job);
			}
			if (scanWorkerMessage.Kind == "failed")
			{
				job.DetectionBackend = scanWorkerMessage.Backend;
				job.DetectionNote = scanWorkerMessage.DetectionNote;
				job.FailureDetail = scanWorkerMessage.Error;
				string? error = scanWorkerMessage.Error;
				throw new InvalidOperationException(((error != null) ? error.Split('\n')[0] : null) ?? "处理失败，原图保留");
			}
			if (scanWorkerMessage.Kind == "complete")
			{
				ScanVersion version = scanWorkerMessage.Version;
				if ((object)version != null)
				{
					ScanJournal.Event(job, "native-modules", scanWorkerMessage.NativeModules);
					job.DetectionBackend = version.Algorithm;
					job.DetectionNote = version.DetectionNote;
					job.PaperLight = version.PaperLight;
					return version;
				}
			}
			throw new InvalidDataException("Unknown worker response");
		}
		catch (OperationCanceledException)
		{
			Stop();
			ct.ThrowIfCancellationRequested();
			throw new TimeoutException("算法处理超时，原图保留，可重试");
		}
		catch (ScanWorkerExitedException)
		{
			throw;
		}
		catch (IOException) when (process.HasExited)
		{
			throw await ExitedAsync(process, job);
		}
		catch
		{
			Stop();
			throw;
		}
	}

	private async Task<ScanWorkerExitedException> ExitedAsync(Process process, ScanJob job)
	{
		await process.WaitForExitAsync();
		string text = ((_stderrTask != null) ? (await _stderrTask) : "");
		string text2 = text;
		job.WorkerExitCode = process.ExitCode;
		job.FailureDetail = text2;
		ScanJournal.Event(job, "worker-exit", new
		{
			ExitCode = process.ExitCode,
			Hex = $"0x{(uint)process.ExitCode:X8}",
			Stderr = text2
		});
		return new ScanWorkerExitedException(process.ExitCode, job.LastStage, text2);
	}

	internal void SampleMemory(ScanJob job)
	{
		Process process = _process;
		if (process == null)
		{
			return;
		}
		try
		{
			if (process.Id == job.WorkerProcessId && !process.HasExited)
			{
				process.Refresh();
				job.PeakWorkerMiB = Math.Max(job.PeakWorkerMiB, (double)process.PrivateMemorySize64 / 1048576.0);
			}
		}
		catch (Exception ex) when ((ex is InvalidOperationException || ex is Win32Exception) ? true : false)
		{
		}
	}

	private void Stop()
	{
		Process process = _process;
		if (process == null)
		{
			return;
		}
		try
		{
			if (!process.HasExited)
			{
				process.Kill(entireProcessTree: true);
			}
			process.WaitForExit(3000);
		}
		catch (Exception ex) when ((ex is InvalidOperationException || ex is Win32Exception) ? true : false)
		{
		}
		process.Dispose();
		_process = null;
	}

	public async ValueTask DisposeAsync()
	{
		await _gate.WaitAsync();
		try
		{
			_disposed = true;
			_idle.Dispose();
			Stop();
			if (_stderrTask != null)
			{
				await _stderrTask;
			}
		}
		finally
		{
			_gate.Release();
		}
	}
}
