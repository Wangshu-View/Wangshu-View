using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Exhibit.App.Preferences;

namespace Exhibit.App.Audio;

public static class SoundFeedback
{
	[StructLayout(LayoutKind.Sequential, Pack = 2)]
	private struct WaveFormat
	{
		public ushort Tag;

		public ushort Channels;

		public uint SamplesPerSecond;

		public uint AverageBytesPerSecond;

		public ushort BlockAlign;

		public ushort Bits;

		public ushort Extra;
	}

	[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
	private struct WaveCaps
	{
		public ushort Manufacturer;

		public ushort Product;

		public uint Version;

		[MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
		public string Name;

		public uint Formats;

		public ushort Channels;

		public ushort Reserved;

		public uint Support;
	}

	private struct WaveHeader
	{
		public IntPtr Data;

		public uint Length;

		public uint Recorded;

		public UIntPtr User;

		public uint Flags;

		public uint Loops;

		public IntPtr Next;

		public UIntPtr Reserved;
	}

	private static readonly SemaphoreSlim Voice = new SemaphoreSlim(1, 1);

	private static readonly IReadOnlyDictionary<SoundCue, byte[]> Samples = Enum.GetValues<SoundCue>().ToDictionary((SoundCue c) => c, CreatePcm);

	public static string? LastError { get; private set; }

	public static void Play(SoundCue cue)
	{
		PresentationPreference current = PresentationSettings.Current;
		if (current.SoundEnabled && current.OutputDevice != null)
		{
			PlayAsync(cue, current.OutputDevice, (cue == SoundCue.Shutter) ? current.EffectiveShutterVolume : current.EffectivePageVolume);
		}
	}

	public static IReadOnlyList<SoundDevice> Devices()
	{
		List<SoundDevice> list = new List<SoundDevice>
		{
			new SoundDevice("default", "跟随系统默认设备", uint.MaxValue)
		};
		for (uint num = 0u; num < waveOutGetNumDevs(); num++)
		{
			if (waveOutGetDevCapsW((UIntPtr)num, out var caps, (uint)Marshal.SizeOf<WaveCaps>()) == 0)
			{
				string id = InterfaceName(num) ?? $"caps:{caps.Manufacturer}:{caps.Product}:{caps.Name}";
				list.Add(new SoundDevice(id, caps.Name, num));
			}
		}
		return list;
	}

	public static async Task<string?> PlayAsync(SoundCue cue, string? outputId, double volume)
	{
		volume = (double.IsFinite(volume) ? Math.Clamp(volume, 0.0, 1.0) : 0.0);
		if (volume == 0.0)
		{
			return null;
		}
		if (outputId == null)
		{
			return "请先选择音效输出设备。";
		}
		if (!(await Voice.WaitAsync(0)))
		{
			return "音效正在播放，请稍后试听。";
		}
		try
		{
			return await Task.Run(async () =>
			{
				nint handle = 0;
				nint header = 0;
				nint data = 0;
				bool prepared = false;
				try
				{
					SoundDevice soundDevice = Devices().FirstOrDefault((SoundDevice d) => d.Id == outputId);
					if ((object)soundDevice == null)
					{
						return LastError = "所选音效设备已断开，暂停音效；不会切到其他音箱。";
					}
					byte[] array = Samples[cue];
					if (volume < 0.999)
					{
						array = (byte[])array.Clone();
						for (int num = 0; num < array.Length; num += 2)
						{
							short num2 = (short)((double)BitConverter.ToInt16(array, num) * Math.Clamp(volume, 0.0, 1.0));
							array[num] = (byte)num2;
							array[num + 1] = (byte)(num2 >> 8);
						}
					}
					WaveFormat format = new WaveFormat
					{
						Tag = 1,
						Channels = 1,
						SamplesPerSecond = 44100u,
						AverageBytesPerSecond = 88200u,
						BlockAlign = 2,
						Bits = 16
					};
					Check(waveOutOpen(out handle, soundDevice.NativeId, ref format, (IntPtr)0, (IntPtr)0, 0u));
					data = Marshal.AllocHGlobal(array.Length);
					Marshal.Copy(array, 0, data, array.Length);
					header = Marshal.AllocHGlobal(Marshal.SizeOf<WaveHeader>());
					Marshal.StructureToPtr(new WaveHeader
					{
						Data = data,
						Length = (uint)array.Length
					}, header, fDeleteOld: false);
					uint size = (uint)Marshal.SizeOf<WaveHeader>();
					Check(waveOutPrepareHeader(handle, header, size));
					prepared = true;
					Check(waveOutWrite(handle, header, size));
					long deadline = Environment.TickCount64 + 3000;
					while ((Marshal.PtrToStructure<WaveHeader>(header).Flags & 1) == 0)
					{
						if (Environment.TickCount64 > deadline)
						{
							throw new TimeoutException("音效设备响应超时。");
						}
						await Task.Delay(15);
					}
					LastError = null;
					return (string)null;
				}
				catch (Exception ex) when ((ex is InvalidOperationException || ex is TimeoutException) ? true : false)
				{
					return LastError = ex.Message;
				}
				finally
				{
					if (handle != 0)
					{
						waveOutReset(handle);
						if (prepared)
						{
							waveOutUnprepareHeader(handle, header, (uint)Marshal.SizeOf<WaveHeader>());
						}
						waveOutClose(handle);
					}
					if (header != 0)
					{
						Marshal.FreeHGlobal(header);
					}
					if (data != 0)
					{
						Marshal.FreeHGlobal(data);
					}
				}
			});
		}
		finally
		{
			Voice.Release();
		}
	}

	public static byte[] CreatePcm(SoundCue cue)
	{
		if ((uint)cue > 1u)
		{
			throw new ArgumentOutOfRangeException("cue");
		}
		double num = ((cue == SoundCue.Shutter) ? 0.18 : 0.28);
		int num2 = (int)(44100.0 * num);
		byte[] array = new byte[num2 * 2];
		Random random = new Random((cue == SoundCue.Shutter) ? 1701 : 2701);
		double num3 = 0.0;
		double num4 = 0.0;
		double num5 = 0.0;
		for (int i = 0; i < num2; i++)
		{
			double t = (double)i / 44100.0;
			_ = t / num;
			double num6 = random.NextDouble() * 2.0 - 1.0;
			num3 += (num6 - num3) * ((cue == SoundCue.Shutter) ? 0.13 : 0.28);
			num4 += (num6 - num4) * 0.025;
			double num7;
			if (cue == SoundCue.Shutter)
			{
				num5 += Math.PI * 2.0 * (95.0 + 75.0 * Math.Exp((0.0 - t) / 0.025)) / 44100.0;
				num7 = (Math.Sin(num5) * 0.48 + Math.Sin(num5 * 1.7) * 0.045 + num3 * 0.12) * (1.0 - Math.Exp((0.0 - t) / 0.005)) * Math.Exp((0.0 - t) / 0.043);
			}
			else
			{
				double num8 = 0.72 * Swell(0.105, 0.06) + 0.28 * Swell(0.173, 0.036) + 0.12 * Swell(0.211, 0.023);
				double num9 = 0.86 + 0.09 * Math.Sin(Math.PI * 38.0 * t) + 0.05 * Math.Sin(Math.PI * 74.0 * t);
				num7 = (num3 - num4) * num8 * num9 * 0.48;
			}
			double val = Math.Min(1.0, t / 0.006) * Math.Min(1.0, (num - t - 2.2675736961451248E-05) / 0.016);
			short num10 = (short)Math.Round(Math.Clamp(num7 * Math.Max(0.0, val), -0.8, 0.8) * 32767.0);
			array[i * 2] = (byte)num10;
			array[i * 2 + 1] = (byte)(num10 >> 8);
			double Swell(double center, double width)
			{
				return Math.Exp(0.0 - Math.Pow((t - center) / width, 2.0));
			}
		}
		return array;
	}

	private static string? InterfaceName(uint id)
	{
		IntPtr intPtr = Marshal.AllocHGlobal(4);
		try
		{
			Marshal.WriteInt32(intPtr, 0);
			if (waveOutMessage((nint)id, 2061u, intPtr, (IntPtr)0) != 0)
			{
				return null;
			}
			int num = Marshal.ReadInt32(intPtr);
			if (num <= 2 || num > 65536)
			{
				return null;
			}
			IntPtr intPtr2 = Marshal.AllocHGlobal(num);
			try
			{
				return (waveOutMessage((nint)id, 2060u, intPtr2, (IntPtr)num) == 0) ? Marshal.PtrToStringUni(intPtr2) : null;
			}
			finally
			{
				Marshal.FreeHGlobal(intPtr2);
			}
		}
		finally
		{
			Marshal.FreeHGlobal(intPtr);
		}
	}

	private static void Check(uint result)
	{
		if (result != 0)
		{
			throw new InvalidOperationException($"音效输出不可用（Windows 音频错误 {result}）。");
		}
	}

	[DllImport("winmm.dll")]
	private static extern uint waveOutGetNumDevs();

	[DllImport("winmm.dll", CharSet = CharSet.Unicode)]
	private static extern uint waveOutGetDevCapsW(UIntPtr id, out WaveCaps caps, uint size);

	[DllImport("winmm.dll")]
	private static extern uint waveOutMessage(IntPtr id, uint message, IntPtr parameter1, IntPtr parameter2);

	[DllImport("winmm.dll")]
	private static extern uint waveOutOpen(out IntPtr handle, uint id, ref WaveFormat format, IntPtr callback, IntPtr instance, uint flags);

	[DllImport("winmm.dll")]
	private static extern uint waveOutPrepareHeader(IntPtr handle, IntPtr header, uint size);

	[DllImport("winmm.dll")]
	private static extern uint waveOutWrite(IntPtr handle, IntPtr header, uint size);

	[DllImport("winmm.dll")]
	private static extern uint waveOutReset(IntPtr handle);

	[DllImport("winmm.dll")]
	private static extern uint waveOutUnprepareHeader(IntPtr handle, IntPtr header, uint size);

	[DllImport("winmm.dll")]
	private static extern uint waveOutClose(IntPtr handle);
}
