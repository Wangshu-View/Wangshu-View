using System.IO;

namespace Exhibit.App.Scanning;

internal sealed class ScanWorkerExitedException : IOException
{
	public int Code { get; }

	public string Stage { get; }

	public ScanWorkerExitedException(int code, string stage, string detail) : base($"算法进程意外退出（0x{(uint)code:X8}，{stage}），原图保留。{detail}")
	{
		Code = code;
		Stage = stage;
	}
}
