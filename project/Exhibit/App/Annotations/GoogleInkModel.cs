using System;
using System.Buffers;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using Microsoft.Win32.SafeHandles;

namespace Exhibit.App.Annotations;

internal sealed class GoogleInkModel : IDisposable
{
	private struct Result
	{
		public double X;

		public double Y;

		public double Seconds;

		public float Pressure;

		public float Reserved;
	}

	private sealed class ModelHandle : SafeHandleZeroOrMinusOneIsInvalid
	{
		public ModelHandle()
			: base(ownsHandle: true)
		{
		}

		protected override bool ReleaseHandle()
		{
			Destroy(handle);
			return true;
		}
	}

	internal readonly record struct PointWithSample(InkSample Sample, InkNode Node);

	private struct WidthState
	{
		public double Radius;

		public double Time;

		public Point Position;

		public bool HasPoint;
	}

	private const string Library = "WangshuInkModeler.dll";

	private readonly ModelHandle _handle;

	private readonly Result[] _buffer;

	private bool _disposed;

	private readonly double _dpi;

	private readonly double _canvasPerPixel;

	private readonly double _width;

	private readonly MotionWindow _motion = new MotionWindow();

	private InkSample? _last;

	private Point _originCanvas;

	private double _seconds;

	private WidthState _widthState;

	public double Speed { get; private set; }

	public long OutputCount { get; private set; }

	[DllImport("WangshuInkModeler.dll", CallingConvention = CallingConvention.Cdecl, EntryPoint = "ws_ink_create")]
	private static extern ModelHandle Create(float dpi);

	[DllImport("WangshuInkModeler.dll", CallingConvention = CallingConvention.Cdecl, EntryPoint = "ws_ink_destroy")]
	private static extern void Destroy(IntPtr handle);

	[DllImport("WangshuInkModeler.dll", CallingConvention = CallingConvention.Cdecl, EntryPoint = "ws_ink_update")]
	private static extern int UpdateNative(ModelHandle handle, int kind, float x, float y, double seconds, float pressure, [Out] Result[] output, int capacity);

	[DllImport("WangshuInkModeler.dll", CallingConvention = CallingConvention.Cdecl, EntryPoint = "ws_ink_preview")]
	private static extern int PreviewNative(ModelHandle handle, double idleSeconds, [Out] Result[] output, int capacity);

	[DllImport("WangshuInkModeler.dll", CallingConvention = CallingConvention.Cdecl, EntryPoint = "ws_ink_live_models")]
	internal static extern int LiveModels();

	public GoogleInkModel(double canvasPerDip, double dpi, double width)
	{
		_dpi = dpi;
		_canvasPerPixel = canvasPerDip / dpi;
		_width = width;
		_handle = Create((float)dpi);
		if (_handle.IsInvalid)
		{
			_handle.Dispose();
			throw new InvalidOperationException("Google 墨迹模型初始化失败");
		}
		_buffer = ArrayPool<Result>.Shared.Rent(2048);
	}

	public List<PointWithSample> Update(InkSample input, bool up = false)
	{
		InkSample inkSample = _last ?? input;
		double seconds = _seconds;
		InkSample? last = _last;
		Point screenPosition;
		if (!last.HasValue)
		{
			_originCanvas = input.Position;
			MotionWindow motion = _motion;
			screenPosition = input.ScreenPosition;
			double num = screenPosition.X * _dpi;
			screenPosition = input.ScreenPosition;
			motion.Reset(new Point(num, screenPosition.Y * _dpi), input.TimeMs);
		}
		else
		{
			_seconds += Math.Clamp((input.TimeMs - inkSample.TimeMs) / 1000.0, 1E-06, 0.25);
			if (!up)
			{
				MotionWindow motion2 = _motion;
				screenPosition = input.ScreenPosition;
				double num2 = screenPosition.X * _dpi;
				screenPosition = input.ScreenPosition;
				motion2.Add(new Point(num2, screenPosition.Y * _dpi), input.TimeMs);
			}
		}
		Speed = _motion.Speed(input.TimeMs);
		Vector val = (input.Position - _originCanvas) / _canvasPerPixel;
		ModelHandle handle = _handle;
		last = _last;
		int num3 = UpdateNative(handle, last.HasValue ? ((!up) ? 1 : 2) : 0, (float)val.X, (float)val.Y, _seconds, input.DevicePressure ?? (-1f), _buffer, _buffer.Length);
		if (num3 < 0)
		{
			throw new InvalidOperationException("Google 墨迹输入被拒绝：" + num3);
		}
		_last = input;
		List<PointWithSample> list = new List<PointWithSample>(num3);
		for (int i = 0; i < num3; i++)
		{
			Result value = _buffer[i];
			double num4 = ((_seconds == seconds) ? 1.0 : Math.Clamp((value.Seconds - seconds) / (_seconds - seconds), 0.0, 1.0));
			double timeMs = ((value.Seconds > _seconds) ? (input.TimeMs + (value.Seconds - _seconds) * 1000.0) : (inkSample.TimeMs + (input.TimeMs - inkSample.TimeMs) * num4));
			InkSample metadata = new InkSample(inkSample.Position + (input.Position - inkSample.Position) * num4, inkSample.ScreenPosition + (input.ScreenPosition - inkSample.ScreenPosition) * num4, timeMs, (!input.DevicePressure.HasValue || value.Pressure < 0f) ? ((float?)null) : new float?(Math.Clamp(value.Pressure, 0f, 1f)));
			list.Add(Convert(value, metadata, ref _widthState));
		}
		OutputCount += num3;
		return list;
	}

	public List<PointWithSample> Preview(double displayTime)
	{
		InkSample? last = _last;
		if (last.HasValue)
		{
			InkSample valueOrDefault = last.GetValueOrDefault();
			int num = PreviewNative(_handle, Math.Clamp((displayTime - valueOrDefault.TimeMs) / 1000.0, 0.0, 0.1), _buffer, _buffer.Length);
			if (num < 0)
			{
				return new List<PointWithSample>();
			}
			List<PointWithSample> list = new List<PointWithSample>(num);
			WidthState state = _widthState;
			for (int i = 0; i < num; i++)
			{
				Result value = _buffer[i];
				InkSample metadata = valueOrDefault with
				{
					TimeMs = valueOrDefault.TimeMs + Math.Max(0.0, value.Seconds - _seconds) * 1000.0
				};
				list.Add(Convert(value, metadata, ref state));
			}
			return list;
		}
		return new List<PointWithSample>();
	}

	private PointWithSample Convert(Result value, InkSample metadata, ref WidthState state)
	{
		Point val = _originCanvas + new Vector(value.X, value.Y) * _canvasPerPixel;
		float? devicePressure = metadata.DevicePressure;
		double num;
		if (devicePressure.HasValue)
		{
			float valueOrDefault = devicePressure.GetValueOrDefault();
			num = _width * (0.22 + 0.78 * Math.Sqrt(valueOrDefault)) / 2.0;
		}
		else
		{
			num = _width * (1.4 - 0.6 * InkMetrics.SmoothStep(Speed / (500.0 * _dpi))) / 2.0;
		}
		double num2 = num;
		if (!state.HasPoint)
		{
			state.Radius = ((!metadata.DevicePressure.HasValue) ? (_width / 2.0) : num2);
		}
		else
		{
			double num3 = Math.Max(0.0, value.Seconds - state.Time);
			double num4 = state.Radius + (num2 - state.Radius) * Math.Clamp(1.0 - Math.Exp((0.0 - num3) / 0.06), 0.02, 0.35);
			double val2 = _width * 1.5 * num3;
			Vector val3 = val - state.Position;
			double num5 = Math.Min(val2, val3.Length * 0.35);
			state.Radius += Math.Clamp(num4 - state.Radius, 0.0 - num5, num5);
		}
		state.Position = val;
		state.Time = value.Seconds;
		state.HasPoint = true;
		return new PointWithSample(metadata, new InkNode(val, Math.Max(_width * 0.05, state.Radius), metadata.DevicePressure ?? 0.5f));
	}

	public void Dispose()
	{
		if (!_disposed)
		{
			_disposed = true;
			_handle.Dispose();
			ArrayPool<Result>.Shared.Return(_buffer);
		}
	}
}
