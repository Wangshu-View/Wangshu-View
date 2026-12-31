using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using Exhibit.App.Preferences;

namespace Exhibit.App.Annotations;

public partial class PalmCalibrationWindow : Window
{
	private readonly List<double> _samples = new List<double>();

	private TouchDevice? _contact;

	private long _startedAt;

	private DispatcherTimer? _holdTimer;

	private PalmEraserPreference? _suggestion;

	public PalmCalibrationWindow()
	{
		InitializeComponent();
		Loaded += (object? _, RoutedEventArgs _) => ResetPad();
	}

	internal static PalmEraserPreference Suggest(double measuredDip)
	{
		double num = Math.Clamp(measuredDip, 40.0, 480.0);
		double threshold = Math.Clamp(Math.Round(num * 0.6 / 5.0) * 5.0, PalmEraserSettings.MinimumThreshold, PalmEraserSettings.MaximumThreshold);
		double size = Math.Clamp(Math.Round(num * 0.65 / 5.0) * 5.0, PalmEraserSettings.MinimumSize, PalmEraserSettings.MaximumSize);
		return new PalmEraserPreference(Enabled: true, TriggerThresholdDip: threshold, DefaultSizeDip: size);
	}

	internal static void ApplySuggestion(PalmEraserPreference suggestion)
	{
		PalmEraserSettings.Save(PalmEraserSettings.Current with
		{
			Enabled = true,
			TriggerThresholdDip = suggestion.TriggerThresholdDip,
			DefaultSizeDip = suggestion.DefaultSizeDip
		});
	}

	private void ResetPad()
	{
		_contact = null;
		_samples.Clear();
		_suggestion = null;
		_holdTimer?.Stop();
		PadHint.Text = "在此处按下整个手掌";
		MeasuredText.Text = "尚未测量";
		ApplyButton.IsEnabled = false;
	}

	private void PadTouchDown(object sender, TouchEventArgs e)
	{
		if (_contact != null)
		{
			return;
		}
		if (!e.TouchDevice.Capture(Pad))
		{
			return;
		}
		_contact = e.TouchDevice;
		_samples.Clear();
		_startedAt = Stopwatch.GetTimestamp();
		RecordSample(e.GetTouchPoint(Pad));
		_holdTimer ??= new DispatcherTimer(DispatcherPriority.Normal, Dispatcher)
		{
			Interval = TimeSpan.FromMilliseconds(50.0)
		};
		_holdTimer.Tick -= HoldTick;
		_holdTimer.Tick += HoldTick;
		_holdTimer.Start();
		e.Handled = true;
	}

	private void PadTouchMove(object sender, TouchEventArgs e)
	{
		if (e.TouchDevice == _contact)
		{
			RecordSample(e.GetTouchPoint(Pad));
			e.Handled = true;
		}
	}

	private void PadTouchUp(object sender, TouchEventArgs e)
	{
		if (e.TouchDevice == _contact)
		{
			RecordSample(e.GetTouchPoint(Pad));
			_contact = null;
			e.TouchDevice.Capture((IInputElement)null);
			FinishMeasurement();
			e.Handled = true;
		}
	}

	private void PadLostCapture(object sender, TouchEventArgs e)
	{
		if (e.TouchDevice == _contact)
		{
			FinishMeasurement();
		}
	}

	private void HoldTick(object? sender, EventArgs e)
	{
		if (_contact == null)
		{
			_holdTimer?.Stop();
			return;
		}
		double elapsed = Stopwatch.GetElapsedTime(_startedAt).TotalMilliseconds;
		double remaining = Math.Max(0.0, 1.2 - elapsed / 1000.0);
		MeasuredText.Text = $"正在测量… 请保持手掌不动 {remaining:0.0} 秒";
		if (elapsed >= 1200.0)
		{
			FinishMeasurement();
		}
	}

	private void RecordSample(TouchPoint touchPoint)
	{
		double contact = Math.Max(touchPoint.Size.Width, touchPoint.Size.Height);
		if (contact > 0.0 && double.IsFinite(contact))
		{
			_samples.Add(contact);
		}
		double elapsed = Stopwatch.GetElapsedTime(_startedAt).TotalMilliseconds;
		double remaining = Math.Max(0.0, 1.2 - elapsed / 1000.0);
		MeasuredText.Text = ((contact > 0.0) ? $"当前接触面积：{contact:0} DIP" : "当前设备未报告接触面积") + $"，请保持 {remaining:0.0} 秒";
	}

	private void FinishMeasurement()
	{
		_holdTimer?.Stop();
		TouchDevice? contact = _contact;
		_contact = null;
		if (contact != null)
		{
			contact.Capture((IInputElement)null);
		}
		_suggestion = null;
		ApplyButton.IsEnabled = false;
		if (_samples.Count == 0)
		{
			MeasuredText.Text = "未读取到接触面积：当前触屏可能不报告接触面积，或手掌未压到区域内。可重测，或到设置里手动调节滑块。";
			return;
		}
		double peak = _samples.Max();
		if (peak < 20.0)
		{
			MeasuredText.Text = $"接触面积仅 {peak:0} DIP，像是指尖而不是手掌。请把整个手掌压在区域内重测；若设备不报告面积，请手动调节滑块。";
			return;
		}
		double[] filtered = _samples.Where((double v) => v >= peak * 0.5).ToArray();
		double average = filtered.DefaultIfEmpty(peak).Average();
		PalmEraserPreference suggestion = Suggest(average);
		_suggestion = suggestion;
		MeasuredText.Text = $"测得手掌接触面积约 {average:0} DIP → 建议触发阈值 {suggestion.TriggerThresholdDip:0} DIP，默认大小 {suggestion.DefaultSizeDip:0} DIP。";
		PadHint.Text = "校准完成";
		ApplyButton.IsEnabled = true;
	}

	private void RetryClick(object sender, RoutedEventArgs e)
	{
		ResetPad();
	}

	private void ApplyClick(object sender, RoutedEventArgs e)
	{
		if (_suggestion == null)
		{
			return;
		}
		try
		{
			ApplySuggestion(_suggestion);
			DialogResult = true;
			Close();
		}
		catch (Exception ex) when (ex is System.IO.IOException || ex is UnauthorizedAccessException)
		{
			MessageBox.Show(this, "手掌橡皮设置未保存：" + ex.Message);
		}
	}

	private void CancelClick(object sender, RoutedEventArgs e)
	{
		DialogResult = false;
		Close();
	}
}
