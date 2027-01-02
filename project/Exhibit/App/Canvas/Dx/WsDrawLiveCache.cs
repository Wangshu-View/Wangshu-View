using System;
using System.Collections.Generic;
using System.Windows.Media;
using Exhibit.App.Annotations;

namespace Exhibit.App.Canvas.Dx;

/// <summary>
/// 实时层实例缓存：稳定前缀只烘焙一次，每帧只重算尾段，并以「首个变化实例」通知原生做尾段增量上传。
/// 稳定前缀覆盖节点 [0, stable) 之间的段（到 stable-1 为止，即 stable-1 条段），
/// 尾段必须从稳定前缀的最后一个节点（stable-1）起算，才能画出跨边界段 (stable-1 → stable)。
/// 若尾段从 stable 起算，这条跨边界段谁都不产出 → 书写中笔迹固定缺一段（断墨），
/// 直到 stable 再次前移、该段并进稳定前缀才被补上（瞬间接上）。
/// </summary>
internal sealed class WsDrawLiveCache
{
	private readonly List<InkNode> _stableNodes = new List<InkNode>();

	private float[] _stableFloats = new float[1024];

	private int _stableFloatCount;

	private int _stableCount;

	private float[] _liveFloats = new float[1024];

	/// <summary>完整实时层实例缓冲（total*10 float），下一次 Update 会原地复用。</summary>
	public float[] Floats => _liveFloats;

	public int StableCount => _stableCount;

	public void Reset()
	{
		_stableNodes.Clear();
		_stableFloatCount = 0;
		_stableCount = 0;
	}

	/// <summary>
	/// 用当前渲染节点（[0, stable) 稳定前缀 + 后续尾段）刷新实时层实例，返回总实例数。
	/// firstChanged 为相对上一帧首个可能变化的实例下标：原生保留 [0, firstChanged) 的前缀，只覆盖尾段。
	/// </summary>
	public int Update(IReadOnlyList<InkNode> nodes, int stable, Color color, out int firstChanged)
	{
		if (stable < 0)
		{
			stable = 0;
		}
		if (stable > nodes.Count)
		{
			stable = nodes.Count;
		}
		if (stable < _stableCount)
		{
			Reset();
		}
		int prevStable = _stableCount;
		int oldStableFloats = _stableFloatCount;
		if (stable > _stableCount)
		{
			// 稳定前缀扩展：只把新增稳定节点补进缓存（稳定节点一经确定不再改变），
			// 实例侧只追加新产生的段 [max(0, 旧稳定数-1), 新稳定数)。
			_stableNodes.Capacity = Math.Max(_stableNodes.Capacity, stable);
			for (int i = _stableCount; i < stable; i++)
			{
				_stableNodes.Add(nodes[i]);
			}
			int from = prevStable > 0 ? prevStable - 1 : 0;
			WsDrawInkBridge.AppendRange(_stableNodes, from, stable, color, ref _stableFloats, ref _stableFloatCount);
			_stableCount = stable;
			if (_stableFloatCount > oldStableFloats)
			{
				// 稳定前缀在实时层中的前缀同步扩展（旧前缀内容不变）
				int need = _stableFloatCount;
				if (_liveFloats.Length < need)
				{
					int cap = _liveFloats.Length < 64 ? 64 : _liveFloats.Length;
					while (cap < need)
					{
						cap *= 2;
					}
					float[] next = new float[cap];
					Array.Copy(_liveFloats, next, oldStableFloats);
					_liveFloats = next;
				}
				Array.Copy(_stableFloats, oldStableFloats, _liveFloats, oldStableFloats, _stableFloatCount - oldStableFloats);
			}
		}
		int floatCount = _stableFloatCount;
		if (stable < nodes.Count)
		{
			int tailFrom = stable > 0 ? stable - 1 : 0;
			WsDrawInkBridge.AppendRange(nodes, tailFrom, nodes.Count, color, ref _liveFloats, ref floatCount);
		}
		firstChanged = Math.Max(0, Math.Min(prevStable, stable) - 1);
		return floatCount / WsDrawInkBridge.FloatsPerInstance;
	}
}
