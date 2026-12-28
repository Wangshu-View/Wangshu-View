using System;
using System.IO;
using System.Threading;
using Exhibit.Scanning.Experimental;

namespace Exhibit.App.Scanning;

public sealed class ScanJob
{
	public Guid Id { get; }

	public string Source { get; }

	public string Root { get; }

	public ScanOptions Options { get; }

	public DateTimeOffset Enqueued { get; }

	public CancellationTokenSource Cancellation { get; }

	public string State { get; internal set; }

	public double ProcessingMs { get; internal set; }

	public double PeakProcessMiB { get; internal set; }

	public ScanVersion? Result { get; internal set; }

	public string? DetectionBackend { get; internal set; }

	public string? DetectionNote { get; internal set; }

	public PaperLightReport? PaperLight { get; internal set; }

	public int? WorkerProcessId { get; internal set; }

	public int? WorkerExitCode { get; internal set; }

	public string LastStage { get; internal set; }

	public string? FailureDetail { get; internal set; }

	public string? RecoveryNote { get; internal set; }

	public double PeakWorkerMiB { get; internal set; }

	public ScanJob(string source, string root, ScanOptions options, Guid? id = null)
	{
		Id = id ?? Guid.NewGuid();
		Source = Path.GetFullPath(source);
		Root = Path.GetFullPath(root);
		Options = options;
		Enqueued = DateTimeOffset.UtcNow;
		Cancellation = new CancellationTokenSource();
		State = "等待处理";
		LastStage = "queued";
	}
}
