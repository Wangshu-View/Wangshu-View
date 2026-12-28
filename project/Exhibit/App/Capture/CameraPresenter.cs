using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Exhibit.App.Capture;

public sealed class CameraPresenter : IDisposable
{
	private readonly CameraService _camera;

	private readonly Dispatcher _dispatcher;

	private readonly DispatcherTimer _timer;

	private readonly object _sync = new object();

	private CameraFrame? _pending;

	private int _scheduled;

	private bool _disposed;

	private bool _enabled = true;

	public WriteableBitmap? Bitmap { get; private set; }

	public long BitmapSession { get; private set; }

	public long Presented { get; private set; }

	public long BusySkipped { get; private set; }

	public double UploadMilliseconds { get; private set; }

	public bool Enabled
	{
		get
		{
			lock (_sync)
			{
				return _enabled;
			}
		}
		set
		{
			_dispatcher.VerifyAccess();
			lock (_sync)
			{
				_enabled = value;
				if (!value)
				{
					_pending?.Dispose();
					_pending = null;
				}
			}
			if (!value)
			{
				_timer.Stop();
				Interlocked.Exchange(ref _scheduled, 0);
			}
		}
	}

	public event Action<WriteableBitmap, bool>? Updated;

	public CameraPresenter(CameraService camera, Dispatcher dispatcher)
	{
		_camera = camera;
		_dispatcher = dispatcher;
		_timer = new DispatcherTimer((DispatcherPriority)4, dispatcher)
		{
			Interval = TimeSpan.FromSeconds(1.0 / 30.0)
		};
		_timer.Tick += Tick;
		camera.FrameReady += OnFrame;
		camera.ShouldCopyFrame = WantsFrame;
	}

	private bool WantsFrame()
	{
		lock (_sync)
		{
			return !_disposed && _enabled && _pending == null;
		}
	}

	private void OnFrame(CameraFrame frame)
	{
		lock (_sync)
		{
			if (!_enabled || _disposed)
			{
				return;
			}
			CameraFrame? pending = _pending;
			_pending = frame.Retain();
			pending?.Dispose();
		}
		if (_dispatcher.HasShutdownStarted || Interlocked.CompareExchange(ref _scheduled, 1, 0) != 0)
		{
			return;
		}
		_dispatcher.BeginInvoke((DispatcherPriority)4, (Delegate)(Action)(() =>
		{
			lock (_sync)
			{
				if (_disposed || !_enabled)
				{
					Interlocked.Exchange(ref _scheduled, 0);
					return;
				}
			}
			_timer.Start();
		}));
	}

	private void Tick(object? sender, EventArgs e)
	{
		CameraFrame pending;
		lock (_sync)
		{
			pending = _pending;
			_pending = null;
		}
		try
		{
			if (pending == null || pending.Session != _camera.Session || !Enabled || _disposed)
			{
				return;
			}
			if (Stopwatch.GetElapsedTime(pending.Timestamp).TotalMilliseconds > 500.0)
			{
				BusySkipped++;
				return;
			}
			bool flag = Bitmap == null || ((BitmapSource)Bitmap).PixelWidth != pending.Width || ((BitmapSource)Bitmap).PixelHeight != pending.Height;
			if (flag)
			{
				Bitmap = new WriteableBitmap(pending.Width, pending.Height, 96.0, 96.0, PixelFormats.Bgr32, (BitmapPalette)null);
			}
			long timestamp = Stopwatch.GetTimestamp();
			if (!Bitmap.TryLock(new Duration(TimeSpan.Zero)))
			{
				BusySkipped++;
				return;
			}
			try
			{
				if (Bitmap.BackBufferStride == pending.Stride)
				{
					Marshal.Copy(pending.Data, 0, Bitmap.BackBuffer, pending.Length);
				}
				else
				{
					for (int i = 0; i < pending.Height; i++)
					{
						Marshal.Copy(pending.Data, i * pending.Stride, (nint)Bitmap.BackBuffer + i * Bitmap.BackBufferStride, pending.Stride);
					}
				}
				Bitmap.AddDirtyRect(new Int32Rect(0, 0, pending.Width, pending.Height));
			}
			finally
			{
				Bitmap.Unlock();
			}
			UploadMilliseconds += Stopwatch.GetElapsedTime(timestamp).TotalMilliseconds;
			BitmapSession = pending.Session;
			Presented++;
			Updated?.Invoke(Bitmap, flag);
		}
		finally
		{
			pending?.Dispose();
		}
	}

	public void Dispose()
	{
		_dispatcher.VerifyAccess();
		lock (_sync)
		{
			_disposed = true;
			_pending?.Dispose();
			_pending = null;
		}
		_timer.Stop();
		_timer.Tick -= Tick;
		_camera.FrameReady -= OnFrame;
		_camera.ShouldCopyFrame = null;
		Bitmap = null;
	}

	public void Clear()
	{
		Enabled = false;
		Bitmap = null;
		BitmapSession = 0L;
	}
}
