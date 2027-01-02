// WSDraw 输入与交互：WM_POINTER/鼠标捕获、历史帧、两指手势、实时层输入、窗口过程
// 维护人：管线与交互（管理员）；与托管侧通过输入事件 12 float 布局交互
static void PushInput(WsdCanvas* c, int type, int kind, unsigned id, int flags, float x, float y, float pressure,
	double timeMs, int history, unsigned frameId, float cw, float ch) {
	std::lock_guard<std::mutex> lk(c->inMtx);
	if (c->inCount >= kInCap) {
		c->stDropped++;
		return;
	}
	int idx = (c->inHead + c->inCount) % kInCap;
	float* e = &c->inRing[(size_t)idx * kInStride];
	e[0] = (float)type;
	e[1] = (float)kind;
	e[2] = (float)id;
	e[3] = (float)flags;
	e[4] = x; e[5] = y; e[6] = pressure;
	e[7] = (float)timeMs;
	e[8] = (float)history;
	e[9] = (float)frameId;
	e[10] = cw; e[11] = ch;
	c->inCount++;
	if (type == 0) c->stDown++;
	else if (type == 1) c->stMove++;
	else if (type == 2) c->stUp++;
	else c->stCancel++;
	if (kind == 0) c->stMouse++;
	else if (kind == 1) c->stTouch++;
	else c->stPen++;
	if (history) c->stHist++;
}

static WsdPtrState* FindPtr(WsdCanvas* c, unsigned id) {
	for (int i = 0; i < c->ptrCount; i++) {
		if (c->ptrs[i].id == id) return &c->ptrs[i];
	}
	if (c->ptrCount >= 32) return nullptr;
	WsdPtrState* st = &c->ptrs[c->ptrCount++];
	*st = WsdPtrState();
	st->id = id;
	return st;
}

// 客户区物理像素 -> 页面像素（按当前 view 逆变换）
static bool ClientToPage(WsdCanvas* c, float cx, float cy, float* px, float* py) {
	float v[6];
	{
		std::lock_guard<std::mutex> lk(c->mtx);
		std::memcpy(v, c->view, sizeof(v));
	}
	double det = (double)v[0] * v[3] - (double)v[1] * v[2];
	if (std::fabs(det) < 1e-12) return false;
	double dx = (double)cx - v[4];
	double dy = (double)cy - v[5];
	*px = (float)((dx * v[3] - dy * v[1]) / det);
	*py = (float)((-dx * v[2] + dy * v[0]) / det);
	return true;
}

// 多窗格辅助（调用方需持有 c->mtx，除非另行说明）
static int PaneAtLocked(WsdCanvas* c, float x, float y) {
	for (int i = 0; i < c->paneCount && i < kMaxPanes; i++) {
		const WsdPane& p = c->panes[i];
		if (p.w > 0 && p.h > 0 && x >= (float)p.x && x < (float)(p.x + p.w) && y >= (float)p.y && y < (float)(p.y + p.h)) return i;
	}
	return -1;
}

// 客户区像素 -> 页面像素（窗格本地坐标 + 该窗格视图矩阵的逆）
static bool PaneClientToPage(const WsdPane& p, float cx, float cy, float* px, float* py) {
	const float* v = p.view;
	double det = (double)v[0] * v[3] - (double)v[1] * v[2];
	if (std::fabs(det) < 1e-12) return false;
	double dx = (double)(cx - (float)p.x) - v[4];
	double dy = (double)(cy - (float)p.y) - v[5];
	*px = (float)((dx * v[3] - dy * v[1]) / det);
	*py = (float)((-dx * v[2] + dy * v[0]) / det);
	return true;
}

// 在窗格本地坐标系里以 c0 缩放 k 倍并平移 pan（调用方持锁）
static void ApplyPaneGesture(WsdPane& p, float c0x, float c0y, float k, float panX, float panY) {
	float* o = p.view;
	float sOld = std::sqrt(o[0] * o[0] + o[2] * o[2]);
	if (sOld < 1e-6f) return;
	float sNew = sOld * k;
	if (sNew < p.viewMinScale) k = p.viewMinScale / sOld;
	else if (sNew > p.viewMaxScale) k = p.viewMaxScale / sOld;
	o[0] = k * o[0];
	o[1] = k * o[1];
	o[2] = k * o[2];
	o[3] = k * o[3];
	o[4] = k * (o[4] - c0x) + c0x + panX;
	o[5] = k * (o[5] - c0y) + c0y + panY;
}

// 实时层单笔段链（调用方持 liveMtx）：与托管 WsDrawInkBridge 同一规则维护起止切分法线（角平分线），
// 新段到来时回写上一段终点法线并追加新段，增量脏区从上一段起（上一段几何包围盒不变）。
static void PushLiveInstance(WsdCanvas* c, float ax, float ay, float bx, float by, const float* col, float rad) {
	int oldCount = (int)(c->live.size() / kInkFloats);
	float dx = bx - ax, dy = by - ay;
	float dlen = std::sqrt(dx * dx + dy * dy);
	float nx = dlen > 1e-6f ? dx / dlen : 0.f;
	float ny = dlen > 1e-6f ? dy / dlen : 0.f;
	if (oldCount == 1 && !c->liveHasSeg) {
		// 起笔圆点改写为首段（起笔端不裁剪，终点暂不裁剪，下一段到来时回写）
		float oldInst[kInkFloats];
		std::memcpy(oldInst, c->live.data(), sizeof(oldInst));
		float* v = c->live.data();
		v[0] = ax; v[1] = ay; v[2] = bx; v[3] = by;
		v[4] = rad; v[5] = rad;
		v[6] = col[0]; v[7] = col[1]; v[8] = col[2]; v[9] = col[3];
		v[10] = 0.f; v[11] = 0.f; v[12] = 0.f; v[13] = 0.f;
		c->liveHasSeg = true;
		c->liveDirX = nx; c->liveDirY = ny;
		float oldBox[4], newBox[4];
		WsdBoxInstances(oldBox, oldInst, 0, 1);
		WsdBoxInstances(newBox, c->live.data(), 0, 1);
		WsdLiveApplyDelta(c, 0, oldBox, newBox, true);
		c->liveVersion++;
		return;
	}
	float mx = 0.f, my = 0.f;
	if (c->liveHasSeg) {
		// 上一段终点法线 = 角平分线(上一段方向, 本段方向)；转角 <= 90°(和向量长 >= sqrt2) 才切分，
		// 更急的转角若用半平面切会挖掉仅属于一段的外侧（白洞），改为零法线不裁剪；零长度新段同样不切。
		float sx = c->liveDirX + nx, sy = c->liveDirY + ny;
		float sl = std::sqrt(sx * sx + sy * sy);
		if (dlen > 1e-6f && sl >= 1.4142f) { mx = sx / sl; my = sy / sl; }
	}
	float oldLast[kInkFloats];
	if (oldCount >= 1) {
		std::memcpy(oldLast, c->live.data() + (size_t)(oldCount - 1) * kInkFloats, sizeof(oldLast));
		if (c->liveHasSeg) {
			float* prev = c->live.data() + (size_t)(oldCount - 1) * kInkFloats;
			prev[12] = mx; prev[13] = my;
		}
	}
	c->live.push_back(ax); c->live.push_back(ay);
	c->live.push_back(bx); c->live.push_back(by);
	c->live.push_back(rad); c->live.push_back(rad);
	c->live.push_back(col[0]); c->live.push_back(col[1]); c->live.push_back(col[2]); c->live.push_back(col[3]);
	c->live.push_back(c->liveHasSeg ? mx : 0.f); c->live.push_back(c->liveHasSeg ? my : 0.f);
	c->live.push_back(0.f); c->live.push_back(0.f);
	c->liveHasSeg = true;
	c->liveDirX = nx; c->liveDirY = ny;
	if (oldCount >= 1) {
		float oldBox[4], newBox[4], nb[4];
		WsdBoxInstances(oldBox, oldLast, 0, 1);
		WsdBoxInstances(newBox, c->live.data() + (size_t)(oldCount - 1) * kInkFloats, 0, 1);
		WsdBoxInstances(nb, c->live.data() + (size_t)oldCount * kInkFloats, 0, 1);
		WsdBoxUnion(newBox, nb);
		WsdLiveApplyDelta(c, oldCount - 1, oldBox, newBox, true);
	} else {
		WsdLiveMark(c, 0, 0, c->live.data(), 1, c->live.data(), true);
	}
	c->liveVersion++;
}

static void LogLiveInput(WsdCanvas* c, int type, int kind, unsigned pid) {
	if (!c->traceEnabled.load(std::memory_order_relaxed)) return;
	std::lock_guard<std::mutex> lk(c->liveMtx);
	if (c->trIn.size() < 8000) {
		c->trIn.push_back((float)type);
		c->trIn.push_back((float)kind);
		c->trIn.push_back((float)pid);
		c->trIn.push_back((float)(c->live.size() / kInkFloats));
		c->trIn.push_back((float)c->livePendingArrMs);
		c->trIn.push_back((float)c->liveVersion);
	}
}

// 实时层状态机（仅 UI 线程调用）：单指针成笔；收笔后保留到托管侧提交并调用 wsd_live_clear
// 单页模式用全局 liveColor/liveRadius；多窗格模式用笔画所在窗格的样式与视图
static void LiveInputInner(WsdCanvas* c, int type, int kind, unsigned pid, int flags, float x, float y, double eventMs) {
	if ((flags & 1) != 0 || (flags & 8) != 0) return; // 橡皮端/掌托不画墨
	if (!c->liveEnabled.load()) return;               // 橡皮工具等不落墨场景
	double arrival = NowMs() - c->inT0;
	if (type == 3) {
		if (c->liveActive && c->livePtrId == (int)pid) {
			c->liveActive = false;
			c->liveFinished = true;
		}
		return;
	}
	int paneMode = 0;
	{
		std::lock_guard<std::mutex> lk(c->mtx);
		paneMode = c->paneCount > 0 ? 1 : 0;
	}
	if (!paneMode && !c->liveStyleSet) return;
	float px = 0, py = 0;
	float col[4] = { c->liveColor[0], c->liveColor[1], c->liveColor[2], c->liveColor[3] };
	float rad = c->liveRadius;
	if (paneMode) {
		int pane = -1;
		{
			std::lock_guard<std::mutex> lk(c->mtx);
			if (type == 0) {
				pane = PaneAtLocked(c, x, y);
				if (pane < 0) return;
				c->livePane = pane;
			} else {
				pane = c->livePane;
				if (pane < 0 || pane >= c->paneCount) return;
			}
			WsdPane& p = c->panes[pane];
			if (!p.liveStyleSet) return;
			if (!PaneClientToPage(p, x, y, &px, &py)) return;
			std::memcpy(col, p.liveColor, sizeof(col));
			rad = p.liveRadius;
		}
	} else {
		if (!ClientToPage(c, x, y, &px, &py)) return;
	}
	if (type == 0) {
		if (c->liveActive) return; // 已有活动指针，忽略第二指
		c->liveActive = true;
		c->liveFinished = false;
		c->livePtrId = (int)pid;
		c->liveKind = kind;
		c->liveLastPageX = px; c->liveLastPageY = py;
		std::lock_guard<std::mutex> lk(c->liveMtx);
		int oldCount = (int)(c->live.size() / kInkFloats);
		WsdLiveMark(c, 0, oldCount, c->live.data(), 0, nullptr, false);
		c->live.clear();
		c->liveHasSeg = false;
		PushLiveInstance(c, px, py, px, py, col, rad); // 单点圆点
		if (c->livePendingArrMs == 0) { c->livePendingArrMs = arrival; c->livePendingSampleMs = eventMs; }
	} else if (type == 1) {
		if (!c->liveActive || c->livePtrId != (int)pid) return;
		double dx = (double)px - c->liveLastPageX;
		double dy = (double)py - c->liveLastPageY;
		if (dx * dx + dy * dy < 0.01) return;
		std::lock_guard<std::mutex> lk(c->liveMtx);
		PushLiveInstance(c, c->liveLastPageX, c->liveLastPageY, px, py, col, rad);
		c->liveLastPageX = px; c->liveLastPageY = py;
		if (c->livePendingArrMs == 0) { c->livePendingArrMs = arrival; c->livePendingSampleMs = eventMs; }
	} else if (type == 2) {
		if (!c->liveActive || c->livePtrId != (int)pid) return;
		// 收笔帧可能带最后一小段位移（最后一次 UPDATE 之后的移动），补上避免笔尾截断
		double dx = (double)px - c->liveLastPageX;
		double dy = (double)py - c->liveLastPageY;
		if (dx * dx + dy * dy >= 0.01) {
			std::lock_guard<std::mutex> lk(c->liveMtx);
			PushLiveInstance(c, c->liveLastPageX, c->liveLastPageY, px, py, col, rad);
			c->liveLastPageX = px; c->liveLastPageY = py;
		}
		c->liveActive = false;
		c->liveFinished = true;
	}
}

static void LiveInput(WsdCanvas* c, int type, int kind, unsigned pid, int flags, float x, float y, double eventMs) {
	LiveInputInner(c, type, kind, pid, flags, x, y, eventMs);
	LogLiveInput(c, type, kind, pid);
	WsdWake(c);
}

// ---- 两指手势：平移 / 缩放（直接改原生 view，托管侧通过 wsd_get_view / wsd_view_version 同步）----
static WsdCanvas::TouchPt* FindTouch(WsdCanvas* c, unsigned pid) {
	for (int i = 0; i < 8; i++) {
		if (c->touches[i].down && c->touches[i].id == pid) return &c->touches[i];
	}
	return nullptr;
}

static WsdCanvas::TouchPt* AllocTouch(WsdCanvas* c) {
	for (int i = 0; i < 8; i++) {
		if (!c->touches[i].down) {
			c->touches[i] = WsdCanvas::TouchPt();
			return &c->touches[i];
		}
	}
	return nullptr;
}

// 第二指落下：第一指正在画的实时笔画作废（撤掉已画的点，不留墨点）
static void CancelLiveForGesture(WsdCanvas* c) {
	{
		std::lock_guard<std::mutex> lk(c->liveMtx);
		if (!c->live.empty()) {
			int oldCount = (int)(c->live.size() / kInkFloats);
			WsdLiveMark(c, 0, oldCount, c->live.data(), 0, nullptr, false);
			c->live.clear();
			c->liveHasSeg = false;
			c->liveVersion++;
			c->livePendingArrMs = 0;
			c->livePendingSampleMs = 0;
			c->stTouchCancels++;
		}
	}
	c->liveActive = false;
	c->liveFinished = false;
	WsdWake(c);
}

// 以客户区中心 c0 缩放 k 倍并平移 (panX, panY)：p' = k*(p - c0) + c0 + pan
static void ApplyViewGesture(WsdCanvas* c, float c0x, float c0y, float k, float panX, float panY) {
	std::lock_guard<std::mutex> lk(c->mtx);
	float o[6];
	std::memcpy(o, c->view, sizeof(o));
	float sOld = std::sqrt(o[0] * o[0] + o[2] * o[2]);
	if (sOld < 1e-6f) return;
	float sNew = sOld * k;
	if (sNew < c->viewMinScale) k = c->viewMinScale / sOld;
	else if (sNew > c->viewMaxScale) k = c->viewMaxScale / sOld;
	c->view[0] = k * o[0];
	c->view[1] = k * o[1];
	c->view[2] = k * o[2];
	c->view[3] = k * o[3];
	c->view[4] = k * (o[4] - c0x) + c0x + panX;
	c->view[5] = k * (o[5] - c0y) + c0y + panY;
	WsdWake(c);
}

static void GestureInputPane(WsdCanvas* c, int type, int kind, unsigned pid, float x, float y);

static void GestureInput(WsdCanvas* c, int type, int kind, unsigned pid, float x, float y) {
	if (c->paneCount > 0) { GestureInputPane(c, type, kind, pid, x, y); return; }
	if (kind != 1) return; // 手势仅由触摸触发
	if (c->liveActive && c->liveKind == 2) return; // 笔正在写：忽略触摸（防笔+掌误触）
	if (type == 2 || type == 3) {
		// 抬起 / 取消：释放接触点；若抬起的是手势中的任意一指，手势立即结束（剩下的余指不再落墨）
		WsdCanvas::TouchPt* tp = FindTouch(c, pid);
		if (tp) {
			tp->down = false;
			if (c->activeTouches > 0) c->activeTouches--;
		}
		if (c->gestureActive && (pid == c->gId1 || pid == c->gId2)) {
			c->gestureActive = false;
			c->stGestureActive = 0;
		}
		return;
	}
	if (type == 0) {
		if (FindTouch(c, pid)) return;
		WsdCanvas::TouchPt* tp = AllocTouch(c);
		if (!tp) return;
		tp->id = pid; tp->down = true; tp->x = x; tp->y = y;
		c->activeTouches++;
		if (c->activeTouches == 2 && !c->gestureActive) {
			if (c->liveActive && c->liveKind == 1) CancelLiveForGesture(c);
			unsigned id1 = 0, id2 = 0;
			for (int i = 0; i < 8; i++) {
				if (!c->touches[i].down) continue;
				if (!id1) id1 = c->touches[i].id;
				else if (!id2) id2 = c->touches[i].id;
			}
			WsdCanvas::TouchPt* a = id1 ? FindTouch(c, id1) : nullptr;
			WsdCanvas::TouchPt* b = id2 ? FindTouch(c, id2) : nullptr;
			if (a && b) {
				c->gestureActive = true;
				c->gId1 = id1; c->gId2 = id2;
				c->gPrevCx = (a->x + b->x) * 0.5f;
				c->gPrevCy = (a->y + b->y) * 0.5f;
				c->gPrevDist = std::sqrt((b->x - a->x) * (b->x - a->x) + (b->y - a->y) * (b->y - a->y));
				if (c->gPrevDist < 4.0f) c->gPrevDist = 4.0f;
				c->stGestures++;
				c->stGestureActive = 1;
				c->gestureLastScale = 1.0f;
				c->gestureLastPanX = 0.0f;
				c->gestureLastPanY = 0.0f;
			}
		}
		return;
	}
	// type == 1 move
	WsdCanvas::TouchPt* tp = FindTouch(c, pid);
	if (!tp) return;
	tp->x = x; tp->y = y;
	if (!c->gestureActive || (pid != c->gId1 && pid != c->gId2)) return;
	WsdCanvas::TouchPt* a = FindTouch(c, c->gId1);
	WsdCanvas::TouchPt* b = FindTouch(c, c->gId2);
	if (!a || !b) return;
	float cx = (a->x + b->x) * 0.5f, cy = (a->y + b->y) * 0.5f;
	float dx = b->x - a->x, dy = b->y - a->y;
	float dist = std::sqrt(dx * dx + dy * dy);
	float k = dist / c->gPrevDist;
	float panX = cx - c->gPrevCx, panY = cy - c->gPrevCy;
	float c0x = c->gPrevCx, c0y = c->gPrevCy;
	c->gPrevCx = cx; c->gPrevCy = cy;
	if (dist > 4.0f) c->gPrevDist = dist;
	ApplyViewGesture(c, c0x, c0y, k, panX, panY);
	c->viewVersion++;
	c->gestureLastScale = k;
	c->gestureLastPanX = panX;
	c->gestureLastPanY = panY;
}

// 多窗格模式两指手势：作用于两指所在的同一窗格（坐标换算为窗格本地像素）；两指分属不同窗格不启动手势
static void GestureInputPane(WsdCanvas* c, int type, int kind, unsigned pid, float x, float y) {
	if (kind != 1) return;
	if (c->liveActive && c->liveKind == 2) return;
	if (type == 2 || type == 3) {
		WsdCanvas::TouchPt* tp = FindTouch(c, pid);
		if (tp) {
			tp->down = false;
			if (c->activeTouches > 0) c->activeTouches--;
		}
		if (c->gestureActive && (pid == c->gId1 || pid == c->gId2)) {
			c->gestureActive = false;
			c->stGestureActive = 0;
		}
		return;
	}
	if (type == 0) {
		if (FindTouch(c, pid)) return;
		int pane = -1;
		{
			std::lock_guard<std::mutex> lk(c->mtx);
			pane = PaneAtLocked(c, x, y);
		}
		WsdCanvas::TouchPt* tp = AllocTouch(c);
		if (!tp) return;
		tp->id = pid; tp->down = true; tp->x = x; tp->y = y; tp->pane = pane;
		c->activeTouches++;
		if (c->activeTouches == 2 && !c->gestureActive) {
			if (c->liveActive && c->liveKind == 1) CancelLiveForGesture(c);
			unsigned id1 = 0, id2 = 0;
			for (int i = 0; i < 8; i++) {
				if (!c->touches[i].down) continue;
				if (!id1) id1 = c->touches[i].id;
				else if (!id2) id2 = c->touches[i].id;
			}
			WsdCanvas::TouchPt* a = id1 ? FindTouch(c, id1) : nullptr;
			WsdCanvas::TouchPt* b = id2 ? FindTouch(c, id2) : nullptr;
			int px0 = 0, py0 = 0;
			if (a && b && a->pane >= 0 && a->pane == b->pane) {
				std::lock_guard<std::mutex> lk(c->mtx);
				if (a->pane < c->paneCount) { px0 = c->panes[a->pane].x; py0 = c->panes[a->pane].y; }
			} else {
				return;
			}
			if (a && b && a->pane >= 0 && a->pane == b->pane) {
				c->gestureActive = true;
				c->gId1 = id1; c->gId2 = id2; c->gPane = a->pane;
				float ax = a->x - (float)px0, ay = a->y - (float)py0;
				float bx = b->x - (float)px0, by = b->y - (float)py0;
				c->gPrevCx = (ax + bx) * 0.5f;
				c->gPrevCy = (ay + by) * 0.5f;
				c->gPrevDist = std::sqrt((bx - ax) * (bx - ax) + (by - ay) * (by - ay));
				if (c->gPrevDist < 4.0f) c->gPrevDist = 4.0f;
				c->stGestures++;
				c->stGestureActive = 1;
				c->gestureLastScale = 1.0f;
				c->gestureLastPanX = 0.0f;
				c->gestureLastPanY = 0.0f;
			}
		}
		return;
	}
	// type == 1 move
	WsdCanvas::TouchPt* tp = FindTouch(c, pid);
	if (!tp) return;
	tp->x = x; tp->y = y;
	if (!c->gestureActive || (pid != c->gId1 && pid != c->gId2)) return;
	WsdCanvas::TouchPt* a = FindTouch(c, c->gId1);
	WsdCanvas::TouchPt* b = FindTouch(c, c->gId2);
	if (!a || !b) return;
	std::lock_guard<std::mutex> lk(c->mtx);
	if (c->gPane < 0 || c->gPane >= c->paneCount) { c->gestureActive = false; c->stGestureActive = 0; return; }
	WsdPane& p = c->panes[c->gPane];
	float ax = a->x - (float)p.x, ay = a->y - (float)p.y;
	float bx = b->x - (float)p.x, by = b->y - (float)p.y;
	float cx = (ax + bx) * 0.5f, cy = (ay + by) * 0.5f;
	float dx = bx - ax, dy = by - ay;
	float dist = std::sqrt(dx * dx + dy * dy);
	float k = dist / c->gPrevDist;
	float panX = cx - c->gPrevCx, panY = cy - c->gPrevCy;
	float c0x = c->gPrevCx, c0y = c->gPrevCy;
	c->gPrevCx = cx; c->gPrevCy = cy;
	if (dist > 4.0f) c->gPrevDist = dist;
	ApplyPaneGesture(p, c0x, c0y, k, panX, panY);
	c->viewVersion++;
	c->gestureLastScale = k;
	c->gestureLastPanX = panX;
	c->gestureLastPanY = panY;
}

static bool AnyPenPointerActive(WsdCanvas* c) {
	for (int i = 0; i < c->ptrCount; i++) {
		if (c->ptrs[i].active && c->ptrs[i].kind == 2) return true;
	}
	return false;
}

static int CountActivePointers(WsdCanvas* c) {
	int n = 0;
	for (int i = 0; i < c->ptrCount; i++) {
		if (c->ptrs[i].active) n++;
	}
	return n;
}

// WM_POINTERDOWN / UPDATE / UP：取历史帧（含真实采样时间与压感），客户区物理像素坐标
static void HandlePointerMessage(WsdCanvas* c, UINT msg, WPARAM w) {
	UINT32 pid = GET_POINTERID_WPARAM(w);
	POINTER_INFO cur;
	if (!GetPointerInfo(pid, &cur)) return;
	int kind = (cur.pointerType == PT_PEN) ? 2 : (cur.pointerType == PT_TOUCH ? 1 : 0);
	if (kind == 0) return; // 鼠标走经典消息

	if (kind == 1 && AnyPenPointerActive(c)) return; // 笔书写中忽略触摸（防掌托/手指误触）
	POINTER_PEN_INFO penArr[64];
	POINTER_TOUCH_INFO touchArr[64];
	POINTER_INFO infoArr[1];
	UINT32 hc = 1;
	int src = 0;
	if (kind == 2) {
		UINT32 n = 64;
		if (GetPointerPenInfoHistory(pid, &n, penArr) && n > 0 && n <= 64) { hc = n; src = 1; }
	} else {
		UINT32 n = 64;
		if (GetPointerTouchInfoHistory(pid, &n, touchArr) && n > 0 && n <= 64) { hc = n; src = 2; }
	}
	if (src == 0) { infoArr[0] = cur; hc = 1; }

	WsdPtrState* st = FindPtr(c, pid);
	unsigned lastFrame = st ? st->lastFrame : 0;
	float navLastX = st ? st->lastX : 0.0f;
	float navLastY = st ? st->lastY : 0.0f;
	bool navActive = st && st->active;
	bool firstEmitted = false;
	// 注意：系统返回的历史帧数组是“最新在前”（下标 0 = 当前帧，末尾 = 最旧帧），必须倒序遍历还原时间顺序
	for (int ii = (int)hc - 1; ii >= 0; ii--) {
		UINT32 i = (UINT32)ii;
		bool isNewest = (i == 0);
		const POINTER_INFO* pi = nullptr;
		float pressure = 0.5f;
		float cw = 0, ch = 0;
		int flags = 0;
		if (src == 1) {
			pi = &penArr[i].pointerInfo;
			pressure = (penArr[i].penMask & PEN_MASK_PRESSURE) ? penArr[i].pressure / 1024.0f : 0.5f;
			if (penArr[i].penFlags & (PEN_FLAG_ERASER | PEN_FLAG_INVERTED)) flags |= 1;
		} else if (src == 2) {
			pi = &touchArr[i].pointerInfo;
			pressure = (touchArr[i].touchMask & TOUCH_MASK_PRESSURE) ? touchArr[i].pressure / 1024.0f : 0.5f;
			cw = (float)(touchArr[i].rcContact.right - touchArr[i].rcContact.left);
			ch = (float)(touchArr[i].rcContact.bottom - touchArr[i].rcContact.top);
		} else {
			pi = &infoArr[0];
		}
		if (pi->frameId != 0 && pi->frameId <= lastFrame) continue;
		unsigned pf = (unsigned)pi->pointerFlags;
		if (msg == WM_POINTERUPDATE && !(pf & POINTER_FLAG_INCONTACT)) {
			if (c->hoverRadius > 0) {
				POINT hp = pi->ptPixelLocation;
				ScreenToClient(c->hwnd, &hp);
				std::lock_guard<std::mutex> lk(c->mtx);
				int pi2 = -1;
				if (c->paneCount > 0) pi2 = PaneAtLocked(c, (float)hp.x, (float)hp.y);
				c->hoverX = (float)hp.x; c->hoverY = (float)hp.y;
				c->hoverPane = pi2; c->hoverOn = true;
			}
			continue;
		}
		if (pf & POINTER_FLAG_CANCELED) flags |= 2;
		if (pf & POINTER_FLAG_INCONTACT) flags |= 4;
		int type = 1;
		if (msg == WM_POINTERDOWN && !firstEmitted) type = 0;
		if (msg == WM_POINTERUP && isNewest) type = 2;
		POINT pt = pi->ptPixelLocation;
		ScreenToClient(c->hwnd, &pt);
		double t = pi->PerformanceCount ? (QpcToMs((long long)pi->PerformanceCount) - c->inT0) : (NowMs() - c->inT0);
		bool palm = kind == 1 && c->palmThresholdPx > 0 && (cw >= c->palmThresholdPx || ch >= c->palmThresholdPx);
		if (palm) flags |= 8;
		if (c->navigationMode && type == 1 && navActive && CountActivePointers(c) <= 1) {
			// 历史帧可能一次返回多个点：逐点推进上一坐标，不能每点都从同一旧位置计算位移。
			ApplyViewGesture(c, 0.0f, 0.0f, 1.0f, (float)pt.x - navLastX, (float)pt.y - navLastY);
			c->viewVersion++;
		}
		navLastX = (float)pt.x;
		navLastY = (float)pt.y;
		if (type == 0) navActive = true;
		if (type == 2 || type == 3) navActive = false;
		PushInput(c, type, kind, (unsigned)pid, flags, (float)pt.x, (float)pt.y, pressure, t, isNewest ? 0 : 1, (unsigned)pi->frameId, cw, ch);
		if (!palm) {
			LiveInput(c, type, kind, (unsigned)pid, flags, (float)pt.x, (float)pt.y, t);
			GestureInput(c, type, kind, (unsigned)pid, (float)pt.x, (float)pt.y);
		}
		firstEmitted = true;
		if (st) st->lastFrame = pi->frameId;
		if (isNewest && st) { st->lastX = (float)pt.x; st->lastY = (float)pt.y; }
	}
	if (st) {
		if (msg == WM_POINTERDOWN) st->active = true;
		if (msg == WM_POINTERUP) { st->active = false; st->lastFrame = 0; }
	}
}

static void HandlePointerCancel(WsdCanvas* c, WPARAM w) {
	UINT32 pid = GET_POINTERID_WPARAM(w);
	for (int i = 0; i < c->ptrCount; i++) {
		WsdPtrState& st = c->ptrs[i];
		if (st.id == (unsigned)pid && st.active) {
			PushInput(c, 3, st.kind, (unsigned)pid, 2, st.lastX, st.lastY, 0.5f, NowMs() - c->inT0, 0, 0, 0, 0);
			LiveInput(c, 3, st.kind, (unsigned)pid, 2, st.lastX, st.lastY, NowMs() - c->inT0);
			GestureInput(c, 3, st.kind, (unsigned)pid, st.lastX, st.lastY);
			st.active = false;
			st.lastFrame = 0;
		}
	}
}

static void PushMouse(WsdCanvas* c, int type, float x, float y) {
	c->mouseLastX = x; c->mouseLastY = y;
	double t = NowMs() - c->inT0;
	int mflags = (type == 3) ? 2 : ((type == 2) ? 0 : 4);
	PushInput(c, type, 0, 0, mflags, x, y, 0.5f, t, 0, 0, 0, 0);
	LiveInput(c, type, 0, 0, (type == 3) ? 2 : 4, x, y, t);
}

static LRESULT CALLBACK WsdChildProcInner(HWND h, UINT m, WPARAM w, LPARAM l) {
	WsdCanvas* cv = (WsdCanvas*)GetWindowLongPtrW(h, GWLP_USERDATA);
	if (m == WM_SIZE) {
		if (cv) {
			cv->pendingW = LOWORD(l);
			cv->pendingH = HIWORD(l);
		}
		return 0;
	}
	if (m == WM_ERASEBKGND) return 1;
	if (m == WM_SETCURSOR) {
		if (cv && LOWORD(l) == HTCLIENT) {
			if (cv->navigationMode) {
				SetCursor(LoadCursorA(nullptr, IDC_HAND));
				return TRUE;
			}
			if (cv->crosshair) {
				SetCursor(LoadCursorA(nullptr, IDC_CROSS));
				return TRUE;
			}
		}
	}
	if (cv) {
		switch (m) {
		case WM_POINTERDOWN:
		case WM_POINTERUPDATE:
		case WM_POINTERUP:
			HandlePointerMessage(cv, m, w);
			return 0;
		case WM_POINTERCAPTURECHANGED:
			HandlePointerCancel(cv, w);
			return 0;
		case WM_MOUSEWHEEL: {
			// 原生滚轮缩放（以光标为锚点）；托管侧通过 viewVersion 读回
			short delta = GET_WHEEL_DELTA_WPARAM(w);
			POINT wp = { GET_X_LPARAM(l), GET_Y_LPARAM(l) };
			ScreenToClient(h, &wp);
			float k = std::pow(1.15f, (float)delta / 120.0f);
			if (cv->paneCount > 0) {
				std::lock_guard<std::mutex> lk(cv->mtx);
				int pidx = PaneAtLocked(cv, (float)wp.x, (float)wp.y);
				if (pidx >= 0) {
					WsdPane& pn = cv->panes[pidx];
					ApplyPaneGesture(pn, (float)wp.x - (float)pn.x, (float)wp.y - (float)pn.y, k, 0.0f, 0.0f);
					cv->viewVersion++;
				}
			} else {
				ApplyViewGesture(cv, (float)wp.x, (float)wp.y, k, 0.0f, 0.0f);
				cv->viewVersion++;
			}
			return 0;
		}
		case WM_LBUTTONDOWN:
			if (CountActivePointers(cv) > 0) return 0; // 笔/触摸活跃时忽略鼠标提升消息
			SetCapture(h);
			cv->mouseDown = true;
			PushMouse(cv, 0, (float)GET_X_LPARAM(l), (float)GET_Y_LPARAM(l));
			return 0;
		case WM_MOUSEMOVE: {
			float mx = (float)GET_X_LPARAM(l), my = (float)GET_Y_LPARAM(l);
			if (cv->navigationMode && cv->mouseDown) {
				ApplyViewGesture(cv, 0.0f, 0.0f, 1.0f, mx - cv->mouseLastX, my - cv->mouseLastY);
				cv->viewVersion++;
			}
			if (cv->hoverRadius > 0) {
				int hp = -1;
				{
					std::lock_guard<std::mutex> lk(cv->mtx);
					if (cv->paneCount > 0) hp = PaneAtLocked(cv, mx, my);
					cv->hoverX = mx; cv->hoverY = my; cv->hoverPane = hp; cv->hoverOn = true;
				}
				TRACKMOUSEEVENT tme = {};
				tme.cbSize = sizeof(tme);
				tme.dwFlags = TME_LEAVE;
				tme.hwndTrack = h;
				TrackMouseEvent(&tme);
			}
			if (cv->mouseDown) PushMouse(cv, 1, mx, my);
			return 0;
		}
		case WM_MOUSELEAVE:
			{
				std::lock_guard<std::mutex> lk(cv->mtx);
				cv->hoverOn = false;
			}
			return 0;
		case WM_LBUTTONUP:
			if (cv->mouseDown) {
				cv->mouseDown = false;
				PushMouse(cv, 2, (float)GET_X_LPARAM(l), (float)GET_Y_LPARAM(l));
				ReleaseCapture();
			}
			return 0;
		case WM_CAPTURECHANGED:
			if (cv->mouseDown) {
				cv->mouseDown = false;
				PushMouse(cv, 3, cv->mouseLastX, cv->mouseLastY);
			}
			return 0;
		}
	}
	return DefWindowProcW(h, m, w, l);
}

// 窗口过程包装：任何原生输入/滚轮/悬停消息处理完都唤醒一次，让悬停环、原生手势视图等改动立即出帧。
static LRESULT CALLBACK WsdChildProc(HWND h, UINT m, WPARAM w, LPARAM l) {
	LRESULT r = WsdChildProcInner(h, m, w, l);
	WsdCanvas* c = FromHandle((void*)h);
	if (c) {
		WsdWake(c);
		// 输入消息处理完立刻让托管层排空队列（仍在本机 UI 线程），不必等到下一帧 CompositionTarget。
		if (c->inputCallback && (m == WM_POINTERDOWN || m == WM_POINTERUPDATE || m == WM_POINTERUP
			|| m == WM_POINTERCAPTURECHANGED || m == WM_LBUTTONDOWN || m == WM_MOUSEMOVE
			|| m == WM_LBUTTONUP || m == WM_CAPTURECHANGED)) {
			c->inputCallback(c->inputUser);
		}
	}
	return r;
}
