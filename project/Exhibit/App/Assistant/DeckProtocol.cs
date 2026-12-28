using System;
using System.Linq;

namespace Exhibit.App.Assistant;

internal static class DeckProtocol
{
	internal static bool Matches(string path)
	{
		string text = default;
		int num;
		if (path.Contains("vid_1ff7&pid_", StringComparison.OrdinalIgnoreCase))
		{
			text = path.ToLowerInvariant().Split("pid_").Last();
			num = ((text != null && text.Length >= 4) ? 1 : 0);
		}
		else
		{
			num = 0;
		}
		bool flag = (byte)num != 0;
		if (flag)
		{
			bool flag2;
			switch (text.Substring(0, 4).ToUpperInvariant())
			{
			case "0F16":
			case "0F56":
			case "0F05":
			case "0F51":
			case "0F18":
			case "0F6E":
			case "0F4E":
			case "0F59":
			case "0F63":
			case "0F6F":
			case "0F64":
				flag2 = true;
				break;
			default:
				flag2 = false;
				break;
			}
			flag = flag2;
		}
		return flag;
	}

	internal static byte[] Output(int length, bool? lamp)
	{
		ReadOnlySpan<byte> readOnlySpan;
		if (lamp.HasValue)
		{
			readOnlySpan = ((lamp != true) ? ((ReadOnlySpan<byte>)new byte[9] { 170, 187, 204, 2, 2, 2, 0, 0, 0 }) : ((ReadOnlySpan<byte>)new byte[9] { 170, 187, 204, 2, 2, 2, 0, 1, 50 }));
		}
		else
		{
			readOnlySpan = new byte[5] { 170, 187, 204, 4, 0 };
		}
		ReadOnlySpan<byte> readOnlySpan2 = readOnlySpan;
		if (length < readOnlySpan2.Length || length > 4096)
		{
			return Array.Empty<byte>();
		}
		byte[] array = new byte[length];
		readOnlySpan2.CopyTo(array);
		return array;
	}

	internal static string Decode(ReadOnlySpan<byte> report)
	{
		bool flag = report.Length < 5;
		if (!flag)
		{
			byte b = report[0];
			bool flag2 = ((b == 0 || b == 170) ? true : false);
			flag = !flag2;
		}
		if (flag)
		{
			return "";
		}
		ReadOnlySpan<byte> readOnlySpan = report.Slice(1);
		if (readOnlySpan.Length < 4 || readOnlySpan[0] != 187 || readOnlySpan[1] != 204)
		{
			return "";
		}
		switch (readOnlySpan[2])
		{
		case 1:
		{
			byte b2 = readOnlySpan[3];
			if (b2 >= 1 && b2 <= 5)
			{
				return "Key" + readOnlySpan[3];
			}
			break;
		}
		case 2:
		{
			flag = readOnlySpan.Length > 8 && readOnlySpan[4] == 2;
			if (flag)
			{
				byte b2 = readOnlySpan[3];
				bool flag3 = ((b2 == 1 || b2 == 3) ? true : false);
				flag = flag3;
			}
			bool flag2 = flag;
			if (flag2)
			{
				byte b2 = readOnlySpan[6];
				bool flag3 = (uint)b2 <= 1u;
				flag2 = flag3;
			}
			if (flag2)
			{
				return (readOnlySpan[6] == 1) ? "补光灯开" : "补光灯关";
			}
			break;
		}
		case 3:
			if (readOnlySpan.Length >= 7 && readOnlySpan[3] == 1)
			{
				return readOnlySpan[6] switch
				{
					0 => "触摸灯关", 
					1 => "触摸灯开", 
					2 => "触摸灯闪烁", 
					_ => "", 
				};
			}
			break;
		case 4:
			if (readOnlySpan[3] == 1)
			{
				return "心跳";
			}
			break;
		case 5:
		{
			bool flag2 = readOnlySpan.Length > 8;
			if (flag2)
			{
				byte b2 = readOnlySpan[6];
				flag = (uint)b2 <= 1u;
				flag2 = flag;
			}
			if (flag2)
			{
				return (readOnlySpan[6] == 1) ? "补光灯开" : "补光灯关";
			}
			break;
		}
		case 12:
		{
			bool flag2 = readOnlySpan.Length > 8;
			if (flag2)
			{
				byte b2 = readOnlySpan[6];
				flag = (uint)b2 <= 1u;
				flag2 = flag;
			}
			if (flag2)
			{
				return (readOnlySpan[6] == 1) ? "开盖" : "合盖";
			}
			break;
		}
		}
		return "";
	}
}
