using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Exhibit.App.Imaging;

namespace Exhibit.App.Capture;

public static class CameraDiagnostics
{
	public static async Task CheckCompatibilityAsync(string path, bool checkPhoto = false)
	{
		Dictionary<string, object?> report = new Dictionary<string, object>
		{
			["Utc"] = DateTimeOffset.UtcNow,
			["Os"] = Environment.OSVersion.ToString()
		};
		await using CameraService camera = new CameraService();
		try
		{
			IReadOnlyList<CameraDevice> source = (IReadOnlyList<CameraDevice>)(report["Devices"] = await CameraService.EnumerateAsync());
			CameraPreference preference = CameraPreferences.Load();
			CameraDevice cameraDevice = source.FirstOrDefault((CameraDevice d) => d.Matches(preference?.DeviceId)) ?? source.FirstOrDefault();
			if ((object)cameraDevice == null)
			{
				report["Result"] = "No camera connected";
			}
			else
			{
				Stopwatch timer = Stopwatch.StartNew();
				await camera.StartAsync(cameraDevice.Id, preference?.ModeId);
				report["FirstFrameMs"] = timer.Elapsed.TotalMilliseconds;
				report["Mode"] = camera.Mode;
				report["Path"] = camera.ConnectionPath;
				report["Output"] = camera.ReaderOutput;
				Dictionary<string, object?> dictionary = report;
				dictionary["Adjustments"] = await camera.GetAdjustmentsAsync();
				long begin = camera.Received;
				await Task.Delay(3000);
				report["FramesIn3Seconds"] = camera.Received - begin;
				report["FreshFrame"] = camera.HasFreshFrame;
				report["CopyMs"] = camera.CopyMilliseconds;
				report["PreviewRotation"] = CameraOrientation.Effective(preference, camera.Mode.Width, camera.Mode.Height);
				report["FocusStatus"] = camera.FocusStatus;
				if (checkPhoto)
				{
					Stopwatch watch = Stopwatch.StartNew();
					CameraPhoto cameraPhoto = await camera.TakePhotoAsync();
					CameraPhoto cameraPhoto2 = CameraOrientation.Rotate(cameraPhoto, CameraOrientation.Effective(preference, cameraPhoto.Width, cameraPhoto.Height));
					report["Photo"] = new
					{
						Width = cameraPhoto.Width,
						Height = cameraPhoto.Height,
						Method = cameraPhoto.Method,
						OrientedWidth = cameraPhoto2.Width,
						OrientedHeight = cameraPhoto2.Height,
						NoPixelsDiscarded = ((long)cameraPhoto.Width * (long)cameraPhoto.Height == (long)cameraPhoto2.Width * (long)cameraPhoto2.Height),
						Milliseconds = watch.Elapsed.TotalMilliseconds
					};
					await Task.Delay(1000);
					report["FreshFrameAfterPhoto"] = camera.HasFreshFrame;
				}
			}
		}
		catch (Exception ex)
		{
			report["Error"] = ex.ToString();
		}
		report["Attempts"] = camera.Attempts;
		await File.WriteAllTextAsync(path, JsonSerializer.Serialize(report, new JsonSerializerOptions
		{
			WriteIndented = true
		}));
	}

	public static async Task RunAsync(string path)
	{
		Dictionary<string, object?> report = new Dictionary<string, object>();
		Stopwatch started = Stopwatch.StartNew();
		report["Utc"] = DateTimeOffset.UtcNow;
		report["Os"] = Environment.OSVersion.ToString();
		report["CpuCount"] = Environment.ProcessorCount;
		List<object> list = new List<object>();
		(int, int)[] array = new (int, int)[2]
		{
			(1920, 1080),
			(3840, 2160)
		};
		for (int i = 0; i < array.Length; i++)
		{
			(int, int) tuple = array[i];
			WriteableBitmap val = new WriteableBitmap(tuple.Item1, tuple.Item2, 96.0, 96.0, PixelFormats.Bgra32, (BitmapPalette)null);
			byte[] array2 = new byte[tuple.Item1 * tuple.Item2 * 4];
			Array.Fill(array2, (byte)180);
			List<double> list2 = new List<double>();
			for (int j = 0; j < 5; j++)
			{
				val.WritePixels(new Int32Rect(0, 0, tuple.Item1, tuple.Item2), (Array)array2, tuple.Item1 * 4, 0);
			}
			long allocatedBytesForCurrentThread = GC.GetAllocatedBytesForCurrentThread();
			for (int k = 0; k < 120; k++)
			{
				Stopwatch stopwatch = Stopwatch.StartNew();
				val.WritePixels(new Int32Rect(0, 0, tuple.Item1, tuple.Item2), (Array)array2, tuple.Item1 * 4, 0);
				list2.Add(stopwatch.Elapsed.TotalMilliseconds);
			}
			long num = GC.GetAllocatedBytesForCurrentThread() - allocatedBytesForCurrentThread;
			list2.Sort();
			list.Add(new
			{
				Width = tuple.Item1,
				Height = tuple.Item2,
				WritePixelsMeanMs = list2.Average(),
				P95Ms = list2[(int)((double)list2.Count * 0.95)],
				ManagedBytesPerUpdate = (double)num / 120.0,
				Note = "Synthetic bitmap upload only, not camera latency or screen FPS"
			});
		}
		report["Synthetic"] = list;
		try
		{
			IReadOnlyList<CameraDevice> readOnlyList = await CameraService.EnumerateAsync();
			report["Devices"] = readOnlyList;
			if (readOnlyList.Count > 0)
			{
				await using CameraService camera = new CameraService();
				TaskCompletionSource<bool> first = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
				List<double> frameTimes = new List<double>();
				object sampleLock = new object();
				long previous = 0L;
				camera.FrameReady += (CameraFrame frame) =>
				{
					first.TrySetResult(result: true);
					long timestamp = frame.Timestamp;
					lock (sampleLock)
					{
						if (previous != 0L)
						{
							frameTimes.Add((double)(timestamp - previous) * 1000.0 / (double)Stopwatch.Frequency);
						}
						previous = timestamp;
					}
				};
				camera.Failed += (string error) =>
				{
					report["DeviceFailure"] = error;
				};
				Stopwatch open = Stopwatch.StartNew();
				await camera.StartAsync(readOnlyList[0].Id);
				await first.Task.WaitAsync(TimeSpan.FromSeconds(15L));
				report["FirstFrameMs"] = open.Elapsed.TotalMilliseconds;
				report["Mode"] = camera.Mode;
				report["Modes"] = camera.Modes;
				report["ReaderOutput"] = camera.ReaderOutput;
				using Process process = Process.GetCurrentProcess();
				TimeSpan cpu = process.TotalProcessorTime;
				Stopwatch sampleStart = Stopwatch.StartNew();
				List<long> memory = new List<long>();
				for (int n = 0; n < 15; n++)
				{
					await Task.Delay(1000);
					process.Refresh();
					memory.Add(process.PrivateMemorySize64);
				}
				report["Capture"] = new
				{
					Received = camera.Received,
					Dropped = camera.Dropped,
					CopyMilliseconds = camera.CopyMilliseconds,
					CpuPercentAllCores = (process.TotalProcessorTime - cpu).TotalSeconds / sampleStart.Elapsed.TotalSeconds / (double)Environment.ProcessorCount * 100.0,
					PrivateMiB = memory.Select((long m) => (double)m / 1048576.0).ToArray(),
					ReaderFps = (double)camera.Received / open.Elapsed.TotalSeconds
				};
				lock (sampleLock)
				{
					frameTimes.Sort();
					report["FrameIntervalP95Ms"] = ((frameTimes.Count == 0) ? 0.0 : frameTimes[(int)((double)frameTimes.Count * 0.95)]);
				}
				Stopwatch shutter = Stopwatch.StartNew();
				CameraPhoto photo = await camera.TakePhotoAsync();
				string text = await CaptureStore.SaveAsync(photo);
				(int, int, BitmapSource) tuple2 = ImageLoader.LoadThumbnail(text);
				report["Photo"] = new
				{
					Width = photo.Width,
					Height = photo.Height,
					Method = photo.Method,
					VerifiedWidth = tuple2.Item1,
					VerifiedHeight = tuple2.Item2,
					TotalMs = shutter.Elapsed.TotalMilliseconds,
					File = text
				};
			}
			else
			{
				report["CameraTest"] = "No color camera available; actual capture and photo performance unverified";
			}
		}
		catch (Exception ex)
		{
			report["CameraTestError"] = ex.ToString();
		}
		report["ElapsedSeconds"] = started.Elapsed.TotalSeconds;
		Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path)));
		await File.WriteAllTextAsync(path, JsonSerializer.Serialize(report, new JsonSerializerOptions
		{
			WriteIndented = true
		}));
	}
}
