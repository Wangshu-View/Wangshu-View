using System;
using System.Collections.Generic;
using System.Windows.Media;
using Exhibit.App.Annotations;

namespace Exhibit.App.Canvas.Dx;

/// <summary>
/// 实时层实例缓存：稳定前缀只烘焙一次，每帧只重算尾段，并以「首个变化实例」通知原生做尾段增量上传。
/// 每段胶囊的起止切分法线依赖相邻段方向：段 i 需要节点 i-1、i、i+1、i+2，
/// 因此只有 i+2 也落在稳定前缀内（i ≤ stable-3）的段才可缓存 → 稳定前缀覆盖段 [0, stable-2)，共 max(0, stable-2) 条。
/// 尾段从稳定前缀最后一条可缓存段的下一段（stable-2）起算，才能让跨边界段与前缀最后一段的终点法线都用完整节点算对；
/// 若尾段从 stable 或 stable-1 起算，这条跨边界段谁都不产出或法线缺失 → 书写中固定缺一段（断墨）/节点叠色小点。
/// firstChanged = 旧缓存前缀的实例数：旧前缀内容永不回改，其后（新缓存的段 + 全部尾段）全部重算重传。
/// </summary>
internal sealed class WsDrawLiveCache
{
	private readonly List<InkNode> _stableNodes = new List<InkNode>();

	private float[] _stableFloats = new float[1024];

	private int _stableFloatCount;

	private int _stableCount;

	private float[] _liveFloats = new float[1024];

	/// <summary>完整实时层实例缓冲（total*14 float），下一次 Update 会原地复用。</summary>
	public float[] Floats => _liveFloats;

	/// <summary>已缓存稳定前缀节点数。</summary>
	public int StableCount => _stableCount;

	/// <summary>已缓存稳定前缀实例数（对应可缓存段 [0, stable-2) 中未跳过的段）。</summary>
	public int StableInstanceCount => _stableFloatCount / WsDrawInkBridge.FloatsPerInstance;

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
		if (nodes == null)
		{
			firstChanged = 0;
			return 0;
		}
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
			_stableNodes.Capacity = Math.Max(_stableNodes.Capacity, stable);
			for (int i = _stableCount; i < stable; i++)
			{
				_stableNodes.Add(nodes[i]);
			}
			// 旧缓存覆盖段 [0, max(0, prevStable-2))，新缓存覆盖段 [0, max(0, stable-2))；
			// AppendRange(start, end) 产出段 [start, end-1)，lookahead 节点 i+2 需在 _stableNodes 内，
			// 故只追加段 [fromSeg, stable-2)，节点区间 end = (stable-2)+1 = stable-1。
			int fromSeg = Math.Max(0, prevStable - 2);
			int cacheSegEnd = stable - 2;
			if (cacheSegEnd > fromSeg)
			{
				WsDrawInkBridge.AppendRange(_stableNodes, fromSeg, cacheSegEnd + 1, color, ref _stableFloats, ref _stableFloatCount);
			}
			_stableCount = stable;
			if (_stableFloatCount > oldStableFloats)
			{
				if (_liveFloats.Length < _stableFloatCount)
				{
					int cap = _liveFloats.Length < 64 ? 64 : _liveFloats.Length;
					while (cap < _stableFloatCount)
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
		// 尾段从 stable-2 起算，覆盖最后一/两条段（stable==nodes.Count 时仍要产出末尾段 stable-2；stable==count 且 count==2 时前缀为空、全在尾段）
		int tailFrom = stable >= 2 ? stable - 2 : 0;
		if (tailFrom < nodes.Count)
		{
			WsDrawInkBridge.AppendRange(nodes, tailFrom, nodes.Count, color, ref _liveFloats, ref floatCount);
		}
		firstChanged = oldStableFloats / WsDrawInkBridge.FloatsPerInstance;
		return floatCount / WsDrawInkBridge.FloatsPerInstance;
	}
}
