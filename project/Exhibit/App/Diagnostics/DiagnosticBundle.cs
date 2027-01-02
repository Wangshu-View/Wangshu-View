using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics.X86;
using System.Security.Cryptography;
using System.Text.Json;

namespace Exhibit.App.Diagnostics;

internal static class DiagnosticBundle
{
	public static string Create(string? destination = null)
	{
		string root = AppContext.BaseDirectory;
		string fullPath = Path.GetFullPath(destination ?? Path.Combine(root, $"展台诊断-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.zip"));
		Directory.CreateDirectory(Path.GetDirectoryName(fullPath));
		ZipArchive archive;
		using (FileStream stream = new FileStream(fullPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
		{
			archive = new ZipArchive(stream, ZipArchiveMode.Create);
			try
			{
				Json("environment.json", new
				{
					Utc = DateTimeOffset.UtcNow,
					Os = RuntimeInformation.OSDescription,
					Architecture = RuntimeInformation.ProcessArchitecture.ToString(),
					Runtime = RuntimeInformation.FrameworkDescription,
					ProcessorCount = Environment.ProcessorCount,
					Cpu = Environment.GetEnvironmentVariable("PROCESSOR_IDENTIFIER"),
					Avx = Avx.IsSupported,
					Avx2 = Avx2.IsSupported,
					AvailableMemory = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes,
					Build = typeof(App).Assembly.GetName().Version?.ToString()
				});
				string[] source = new string[10] { "Exhibit.dll", "Exhibit.Scanning.dll", "Exhibit.runtimeconfig.json", "OpenCvSharpExtern.dll", "onnxruntime.dll", "vcruntime140.dll", "vcruntime140_1.dll", "msvcp140.dll", "Models/lcnet100_h_e_bifpn_256_fp32.onnx", "Models/docres-128-fp32.onnx" };
				Json("files.json", source.Select((string name) =>
				{
					string path = Path.Combine(root, name);
					if (!File.Exists(path))
					{
						return new
						{
							Name = name,
							Bytes = (long?)null,
							SHA256 = (string)null
						};
					}
					using FileStream fileStream2 = File.OpenRead(path);
					return new
					{
						Name = name,
						Bytes = (long?)fileStream2.Length,
						SHA256 = Convert.ToHexString(SHA256.HashData(fileStream2))
					};
				}).ToArray());
				string data = Path.Combine(root, "data");
				foreach (string item in new string[6] { "camera-preferences.json", "scan-tuning.json", "scan-preferences.json", "presentation.json", "storage.json", "album-startup.json" }.Select((string name) => Path.Combine(data, name)).Concat(new string[6] { "application.jsonl", "pipeline.jsonl", "pipeline-events.jsonl", "performance.jsonl", "camera.jsonl", "startup-timing.txt" }.SelectMany((string name) => new string[2]
				{
					Path.Combine(data, "diagnostics", name),
					Path.Combine(data, "diagnostics", name + ".previous")
				})).Concat(AppLog.RecentFiles(3)).Where(File.Exists))
				{
					using FileStream fileStream = new FileStream(item, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
					if (fileStream.Length > 4000000)
					{
						fileStream.Seek(-4000000L, SeekOrigin.End);
					}
					using Stream destination2 = archive.CreateEntry("data/" + Path.GetRelativePath(data, item).Replace('\\', '/')).Open();
					fileStream.CopyTo(destination2);
				}
				return fullPath;
			}
			finally
			{
				if (archive != null)
				{
					((IDisposable)archive).Dispose();
				}
			}
		}
		void Json(string name, object value)
		{
			using Stream utf8Json = archive.CreateEntry(name).Open();
			JsonSerializer.Serialize(utf8Json, value, new JsonSerializerOptions
			{
				WriteIndented = true
			});
		}
	}
}
