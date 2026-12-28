using System;
using System.Buffers;
using System.Diagnostics;
using System.Threading;

namespace Exhibit.App.Capture;

public sealed class CameraFrame : IDisposable
{
	private int _references = 1;

	private readonly Action<byte[]> _return;

	public byte[] Data { get; }

	public int Width { get; }

	public int Height { get; }

	public int Stride => Width * 4;

	public int Length => Stride * Height;

	public long Session { get; }

	public long Timestamp { get; } = Stopwatch.GetTimestamp();

	public CameraFrame(byte[] data, int width, int height, long session, Action<byte[]>? returnBuffer = null)
	{
		Data = data;
		Width = width;
		Height = height;
		Session = session;
		_return = returnBuffer ?? new Action<byte[]>(ReturnShared);
	}

	private static void ReturnShared(byte[] data)
	{
		ArrayPool<byte>.Shared.Return(data);
	}

	public CameraFrame Retain()
	{
		Interlocked.Increment(ref _references);
		return this;
	}

	public void Dispose()
	{
		if (Interlocked.Decrement(ref _references) == 0)
		{
			_return(Data);
		}
	}
}
