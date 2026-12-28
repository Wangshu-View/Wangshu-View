using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using OpenCvSharp;

namespace Exhibit.App.Scanning;

internal static class ScanWorkerServer
{
	internal const string Prefix = "EXHIBIT_SCAN_V1:";

	public static async Task<int> RunAsync(int parentId)
	{
		using CancellationTokenSource lifetime = new CancellationTokenSource();
		using Process parent = Process.GetProcessById(parentId);
		StopWhenParentExitsAsync(parent, lifetime.Token);
		try
		{
			StreamWriter output;
			Process process;
			using (StreamReader input = new StreamReader(Console.OpenStandardInput()))
			{
				output = new StreamWriter(Console.OpenStandardOutput())
				{
					AutoFlush = true
				};
				try
				{
					process = Process.GetCurrentProcess();
					try
					{
						while (true)
						{
							string text = await input.ReadLineAsync();
							if (text == null)
							{
								break;
							}
							ScanWorkerRequest scanWorkerRequest = JsonSerializer.Deserialize<ScanWorkerRequest>(text) ?? throw new InvalidDataException("Empty worker request");
							ScanJob job = new ScanJob(scanWorkerRequest.Source, scanWorkerRequest.Root, scanWorkerRequest.Options, scanWorkerRequest.Id);
							Dictionary<string, double> stages = new Dictionary<string, double>();
							try
							{
								Send(new ScanWorkerMessage("stage", job.Id, "native-init"));
								Cv2.SetNumThreads(1);
								ScanVersion version = ScanJobProcessor.Process(job, stages, default, (string stage) =>
								{
									Send(new ScanWorkerMessage("stage", job.Id, stage));
								}, scanWorkerRequest.BypassModels);
								string[] nativeNames = new string[6] { "OpenCvSharpExtern.dll", "onnxruntime.dll", "vcruntime140.dll", "vcruntime140_1.dll", "msvcp140.dll", "MFPlat.dll" };
								string[] nativeModules = Array.Empty<string>();
								try
								{
									nativeModules = (from ProcessModule m in (IEnumerable)process.Modules
										where MemoryExtensions.Contains<string>((ReadOnlySpan<string>)nativeNames, m.ModuleName, (IEqualityComparer<string>)StringComparer.OrdinalIgnoreCase)
										select m.FileName).ToArray();
								}
								catch (Exception ex) when ((ex is Win32Exception || ex is InvalidOperationException) ? true : false)
								{
								}
								Send(new ScanWorkerMessage("complete", job.Id, null, version, null, stages, 0.0, null, null, nativeModules));
							}
							catch (Exception ex2)
							{
								Send(new ScanWorkerMessage("failed", job.Id, null, null, ex2.ToString(), stages, 0.0, job.DetectionBackend, job.DetectionNote));
							}
						}
						return 0;
					}
					finally
					{
						if (process != null)
						{
							((IDisposable)process).Dispose();
						}
					}
				}
				finally
				{
					if (output != null)
					{
						((IDisposable)output).Dispose();
					}
				}
			}
			void Send(ScanWorkerMessage message)
			{
				process.Refresh();
				output.WriteLine("EXHIBIT_SCAN_V1:" + JsonSerializer.Serialize(message with
				{
					PrivateMiB = (double)process.PrivateMemorySize64 / 1048576.0
				}));
			}
		}
		finally
		{
			lifetime.Cancel();
		}
	}

	private static async Task StopWhenParentExitsAsync(Process parent, CancellationToken ct)
	{
		try
		{
			await parent.WaitForExitAsync(ct);
			Environment.Exit(0);
		}
		catch (OperationCanceledException)
		{
		}
	}
}
