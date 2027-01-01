// WSDraw 对外 C ABI：单页与多窗格导出函数；签名冻结，改接口需同步托管封装与自检
// 维护人：引擎接口（功能侧）
// ---------------------------------------------------------------- C ABI
extern "C" {

__declspec(dllexport) const char* __stdcall wsd_engine_name() { return "WSDraw"; }
__declspec(dllexport) unsigned __stdcall wsd_last_error() { return g_lastErr; }
__declspec(dllexport) const char* __stdcall wsd_engine_version() { return "0.2.0-dev"; }

// 检测是否有可用硬件适配器（非 Microsoft Basic Render Driver）
__declspec(dllexport) int __stdcall wsd_available() {
	ComPtr<IDXGIFactory2> f;
	if (FAILED(CreateDXGIFactory1(IID_PPV_ARGS(&f)))) return 0;
	for (UINT i = 0;; i++) {
		ComPtr<IDXGIAdapter1> a;
		if (f->EnumAdapters1(i, &a) == DXGI_ERROR_NOT_FOUND) break;
		DXGI_ADAPTER_DESC1 d; a->GetDesc1(&d);
		if (d.VendorId != 0x1414) return 1;
	}
	return 0;
}

__declspec(dllexport) void* __stdcall wsd_create(HWND parent, int x, int y, int w, int h) {
	static bool reg = false;
	HINSTANCE inst = GetModuleHandleW(nullptr);
	if (!reg) {
		WNDCLASSW wc = {};
		wc.lpfnWndProc = WsdChildProc;
		wc.hInstance = inst;
		wc.lpszClassName = kWsdWndClass;
		wc.hCursor = LoadCursor(nullptr, IDC_ARROW);
		RegisterClassW(&wc);
		reg = true;
	}
	WsdCanvas* c = new WsdCanvas();
	c->inRing.assign((size_t)kInCap * kInStride, 0.0f);
	c->inT0 = NowMs();
	c->pendingW = w; c->pendingH = h;
	c->hwnd = CreateWindowExW(0, kWsdWndClass, L"", WS_CHILD | WS_VISIBLE | WS_CLIPCHILDREN | WS_CLIPSIBLINGS,
		x, y, w, h, parent, nullptr, inst, nullptr);
	if (!c->hwnd) { g_lastErr = (unsigned)GetLastError(); delete c; return nullptr; }
	SetWindowLongPtrW(c->hwnd, GWLP_USERDATA, (LONG_PTR)c);
	g_last = c;
	return (void*)c->hwnd;
}

__declspec(dllexport) int __stdcall wsd_start(void* handle) {
	WsdCanvas* c = FromHandle(handle);
	if (!c) return 0;
	// 重启渲染线程时沿用窗口当前客户区尺寸（此前会把尺寸退回创建时的 800x600）
	if (c->pendingW.load() <= 0 || c->pendingH.load() <= 0) {
		RECT rc = {};
		if (c->hwnd && GetClientRect(c->hwnd, &rc) && rc.right > rc.left && rc.bottom > rc.top) {
			c->pendingW = rc.right - rc.left;
			c->pendingH = rc.bottom - rc.top;
		}
	}
	c->stop = false; c->ready = false; c->failed = false;
	c->thread = CreateThread(nullptr, 0, RenderThreadProc, c, 0, nullptr);
	return c->thread ? 1 : 0;
}

__declspec(dllexport) void __stdcall wsd_stop(void* handle) {
	WsdCanvas* c = FromHandle(handle);
	if (!c) return;
	c->stop = true;
	if (c->thread) {
		WaitForSingleObject(c->thread, 5000);
		CloseHandle(c->thread);
		c->thread = nullptr;
	}
}

__declspec(dllexport) void __stdcall wsd_destroy(void* handle) {
	WsdCanvas* c = FromHandle(handle);
	if (!c) return;
	wsd_stop(c->hwnd);
	HWND hwnd = c->hwnd;
	if (hwnd) { SetWindowLongPtrW(hwnd, GWLP_USERDATA, 0); DestroyWindow(hwnd); c->hwnd = nullptr; }
	if (g_last == c) g_last = nullptr;
	delete c;
}

// status: 0=初始化中 1=就绪 -1=失败
__declspec(dllexport) int __stdcall wsd_status(void* handle) {
	WsdCanvas* c = FromHandle(handle);
	if (!c) return -1;
	if (c->failed.load()) return -1;
	return c->ready.load() ? 1 : 0;
}

__declspec(dllexport) int __stdcall wsd_set_background(void* handle, const void* bgra, int w, int h) {
	WsdCanvas* c = FromHandle(handle);
	if (!c || !bgra || w <= 0 || h <= 0) return 0;
	std::lock_guard<std::mutex> lk(c->mtx);
	c->bg.resize((size_t)w * (size_t)h);
	std::memcpy(c->bg.data(), bgra, (size_t)w * (size_t)h * 4);
	c->bgW = w; c->bgH = h;
	c->bgDirty = true;
	return 1;
}

// 2D 仿射：页面像素 -> 窗口像素 [m00 m01 m10 m11 tx ty]
__declspec(dllexport) void __stdcall wsd_set_view(void* handle, const float* m6) {
	WsdCanvas* c = FromHandle(handle);
	if (!c || !m6) return;
	std::lock_guard<std::mutex> lk(c->mtx);
	std::memcpy(c->view, m6, 6 * sizeof(float));
	c->viewVersion++;
}

__declspec(dllexport) void __stdcall wsd_set_clear_color(void* handle, unsigned argb) {
	WsdCanvas* c = FromHandle(handle);
	if (!c) return;
	std::lock_guard<std::mutex> lk(c->mtx);
	c->clearArgb = argb;
}

// 已提交墨迹：instances 为 count 个胶囊实例，每实例 10 float：Ax Ay Bx By r0 r1 R G B A（页面坐标，半径页面像素，颜色未预乘 0..1）
__declspec(dllexport) int __stdcall wsd_set_ink(void* handle, const float* instances, int count) {
	WsdCanvas* c = FromHandle(handle);
	if (!c || count < 0) return 0;
	if (count > 0 && !instances) return 0;
	std::lock_guard<std::mutex> lk(c->mtx);
	c->ink.assign(instances, instances + (size_t)count * 10);
	c->inkVersion++;
	c->inkIncremental = false;
	c->inkInstances = count;
	return 1;
}

__declspec(dllexport) int __stdcall wsd_append_ink(void* handle, const float* instances, int count) {
	WsdCanvas* c = FromHandle(handle);
	if (!c || count < 0) return 0;
	if (count == 0) return 1;
	if (!instances) return 0;
	std::lock_guard<std::mutex> lk(c->mtx);
	// 只有渲染线程已追上当前版本且已有内容时，才允许只传尾部；否则保持整层重传
	bool canTail = !c->ink.empty() && c->uploadedVer == c->inkVersion && !c->inkIncremental;
	if (canTail) c->inkIncremental = true;
	c->ink.insert(c->ink.end(), instances, instances + (size_t)count * 10);
	c->inkVersion++;
	c->inkInstances = (int)(c->ink.size() / 10);
	return 1;
}

__declspec(dllexport) void __stdcall wsd_clear_ink(void* handle) {
	WsdCanvas* c = FromHandle(handle);
	if (!c) return;
	std::lock_guard<std::mutex> lk(c->mtx);
	c->ink.clear();
	c->inkVersion++;
	c->inkIncremental = false;
	c->inkInstances = 0;
}

__declspec(dllexport) void __stdcall wsd_set_vsync(void* handle, int on) {
	WsdCanvas* c = FromHandle(handle);
	if (c) c->vsync = on ? 1 : 0;
}

__declspec(dllexport) void __stdcall wsd_reset_stats(void* handle) {
	WsdCanvas* c = FromHandle(handle);
	if (c) c->resetStats = true;
}

__declspec(dllexport) int __stdcall wsd_ink_count(void* handle) {
	WsdCanvas* c = FromHandle(handle);
	return c ? c->inkInstances.load() : 0;
}

__declspec(dllexport) void __stdcall wsd_request_capture(void* handle) {
	WsdCanvas* c = FromHandle(handle);
	if (!c) return;
	std::lock_guard<std::mutex> lk(c->mtx);
	c->capReady = false;
	c->captureReq = true;
}

// 阻塞等待渲染线程回读下一帧；返回 1 成功（out 为 BGRA32，w*h*4 字节）
__declspec(dllexport) int __stdcall wsd_take_capture(void* handle, void* out, int w, int h, int timeoutMs) {
	WsdCanvas* c = FromHandle(handle);
	if (!c || !out || w <= 0 || h <= 0) return 0;
	double start = NowMs();
	while (NowMs() - start < (double)timeoutMs) {
		if (c->capReady.load()) {
			std::lock_guard<std::mutex> lk(c->capMtx);
			if (c->capReady.load() && c->capW == w && c->capH == h) {
				std::memcpy(out, c->capBuf.data(), (size_t)w * h * 4);
				c->capReady = false;
				return 1;
			}
			c->capReady = false;
			return 0;
		}
		Sleep(2);
	}
	return 0;
}

// out[0]=fps out[1]=avgMs out[2]=maxGapMs out[3]=frames out[4]=width out[5]=height out[6]=hardware
// out[7]=inkInstances out[8]=inkVersion out[9]=inkUploadMs
__declspec(dllexport) int __stdcall wsd_stats(void* handle, double* out, int count) {
	WsdCanvas* c = FromHandle(handle);
	if (!c || !out || count < 7) return 0;
	out[0] = c->fps.load(); out[1] = c->avgMs.load(); out[2] = c->maxGapMs.load();
	out[3] = (double)c->frames.load(); out[4] = c->curW.load(); out[5] = c->curH.load();
	out[6] = c->hardware.load();
	if (count >= 10) {
		out[7] = (double)c->inkInstances.load();
		{
			std::lock_guard<std::mutex> lk(c->mtx);
			out[8] = (double)c->inkVersion;
		}
		out[9] = c->inkUploadMs.load();
	}
	return 1;
}

// 取走至多 maxEvents 条输入事件；每条 12 float：[type, kind, pointerId, flags, x, y, pressure, timeMs, history, frameId, contactW, contactH]
// type: 0=down 1=move 2=up 3=cancel；kind: 0=鼠标 1=触摸 2=笔；flags: 1=橡皮端/反向 2=取消 4=接触中
__declspec(dllexport) int __stdcall wsd_poll_input(void* handle, float* out, int maxEvents) {
	WsdCanvas* c = FromHandle(handle);
	if (!c || !out || maxEvents <= 0) return 0;
	std::lock_guard<std::mutex> lk(c->inMtx);
	int n = c->inCount < maxEvents ? c->inCount : maxEvents;
	for (int i = 0; i < n; i++) {
		int idx = (c->inHead + i) % kInCap;
		std::memcpy(out + (size_t)i * kInStride, &c->inRing[(size_t)idx * kInStride], (size_t)kInStride * sizeof(float));
	}
	c->inHead = (c->inHead + n) % kInCap;
	c->inCount -= n;
	return n;
}

__declspec(dllexport) int __stdcall wsd_input_pending(void* handle) {
	WsdCanvas* c = FromHandle(handle);
	if (!c) return 0;
	std::lock_guard<std::mutex> lk(c->inMtx);
	return c->inCount;
}

// 输入统计：0 down,1 move,2 up,3 cancel,4 history,5 mouse,6 touch,7 pen,8 dropped,9 pending
__declspec(dllexport) int __stdcall wsd_input_stats(void* handle, double* out, int count) {
	WsdCanvas* c = FromHandle(handle);
	if (!c || !out || count < 10) return 0;
	out[0] = (double)c->stDown.load();
	out[1] = (double)c->stMove.load();
	out[2] = (double)c->stUp.load();
	out[3] = (double)c->stCancel.load();
	out[4] = (double)c->stHist.load();
	out[5] = (double)c->stMouse.load();
	out[6] = (double)c->stTouch.load();
	out[7] = (double)c->stPen.load();
	out[8] = (double)c->stDropped.load();
	{
		std::lock_guard<std::mutex> lk(c->inMtx);
		out[9] = (double)c->inCount;
	}
	return 1;
}

// 实时层开关：橡皮工具下必须关闭，否则拖动擦除会被实时层画成墨迹；关闭时立即清空残留实时笔迹
__declspec(dllexport) void __stdcall wsd_set_live_enable(void* handle, int on) {
	WsdCanvas* c = FromHandle(handle);
	if (!c) return;
	c->liveEnabled = on ? true : false;
	if (!on) {
		{
			std::lock_guard<std::mutex> lk(c->liveMtx);
			c->live.clear();
			c->liveVersion++;
			c->livePendingArrMs = 0;
			c->livePendingSampleMs = 0;
		}
		c->liveActive = false;
		c->liveFinished = false;
	}
}

// 移动导航模式：单指针拖动直接平移当前视图；批注/橡皮模式关闭。
__declspec(dllexport) void __stdcall wsd_set_navigation_mode(void* handle, int on) {
	WsdCanvas* c = FromHandle(handle);
	if (!c) return;
	c->navigationMode = on ? true : false;
}

// 实时层笔刷：颜色未预乘 0..1，半径单位页面像素；调用后实时层启用
__declspec(dllexport) void __stdcall wsd_set_live_style(void* handle, float r, float g, float b, float a, float radiusPage) {
	WsdCanvas* c = FromHandle(handle);
	if (!c) return;
	std::lock_guard<std::mutex> lk(c->liveMtx);
	c->liveColor[0] = r; c->liveColor[1] = g; c->liveColor[2] = b; c->liveColor[3] = a;
	c->liveRadius = radiusPage;
	c->liveStyleSet = true;
}

// 托管驱动的实时层（软笔变半径）：用给定胶囊实例整体替换实时层，pane>=0 时指定多窗格所属窗格。
// 实例布局与已提交层相同（10 float：Ax Ay Bx By r0 r1 RGBA，页面坐标、未预乘）。
__declspec(dllexport) void __stdcall wsd_live_set_instances(void* handle, int pane, const float* instances, int count) {
	WsdCanvas* c = FromHandle(handle);
	if (!c) return;
	if (count < 0) count = 0;
	{
		std::lock_guard<std::mutex> lk(c->liveMtx);
		if (instances && count > 0) c->live.assign(instances, instances + (size_t)count * 10);
		else c->live.clear();
		c->liveVersion++;
	}
	if (pane >= 0 && pane < kMaxPanes) {
		std::lock_guard<std::mutex> lk(c->mtx);
		c->livePane = pane;
	}
}

// 托管侧提交完工笔迹后清理实时层（下一笔重新开始）
__declspec(dllexport) void __stdcall wsd_live_clear(void* handle) {
	WsdCanvas* c = FromHandle(handle);
	if (!c) return;
	{
		std::lock_guard<std::mutex> lk(c->liveMtx);
		c->live.clear();
		c->liveVersion++;
		c->livePendingArrMs = 0;
		c->livePendingSampleMs = 0;
	}
	c->liveActive = false;
	c->liveFinished = false;
	c->liveLatMax = 0;
	c->liveLatArrMax = 0;
}

// 实时层统计：0 active 1 finished 2 instances 3 version 4 latLastMs(采样→帧) 5 latMaxMs 6 frames 7 styleSet
//             8 latArrLastMs(到达→帧) 9 latArrMaxMs 10 latArrivals(到达时的帧耗时样本数)
__declspec(dllexport) int __stdcall wsd_live_stats(void* handle, double* out, int count) {
	WsdCanvas* c = FromHandle(handle);
	if (!c || !out || count < 8) return 0;
	out[0] = c->liveActive ? 1.0 : 0.0;
	out[1] = c->liveFinished ? 1.0 : 0.0;
	out[4] = c->liveLatLast.load();
	out[5] = c->liveLatMax.load();
	out[6] = (double)c->liveFrames.load();
	out[7] = c->liveStyleSet ? 1.0 : 0.0;
	if (count >= 10) {
		out[8] = c->liveLatArrLast.load();
		out[9] = c->liveLatArrMax.load();
	}
	{
		std::lock_guard<std::mutex> lk(c->liveMtx);
		out[2] = (double)(c->live.size() / 10);
		out[3] = (double)c->liveVersion;
	}
	return 1;
}

__declspec(dllexport) int __stdcall wsd_live_input_trace(void* handle, float* out, int maxEvents) {
	WsdCanvas* c = FromHandle(handle);
	if (!c || !out || maxEvents <= 0) return 0;
	std::lock_guard<std::mutex> lk(c->liveMtx);
	int n = (int)(c->trIn.size() / 6);
	if (n > maxEvents) n = maxEvents;
	std::memcpy(out, c->trIn.data(), (size_t)n * 6 * sizeof(float));
	c->trIn.clear();
	return n;
}

// 取走实时层每帧跟踪样本（4 float/帧：latArr, latSample, frameGap, liveInstances），返回帧样本数
__declspec(dllexport) int __stdcall wsd_live_trace(void* handle, float* out, int maxSamples) {
	WsdCanvas* c = FromHandle(handle);
	if (!c || !out || maxSamples <= 0) return 0;
	std::lock_guard<std::mutex> lk(c->trMtx);
	int n = (int)(c->tr.size() / 4);
	if (n > maxSamples) n = maxSamples;
	std::memcpy(out, c->tr.data(), (size_t)n * 4 * sizeof(float));
	c->tr.clear();
	return n;
}

// 自检专用：绕过系统消息，直接向输入队列 / 实时层 / 手势状态机送一条事件
// （系统合成注入不会保留 penFlags，橡皮端与取消路径只能靠它做确定性验证；正式路径不走这里）
__declspec(dllexport) void __stdcall wsd_sim_event(void* handle, int type, int kind, unsigned pid, int flags, float x, float y, float pressure) {
	WsdCanvas* c = FromHandle(handle);
	if (!c) return;
	double t = NowMs() - c->inT0;
	PushInput(c, type, kind, pid, flags, x, y, pressure, t, 0, 0, 0, 0);
	LiveInput(c, type, kind, pid, flags, x, y, t);
	if (kind == 1 && (flags & 8) == 0) GestureInput(c, type, kind, pid, x, y);
}

// 场景模式（单页集成）：paperQuad/imageQuad 各 24 float（6 顶点 × x,y,u,v，页面坐标）；flags 0 关闭场景模式（回退旧背景路径）
__declspec(dllexport) void __stdcall wsd_set_scene(void* handle, const float* paperQuad, unsigned paperArgb, const float* imageQuad, int flags) {
	WsdCanvas* c = FromHandle(handle);
	if (!c) return;
	std::lock_guard<std::mutex> lk(c->mtx);
	c->sceneFlags = flags;
	c->scenePaperArgb = paperArgb;
	if (flags != 0) {
		c->sceneMode = true;
		if (paperQuad) std::memcpy(c->scenePaper, paperQuad, 24 * sizeof(float));
		if (imageQuad) std::memcpy(c->sceneImage, imageQuad, 24 * sizeof(float));
	} else {
		c->sceneMode = false;
	}
	c->sceneDirty = true;
}

// 读取当前视图矩阵 [m00 m01 m10 m11 tx ty]（原生手势会直接修改它）
__declspec(dllexport) int __stdcall wsd_get_view(void* handle, float* m6) {
	WsdCanvas* c = FromHandle(handle);
	if (!c || !m6) return 0;
	std::lock_guard<std::mutex> lk(c->mtx);
	std::memcpy(m6, c->view, 6 * sizeof(float));
	return 1;
}

__declspec(dllexport) unsigned long long __stdcall wsd_view_version(void* handle) {
	WsdCanvas* c = FromHandle(handle);
	return c ? c->viewVersion.load() : 0;
}

// 手势统计：0 gestures 1 active 2 lastScale 3 lastPanX 4 lastPanY 5 viewVersion 6 touchCancels 7 activeTouches
__declspec(dllexport) int __stdcall wsd_gesture_stats(void* handle, double* out, int count) {
	WsdCanvas* c = FromHandle(handle);
	if (!c || !out || count < 8) return 0;
	out[0] = (double)c->stGestures.load();
	out[1] = c->gestureActive ? 1.0 : 0.0;
	out[2] = (double)c->gestureLastScale;
	out[3] = (double)c->gestureLastPanX;
	out[4] = (double)c->gestureLastPanY;
	out[5] = (double)c->viewVersion.load();
	out[6] = (double)c->stTouchCancels.load();
	out[7] = (double)c->activeTouches;
	return 1;
}

// 子窗口客户区原点在屏幕上的物理像素坐标（供自检注入使用）
__declspec(dllexport) int __stdcall wsd_client_origin(void* handle, int* out2) {
	WsdCanvas* c = FromHandle(handle);
	if (!c || !out2) return 0;
	POINT pt = { 0, 0 };
	if (!ClientToScreen(c->hwnd, &pt)) return 0;
	out2[0] = pt.x; out2[1] = pt.y;
	return 1;
}

// ---------------------------------------------------------------- 多窗格（对比模式）C ABI
// 窗格索引 0..kMaxPanes-1；count=0 回到单页模式
__declspec(dllexport) void __stdcall wsd_set_pane_count(void* handle, int count) {
	WsdCanvas* c = FromHandle(handle);
	if (!c) return;
	std::lock_guard<std::mutex> lk(c->mtx);
	if (count < 0) count = 0;
	if (count > kMaxPanes) count = kMaxPanes;
	for (int i = c->paneCount; i < count; i++) c->panes[i] = WsdPane();
	if (count == 0) c->livePane = -1;
	c->paneCount = count;
}

__declspec(dllexport) void __stdcall wsd_set_divider_color(void* handle, unsigned argb) {
	WsdCanvas* c = FromHandle(handle);
	if (!c) return;
	std::lock_guard<std::mutex> lk(c->mtx);
	c->dividerArgb = argb;
}

__declspec(dllexport) void __stdcall wsd_pane_set_rect(void* handle, int index, int x, int y, int w, int h) {
	WsdCanvas* c = FromHandle(handle);
	if (!c) return;
	std::lock_guard<std::mutex> lk(c->mtx);
	if (index < 0 || index >= c->paneCount || index >= kMaxPanes) return;
	WsdPane& p = c->panes[index];
	p.x = x; p.y = y; p.w = w; p.h = h;
}

__declspec(dllexport) void __stdcall wsd_pane_set_view(void* handle, int index, const float* m6) {
	WsdCanvas* c = FromHandle(handle);
	if (!c || !m6) return;
	std::lock_guard<std::mutex> lk(c->mtx);
	if (index < 0 || index >= c->paneCount || index >= kMaxPanes) return;
	std::memcpy(c->panes[index].view, m6, 6 * sizeof(float));
}

__declspec(dllexport) int __stdcall wsd_pane_get_view(void* handle, int index, float* out6) {
	WsdCanvas* c = FromHandle(handle);
	if (!c || !out6) return 0;
	std::lock_guard<std::mutex> lk(c->mtx);
	if (index < 0 || index >= c->paneCount || index >= kMaxPanes) return 0;
	std::memcpy(out6, c->panes[index].view, 6 * sizeof(float));
	return 1;
}

__declspec(dllexport) void __stdcall wsd_pane_set_backdrop(void* handle, int index, unsigned argb) {
	WsdCanvas* c = FromHandle(handle);
	if (!c) return;
	std::lock_guard<std::mutex> lk(c->mtx);
	if (index < 0 || index >= c->paneCount || index >= kMaxPanes) return;
	c->panes[index].backdropArgb = argb;
}

__declspec(dllexport) void __stdcall wsd_pane_set_scene(void* handle, int index, const float* paperQuad, unsigned paperArgb, const float* imageQuad, int flags) {
	WsdCanvas* c = FromHandle(handle);
	if (!c) return;
	std::lock_guard<std::mutex> lk(c->mtx);
	if (index < 0 || index >= c->paneCount || index >= kMaxPanes) return;
	WsdPane& p = c->panes[index];
	p.sceneFlags = flags;
	p.paperArgb = paperArgb;
	if (paperQuad) std::memcpy(p.paper, paperQuad, 24 * sizeof(float));
	if (imageQuad) std::memcpy(p.image, imageQuad, 24 * sizeof(float));
}

__declspec(dllexport) int __stdcall wsd_pane_set_background(void* handle, int index, const void* bgra, int w, int h) {
	WsdCanvas* c = FromHandle(handle);
	if (!c || !bgra || w <= 0 || h <= 0) return 0;
	std::lock_guard<std::mutex> lk(c->mtx);
	if (index < 0 || index >= c->paneCount || index >= kMaxPanes) return 0;
	WsdPane& p = c->panes[index];
	p.bg.resize((size_t)w * (size_t)h);
	std::memcpy(p.bg.data(), bgra, (size_t)w * (size_t)h * 4);
	p.bgW = w; p.bgH = h;
	p.bgDirty = true;
	return 1;
}

__declspec(dllexport) int __stdcall wsd_pane_set_ink(void* handle, int index, const float* instances, int count) {
	WsdCanvas* c = FromHandle(handle);
	if (!c || count < 0) return 0;
	if (count > 0 && !instances) return 0;
	std::lock_guard<std::mutex> lk(c->mtx);
	if (index < 0 || index >= c->paneCount || index >= kMaxPanes) return 0;
	WsdPane& p = c->panes[index];
	p.ink.assign(instances, instances + (size_t)count * 10);
	p.inkVersion++;
	p.inkIncremental = false;
	return 1;
}

__declspec(dllexport) int __stdcall wsd_pane_append_ink(void* handle, int index, const float* instances, int count) {
	WsdCanvas* c = FromHandle(handle);
	if (!c || count < 0) return 0;
	if (count == 0) return 1;
	if (!instances) return 0;
	std::lock_guard<std::mutex> lk(c->mtx);
	if (index < 0 || index >= c->paneCount || index >= kMaxPanes) return 0;
	WsdPane& p = c->panes[index];
	bool canTail = !p.ink.empty() && p.uploadedVer == p.inkVersion && !p.inkIncremental;
	if (canTail) p.inkIncremental = true;
	p.ink.insert(p.ink.end(), instances, instances + (size_t)count * 10);
	p.inkVersion++;
	return 1;
}

__declspec(dllexport) void __stdcall wsd_pane_clear_ink(void* handle, int index) {
	WsdCanvas* c = FromHandle(handle);
	if (!c) return;
	std::lock_guard<std::mutex> lk(c->mtx);
	if (index < 0 || index >= c->paneCount || index >= kMaxPanes) return;
	WsdPane& p = c->panes[index];
	p.ink.clear();
	p.inkVersion++;
	p.inkIncremental = false;
}

__declspec(dllexport) int __stdcall wsd_pane_ink_count(void* handle, int index) {
	WsdCanvas* c = FromHandle(handle);
	if (!c) return 0;
	std::lock_guard<std::mutex> lk(c->mtx);
	if (index < 0 || index >= c->paneCount || index >= kMaxPanes) return 0;
	return (int)(c->panes[index].ink.size() / 10);
}

__declspec(dllexport) void __stdcall wsd_pane_set_live_style(void* handle, int index, float r, float g, float b, float a, float radiusPage) {
	WsdCanvas* c = FromHandle(handle);
	if (!c) return;
	std::lock_guard<std::mutex> lk(c->mtx);
	if (index < 0 || index >= c->paneCount || index >= kMaxPanes) return;
	WsdPane& p = c->panes[index];
	p.liveColor[0] = r; p.liveColor[1] = g; p.liveColor[2] = b; p.liveColor[3] = a;
	p.liveRadius = radiusPage;
	p.liveStyleSet = true;
}

// 掌托接触尺寸阈值（物理像素；0 关闭判定）
__declspec(dllexport) void __stdcall wsd_set_palm_threshold(void* handle, float px) {
	WsdCanvas* c = FromHandle(handle);
	if (!c) return;
	std::lock_guard<std::mutex> lk(c->mtx);
	c->palmThresholdPx = px > 0 ? px : 0;
}

// 橡皮光标环：pane=-1 单页 / >=0 窗格；radius<=0 隐藏
__declspec(dllexport) void __stdcall wsd_set_eraser_cursor(void* handle, int pane, float x, float y, float radius) {
	WsdCanvas* c = FromHandle(handle);
	if (!c) return;
	std::lock_guard<std::mutex> lk(c->mtx);
	if (radius <= 0.5f) {
		c->erCursorPane = -2;
		c->erCursorR = 0;
		return;
	}
	c->erCursorPane = pane;
	c->erCursorX = x; c->erCursorY = y; c->erCursorR = radius;
}

// 橡皮悬停环半径（物理像素；<=0 关闭）。开启后原生在鼠标移动/笔悬停时自动跟随绘制圆环
__declspec(dllexport) void __stdcall wsd_set_eraser_hover(void* handle, float radiusPx) {
	WsdCanvas* c = FromHandle(handle);
	if (!c) return;
	std::lock_guard<std::mutex> lk(c->mtx);
	c->hoverRadius = radiusPx > 0 ? radiusPx : 0;
	if (c->hoverRadius <= 0) c->hoverOn = false;
}

// 自检专用：模拟显卡驱动重置/设备丢失，渲染线程将退出并置失败态，托管侧应回退到托管墨迹层
__declspec(dllexport) void __stdcall wsd_simulate_device_lost(void* handle) {
	WsdCanvas* c = FromHandle(handle);
	if (c) c->simLost = true;
}

__declspec(dllexport) int __stdcall wsd_device_lost(void* handle) {
	WsdCanvas* c = FromHandle(handle);
	return (c && c->deviceLost.load()) ? 1 : 0;
}

// 场景状态 out[0..4]=请求侧 sceneMode/sceneFlags/paperArgb/bgW/bgH；out[5..8]=渲染线程实际生效 mode/flags/bgW/bgH
__declspec(dllexport) int __stdcall wsd_scene_state(void* handle, double* out, int count) {
	WsdCanvas* c = FromHandle(handle);
	if (!c || !out || count < 5) return 0;
	{
		std::lock_guard<std::mutex> lk(c->mtx);
		out[0] = c->sceneMode ? 1.0 : 0.0;
		out[1] = (double)c->sceneFlags;
		out[2] = (double)c->scenePaperArgb;
		out[3] = (double)c->bgW;
		out[4] = (double)c->bgH;
	}
	if (count >= 9) {
		out[5] = (double)c->renderedSceneMode.load();
		out[6] = (double)c->renderedSceneFlags.load();
		out[7] = (double)c->renderedBgW.load();
		out[8] = (double)c->renderedBgH.load();
	}
	return 1;
}

__declspec(dllexport) void __stdcall wsd_set_crosshair(void* handle, int on) {
	WsdCanvas* c = FromHandle(handle);
	if (!c) return;
	c->crosshair = on != 0;
}

// 离屏渲染：按视图把纸面/图片/墨迹渲染到 w×h 白底位图并回读（BGRA32）
// flags: 1=画纸面(paperArgb+paperQuad) 2=画图片(imageQuad+bgBgra)
__declspec(dllexport) int __stdcall wsd_render_offscreen(void* handle, int w, int h, const float* view6, int flags, unsigned paperArgb,
	const float* paperQuad, const float* imageQuad, const void* bgBgra, int bgW, int bgH,
	const float* inkInst, int inkCount, void* outBgra, int timeoutMs) {
	WsdCanvas* c = FromHandle(handle);
	if (!c || !outBgra || w <= 0 || h <= 0 || !view6) return 0;
	if ((long long)w * h > 24000000LL) return 0;
	if (inkCount < 0) inkCount = 0;
	{
		std::lock_guard<std::mutex> lk(c->offMtx);
		c->offDone = false;
		c->offW = w; c->offH = h; c->offFlags = flags; c->offPaperArgb = paperArgb;
		std::memcpy(c->offView, view6, 6 * sizeof(float));
		if (paperQuad) std::memcpy(c->offPaper, paperQuad, 24 * sizeof(float));
		if (imageQuad) std::memcpy(c->offImage, imageQuad, 24 * sizeof(float));
		c->offBgW = bgW; c->offBgH = bgH;
		if ((flags & 2) && bgBgra && bgW > 0 && bgH > 0) {
			c->offBg.resize((size_t)bgW * bgH);
			std::memcpy(c->offBg.data(), bgBgra, (size_t)bgW * bgH * 4);
		} else {
			c->offBg.clear();
			c->offBgW = c->offBgH = 0;
		}
		c->offInkCount = inkCount;
		if (inkInst && inkCount > 0) {
			c->offInk.assign(inkInst, inkInst + (size_t)inkCount * 10);
		} else {
			c->offInk.clear();
			c->offInkCount = 0;
		}
		c->offReq = true;
	}
	double start = NowMs();
	while (!c->offDone.load()) {
		if (NowMs() - start > (double)timeoutMs) {
			std::lock_guard<std::mutex> lk(c->offMtx);
			c->offReq = false;
			return 0;
		}
		Sleep(2);
	}
	std::lock_guard<std::mutex> lk(c->offMtx);
	if ((int)c->offOut.size() != w * h * 4) return 0;
	std::memcpy(outBgra, c->offOut.data(), c->offOut.size());
	c->offOut.clear();
	return 1;
}

} // extern "C"
