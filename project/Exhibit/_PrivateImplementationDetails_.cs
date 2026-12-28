using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

internal static class _003CPrivateImplementationDetails_003E
{
	public static ref T InlineArrayElementRef<TArray, T>(ref TArray array, int index) where TArray : struct
	{
		return ref Unsafe.Add(ref Unsafe.As<TArray, T>(ref array), index);
	}

	public static ReadOnlySpan<T> InlineArrayAsReadOnlySpan<TArray, T>(in TArray array, int length) where TArray : struct
	{
		return MemoryMarshal.CreateReadOnlySpan(ref Unsafe.As<TArray, T>(ref Unsafe.AsRef(in array)), length);
	}
}
