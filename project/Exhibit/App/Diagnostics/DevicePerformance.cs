using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Windows.Media;

namespace Exhibit.App.Diagnostics;

/// <summary>设备性能实测所需的一组原始计数器（测量前后各取一次算增量）。</summary>
internal sealed record PerformanceCounters(
	long CameraReceived,
	long CameraPresented,
	long CameraSkipped,
	double CameraUploadMs,
	bool CameraEnabled,
	bool DxActive,
	double[]? DxStats,
	bool HardwareAvailable);

internal sealed record PerformanceReport(
	int Percent,
	string Grade,
	double UiFps,
	double UiP95Ms,
	double DxFps,
	double DxAvgMs,
	bool Hardware,
	double DeliveryPercent,
	double UploadAvgMs,
	bool CameraMeasured,
	string UiText,
	string DxText,
	string StreamText);

/// <summary>
/// 本设备性能实测：在设置页可见时采集约 1.7 秒真实渲染帧间隔、DX 引擎渲染统计与实况画面交付效率，
/// 按 界面流畅度 50% + DX 渲染 30% + 实况交付 20% 加权成百分比，并给出两字评价。
/// </summary>
internal static class DevicePerformance
{
	private const double SampleSeconds = 1.7;

	public static string GradeFor(int percent)
	{
		if (percent >= 85) return "流畅";
		if (percent >= 70) return "良好";
		if (percent >= 50) return "一般";
		if (percent >= 30) return "偏慢";
		return "吃力";
	}

	private static double Clamp(double value, double min, double max)
	{
		return Math.Clamp(value, min, max);
	}

	private static double Percentile(List<double> sorted, double fraction)
	{
		if (sorted.Count == 0) return 0.0;
		int index = (int)Math.Ceiling(fraction * sorted.Count) - 1;
		return sorted[Math.Clamp(index, 0, sorted.Count - 1)];
	}

	public static async Task<PerformanceReport> MeasureAsync(Func<PerformanceCounters> counters)
	{
		PerformanceCounters before = counters();
		List<double> intervals = new List<double>(256);
		long previous = 0;
		Stopwatch clock = Stopwatch.StartNew();

		void OnRendering(object? sender, EventArgs e)
		{
			long now = Stopwatch.GetTimestamp();
			if (previous != 0)
			{
				double ms = (now - previous) * 1000.0 / Stopwatch.Frequency;
				if (ms >= 1.0 && ms <= 250.0)
				{
					intervals.Add(ms);
				}
			}
			previous = now;
		}

		CompositionTarget.Rendering += OnRendering;
		try
		{
			await Task.Delay(TimeSpan.FromSeconds(SampleSeconds));
		}
		finally
		{
			CompositionTarget.Rendering -= OnRendering;
		}
		clock.Stop();
		PerformanceCounters after = counters();

		intervals.Sort();
		double p50 = Percentile(intervals, 0.50);
		double p95 = Percentile(intervals, 0.95);
		double maxGap = intervals.Count > 0 ? intervals[intervals.Count - 1] : 0.0;
		double uiFps = p50 > 0.0 ? 1000.0 / p50 : 0.0;
		double uiScore = intervals.Count < 8
			? 35.0
			: Clamp((100.0 - Math.Max(0.0, p95 - 20.0) * 2.0) * 0.65
				+ (100.0 - Math.Max(0.0, maxGap - 45.0) * 1.2) * 0.35, 10.0, 100.0);

		double[]? stats = after.DxStats;
		bool dxValid = after.DxActive && stats != null && stats.Length >= 7 && stats[0] >= 1.0;
		bool hardware = after.HardwareAvailable || (dxValid && stats![6] >= 1.0);
		double dxFps = dxValid ? stats![0] : 0.0;
		double dxAvgMs = dxValid ? stats![1] : 0.0;
		double dxGapMs = dxValid ? stats![2] : 0.0;
		double dxScore;
		if (dxValid)
		{
			dxScore = hardware
				? Clamp(100.0 - Math.Max(0.0, dxAvgMs - 18.0) * 2.0 - Math.Max(0.0, dxGapMs - 40.0) * 0.6, 15.0, 100.0)
				: 28.0;
		}
		else
		{
			dxScore = after.HardwareAvailable ? 55.0 : 20.0;
		}

		long receivedDelta = Math.Max(0L, after.CameraReceived - before.CameraReceived);
		long presentedDelta = Math.Max(0L, after.CameraPresented - before.CameraPresented);
		long skippedDelta = Math.Max(0L, after.CameraSkipped - before.CameraSkipped);
		double uploadDelta = Math.Max(0.0, after.CameraUploadMs - before.CameraUploadMs);
		bool cameraMeasured = after.CameraEnabled && receivedDelta > 0 && presentedDelta > 0;
		double delivery = cameraMeasured ? Clamp((double)presentedDelta / receivedDelta * 100.0, 0.0, 100.0) : 0.0;
		double uploadAvg = presentedDelta > 0 ? uploadDelta / presentedDelta : 0.0;
		double streamScore;
		if (cameraMeasured)
		{
			double skipPenalty = (double)skippedDelta / Math.Max(1L, presentedDelta + skippedDelta) * 30.0;
			double uploadPenalty = Math.Max(0.0, uploadAvg - 8.0) * 4.0;
			streamScore = Clamp(delivery - skipPenalty - uploadPenalty, 10.0, 100.0);
		}
		else
		{
			// 实况未采集（如相册/暂停）时，不臆造画面交付分，改以 DX 渲染表现折算。
			streamScore = dxScore;
		}

		int percent = (int)Math.Round(Clamp(uiScore * 0.50 + dxScore * 0.30 + streamScore * 0.20, 1.0, 100.0));
		string uiText = intervals.Count >= 8
			? $"界面 {uiFps:0} FPS · 95% 帧间隔 {p95:0.0} ms · 最大卡顿 {maxGap:0.0} ms"
			: "界面帧样本不足";
		string dxText = dxValid
			? $"{(hardware ? "GPU 加速" : "软件渲染")} · {dxFps:0} FPS · 平均 {dxAvgMs:0.0} ms"
			: (after.HardwareAvailable ? "GPU 可用 · 绘制引擎待运行" : "GPU 加速不可用");
		string streamText = cameraMeasured
			? $"实况交付 {delivery:0}% · 跳帧 {skippedDelta} · 拷贝 {uploadAvg:0.0} ms/帧"
			: "实况未采集 · 按渲染表现折算";
		return new PerformanceReport(percent, GradeFor(percent), uiFps, p95, dxFps, dxAvgMs, hardware,
			delivery, uploadAvg, cameraMeasured, uiText, dxText, streamText);
	}
}
