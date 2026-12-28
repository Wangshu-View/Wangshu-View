using System;
using System.Collections.Generic;

namespace Exhibit.App.Capture;

internal sealed class FrameBufferPool
{
	private readonly object _sync = new object();

	private readonly Stack<byte[]> _buffers = new Stack<byte[]>();

	private int _size;

	public byte[] Rent(int size)
	{
		lock (_sync)
		{
			if (_size != size)
			{
				_buffers.Clear();
				_size = size;
			}
			return (_buffers.Count > 0) ? _buffers.Pop() : GC.AllocateUninitializedArray<byte>(size);
		}
	}

	public void Return(byte[] buffer)
	{
		lock (_sync)
		{
			if (buffer.Length == _size && _buffers.Count < 2)
			{
				_buffers.Push(buffer);
			}
		}
	}

	public void Clear()
	{
		lock (_sync)
		{
			_buffers.Clear();
			_size = 0;
		}
	}
}
