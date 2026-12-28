using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace Exhibit.App.Capture;

internal static class ShutterCountdown
{
	internal static async Task<bool> RunAsync(TimeSpan duration, Action<int> tick, Func<bool> allowed, Func<Task> capture, CancellationToken token)
	{
		Stopwatch clock = Stopwatch.StartNew();
		int last = -1;
		while (duration > clock.Elapsed)
		{
			token.ThrowIfCancellationRequested();
			double totalSeconds = (duration - clock.Elapsed).TotalSeconds;
			if (totalSeconds <= 0.0)
			{
				break;
			}
			int num = (int)Math.Ceiling(totalSeconds);
			if (num != last)
			{
				last = num;
				tick(num);
			}
			await Task.Delay(TimeSpan.FromSeconds(Math.Max(0.001, totalSeconds - (double)(num - 1))), token);
		}
		token.ThrowIfCancellationRequested();
		if (!allowed())
		{
			return false;
		}
		await capture();
		return true;
	}

	internal static async Task RepeatAsync(TimeSpan interval, Action<int> tick, Func<bool> allowed, Func<Task<bool>> capture, CancellationToken token)
	{
		while (true)
		{
			bool saved = false;
			if (!(await RunAsync(interval, tick, allowed, async () =>
			{
				saved = await capture();
			}, token)) || !saved)
			{
				break;
			}
		}
	}
}
