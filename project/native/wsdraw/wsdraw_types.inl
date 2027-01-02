// WSDraw 类型与公共结构（共享定义，勿随意改动字段布局）
// 原生输入：每事件 12 个 float 的环形队列容量（事件数）
static const int kInStride = 12;
static const int kInCap = 8192;
// 墨迹实例步长：14 float = A(x,y) B(x,y) r0 r1 RGBA + 起点切分法线(x,y) 终点切分法线(x,y)
// （法线为页面空间单位向量；零向量表示该端为笔画端点/圆点，不做半平面切分）
static const int kInkFloats = 14;

struct WsdPtrState {
	unsigned id = 0;
	int kind = 0;          // 1 触摸 2 笔
	unsigned lastFrame = 0;
	bool active = false;
	float lastX = 0, lastY = 0;
};

// 多窗格（对比模式）：一个 DX 子窗口承载 2–9 个独立视图，每窗格自带视图矩阵、场景、墨迹与实时笔刷样式
static const int kMaxPanes = 9;
struct WsdPane {
	int x = 0, y = 0, w = 0, h = 0;            // 客户区像素矩形
	float view[6] = { 1.f, 0.f, 0.f, 1.f, 0.f, 0.f };
	unsigned backdropArgb = 0xFF1B2030u;
	int sceneFlags = 0;
	unsigned paperArgb = 0xFFFFFFFFu;
	float paper[24] = {};
	float image[24] = {};
	std::vector<uint32_t> bg;
	int bgW = 0, bgH = 0;
	bool bgDirty = false;
	std::vector<float> ink;
	unsigned long long inkVersion = 0;
	bool inkIncremental = false;
	unsigned long long uploadedVer = 0;
	// 实时层样式（每窗格独立：各窗格缩放不同 → 页面半径不同）
	bool liveStyleSet = false;
	float liveColor[4] = { 0.10f, 0.12f, 0.16f, 1.0f };
	float liveRadius = 3.0f;
	float viewMinScale = 0.02f;
	float viewMaxScale = 8.0f;
};

struct WsdCanvas {
	HWND hwnd = nullptr;
	HANDLE thread = nullptr;
	std::atomic<bool> stop{ false };
	// 事件驱动：dirty=true 时才渲染；空闲阻塞等待 wakeEvent
	std::atomic<bool> dirty{ true };
	HANDLE wakeEvent = nullptr;
	std::atomic<bool> ready{ false };
	std::atomic<bool> failed{ false };
	std::atomic<int> pendingW{ 0 };
	std::atomic<int> pendingH{ 0 };
	std::atomic<int> hardware{ 0 };
	std::atomic<int> curW{ 0 };
	std::atomic<int> curH{ 0 };

	std::mutex mtx;
	std::vector<uint32_t> bg;
	int bgW = 0, bgH = 0;
	bool bgDirty = false;
	bool bgUploaded = false;
	// 场景模式（单页集成）：纸面矩形 + 图片矩形（各 24 float：6 顶点 x,y,u,v，页面坐标）
	bool sceneMode = false;
	bool sceneDirty = false;
	int sceneFlags = 0;
	unsigned scenePaperArgb = 0xFFFFFFFFu;
	// 渲染线程实际生效的场景/背景状态（供宿主校验同步是否真正落地）
	std::atomic<int> renderedSceneMode{ 0 };
	std::atomic<int> renderedSceneFlags{ 0 };
	std::atomic<int> renderedBgW{ 0 };
	std::atomic<int> renderedBgH{ 0 };
	float scenePaper[24] = {};
	float sceneImage[24] = {};
	float view[6] = { 1.f, 0.f, 0.f, 1.f, 0.f, 0.f };
	// 原生手势/滚轮缩放统一上下限（客户区像素/页面像素，由托管按 Viewport 极限 × DPI 同步）
	float viewMinScale = 0.02f;
	float viewMaxScale = 8.0f;
	uint32_t clearArgb = 0xFF1B2030u;
	bool viewDirty = true;

	// 已提交墨迹：每实例 kInkFloats(14) 个 float = A(x,y) B(x,y) R(r0,r1) RGBA(未预乘) + 起止切分法线(x,y)
	std::vector<float> ink;
	unsigned long long inkVersion = 0;
	unsigned long long uploadedVer = 0; // 渲染线程已上传到的版本（mtx 保护）
	bool inkIncremental = false;        // 本次追加能否只传尾部（mtx 保护）
	std::atomic<int> inkInstances{ 0 };
	std::atomic<double> inkUploadMs{ 0 };
	std::atomic<int> vsync{ 1 };
	std::atomic<bool> resetStats{ false };
	// 回读截帧
	bool captureReq = false;
	std::mutex capMtx;
	std::vector<uint8_t> capBuf;
	int capW = 0, capH = 0;
	std::atomic<bool> capReady{ false };

	// ---- 原生输入队列（WM_POINTER 笔/触摸 + 鼠标兜底），inMtx 保护 ----
	std::mutex inMtx;
	std::vector<float> inRing;
	int inHead = 0, inCount = 0;
	double inT0 = 0;
	bool mouseDown = false;
	float mouseLastX = 0, mouseLastY = 0;
	// 移动工具：同一原生画布直接处理单指针拖动；双指与滚轮仍走既有手势路径。
	// 工具切换只改此标志，不隐藏/重建画布，避免托管与原生画面交接闪屏。
	std::atomic<bool> navigationMode{ false };
	WsdPtrState ptrs[32];
	int ptrCount = 0;
	std::atomic<long long> stDown{ 0 }, stMove{ 0 }, stUp{ 0 }, stCancel{ 0 }, stHist{ 0 };
	std::atomic<long long> stMouse{ 0 }, stTouch{ 0 }, stPen{ 0 }, stDropped{ 0 };

	// ---- 原生实时层：当前笔画由输入线程直接追加胶囊实例（页面坐标），渲染线程绘制 ----
	std::mutex liveMtx;
	std::vector<float> live;
	unsigned long long liveVersion = 0;
	// 实时层增量更新：changedFloat 是首个变化实例的 float 偏移；old/newBox 为页面坐标脏区。
	bool liveIncremental = false;
	size_t liveChangedFloat = 0;
	bool liveDeltaValid = false;
	float liveOldBox[4] = {};
	float liveNewBox[4] = {};
	bool liveStyleSet = false;
	std::atomic<bool> liveEnabled{ true };       // non-ink tools (eraser) disable live drawing
	float liveColor[4] = { 0.10f, 0.12f, 0.16f, 1.0f };
	float liveRadius = 3.0f;
	std::atomic<bool> liveActive{ false };      // 正在写（UI 线程写，统计线程读）
	std::atomic<bool> liveFinished{ false };    // 已收笔、尚未被托管侧清理（UI 线程写）
	int livePtrId = -1;           // 当前实时笔迹的指针 id（UI 线程）
	int liveKind = 0;             // 当前实时笔迹的指针类型（1 触摸 2 笔 0 鼠标，UI 线程）
	float liveLastPageX = 0, liveLastPageY = 0;
	// 原生实时层单笔段链：是否已有首段、上一段方向（单位向量），用于计算角平分线切分法线
	bool liveHasSeg = false;
	float liveDirX = 0, liveDirY = 0;
	double livePendingArrMs = 0;    // 最早未成帧实时输入的到达时刻（liveMtx 保护）
	double livePendingSampleMs = 0; // 对应事件采样时刻
	std::atomic<double> liveLatLast{ 0 }, liveLatMax{ 0 };
	std::atomic<double> liveLatArrLast{ 0 }, liveLatArrMax{ 0 };
	std::atomic<long long> liveFrames{ 0 };
	std::mutex trMtx;
	std::atomic<bool> traceEnabled{ false };       // 默认关闭诊断分配；ResetStats/自检显式开启
	std::vector<float> tr; // 每帧 4 float：latArr, latSample, frameGap, liveInstances（调试/自检用）
	std::vector<float> trIn; // 每次 LiveInput 6 float：type, kind, pid, liveInstances, pendingArrMs, version

	// 原生窗口收到输入后直接通知托管层排空队列（仍为 UI 线程），避免等下一次 WPF Rendering。
	typedef void(__stdcall* InputCallback)(void* user);
	InputCallback inputCallback = nullptr;
	void* inputUser = nullptr;

	// ---- 触摸追踪与两指手势（UI 线程；view 修改在 mtx 下）----
	struct TouchPt { unsigned id = 0; bool down = false; float x = 0, y = 0; int pane = -1; };
	TouchPt touches[8];
	int activeTouches = 0;
	bool gestureActive = false;
	unsigned gId1 = 0, gId2 = 0;
	int gPane = -1;
	float gPrevCx = 0, gPrevCy = 0, gPrevDist = 0;
	std::atomic<unsigned long long> viewVersion{ 1 };
	std::atomic<long long> stGestures{ 0 }, stTouchCancels{ 0 };
	std::atomic<int> stGestureActive{ 0 };
	float gestureLastScale = 1, gestureLastPanX = 0, gestureLastPanY = 0;

	// ---- 多窗格模式（对比模式）----
	int paneCount = 0;
	WsdPane panes[kMaxPanes];
	unsigned dividerArgb = 0xFF8E98A8u;
	int livePane = -1;

	// ---- 掌托：触摸接触尺寸 >= palmThresholdPx 判为手掌（事件带标志 8；原生不画墨、不进手势）----
	float palmThresholdPx = 0.0f;
	// ---- 橡皮光标环：erCursorPane = -2 隐藏 / -1 单页 / >=0 窗格索引；坐标客户区像素 ----
	int erCursorPane = -2;
	float erCursorX = 0, erCursorY = 0, erCursorR = 0;
	bool crosshair = false;
	// ---- 橡皮悬停环（鼠标/笔悬停跟随；radius<=0 关闭）----
	float hoverRadius = 0;
	float hoverX = 0, hoverY = 0;
	int hoverPane = -1;
	bool hoverOn = false;
	// ---- 设备丢失（驱动重置/移除）：渲染线程退出并置 failed，托管侧回退 ----
	std::atomic<bool> deviceLost{ false };
	std::atomic<bool> simLost{ false };
	// ---- 离屏渲染（导出/自检）：offMtx 保护请求与结果 ----
	std::mutex offMtx;
	bool offReq = false;
	std::atomic<bool> offDone{ false };
	int offW = 0, offH = 0, offFlags = 0, offBgW = 0, offBgH = 0, offInkCount = 0;
	unsigned offPaperArgb = 0xFFFFFFFFu;
	float offView[6] = { 1.f, 0.f, 0.f, 1.f, 0.f, 0.f };
	float offPaper[24] = {};
	float offImage[24] = {};
	std::vector<uint32_t> offBg;
	std::vector<float> offInk;
	std::vector<uint8_t> offOut;

	// 统计
	std::atomic<double> fps{ 0 }, avgMs{ 0 }, maxGapMs{ 0 };
	std::atomic<long long> frames{ 0 };
	std::atomic<long long> skippedFrames{ 0 };
	std::atomic<long long> presentRects{ 0 };
	std::atomic<long long> presentPixels{ 0 };
	std::atomic<long long> liveUploadFloats{ 0 };
	// 视图/背景同步到渲染线程
	float rView[6] = { 1.f, 0.f, 0.f, 1.f, 0.f, 0.f };

	// ---- 适配器能力（InitDevice 填充，wsd_get_caps 对外查询）----
	int capsIsHardware = 0;
	unsigned long long capsDedicatedVideoMB = 0;
	unsigned long long capsDedicatedSystemMB = 0;
	unsigned long long capsSharedSystemMB = 0;

	// ---- 已提交墨迹按笔迹偏移追踪（撤销/擦除的单笔移除增量，避免整层重烘焙）----
	struct InkStrokeRef { unsigned long long startFloat = 0; unsigned long long floatCount = 0; };
	std::vector<InkStrokeRef> inkStrokes;
};

static WsdCanvas* g_last = nullptr;
static int g_forceWarp = 0; // 自检专用：强制 WARP 模拟无硬件路径

// 标记画布状态有变化并唤醒渲染线程（置位 + SetEvent，非阻塞；任意线程可调用）
static void WsdWake(WsdCanvas* c) {
	if (!c) return;
	c->dirty.store(true, std::memory_order_release);
	if (c->wakeEvent) SetEvent(c->wakeEvent);
}

static void WsdBoxReset(float* b) {
	b[0] = b[1] = 1e30f; b[2] = b[3] = -1e30f;
}
static bool WsdBoxValid(const float* b) { return b[0] <= b[2] && b[1] <= b[3]; }
static void WsdBoxUnion(float* dst, const float* src) {
	if (!WsdBoxValid(src)) return;
	dst[0] = dst[0] < src[0] ? dst[0] : src[0];
	dst[1] = dst[1] < src[1] ? dst[1] : src[1];
	dst[2] = dst[2] > src[2] ? dst[2] : src[2];
	dst[3] = dst[3] > src[3] ? dst[3] : src[3];
}
static void WsdBoxInstances(float* box, const float* p, int first, int count) {
	WsdBoxReset(box);
	if (!p || count <= 0) return;
	for (int i = first; i < first + count; ++i) {
		const float* v = p + (size_t)i * kInkFloats;
		float r = v[4] > v[5] ? v[4] : v[5];
		float x0 = v[0] < v[2] ? v[0] : v[2];
		float x1 = v[0] > v[2] ? v[0] : v[2];
		float y0 = v[1] < v[3] ? v[1] : v[3];
		float y1 = v[1] > v[3] ? v[1] : v[3];
		float one[4] = { x0 - r, y0 - r, x1 + r, y1 + r };
		WsdBoxUnion(box, one);
	}
}
// 累积一次实时层变更的脏区（调用方已算好被改实例的旧/新包围盒；调用方持 liveMtx）
static void WsdLiveApplyDelta(WsdCanvas* c, int firstChanged, const float* oldBox, const float* newBox, bool incremental) {
	firstChanged = firstChanged < 0 ? 0 : firstChanged;
	if (!c->liveDeltaValid) {
		WsdBoxReset(c->liveOldBox); WsdBoxReset(c->liveNewBox); c->liveDeltaValid = true;
		c->liveChangedFloat = (size_t)firstChanged * kInkFloats;
		c->liveIncremental = incremental;
	} else {
		size_t nf = (size_t)firstChanged * kInkFloats;
		if (nf < c->liveChangedFloat) c->liveChangedFloat = nf;
		c->liveIncremental = c->liveIncremental && incremental;
	}
	WsdBoxUnion(c->liveOldBox, oldBox);
	WsdBoxUnion(c->liveNewBox, newBox);
}
// 记录一次实时层替换/追加的旧、新脏区；一帧内多次更新会并集合并。
static void WsdLiveMark(WsdCanvas* c, int firstChanged, int oldCount, const float* oldData, int newCount, const float* newData, bool incremental) {
	firstChanged = firstChanged < 0 ? 0 : firstChanged;
	float oldBox[4], newBox[4];
	WsdBoxInstances(oldBox, oldData, firstChanged, oldCount > firstChanged ? oldCount - firstChanged : 0);
	WsdBoxInstances(newBox, newData, firstChanged, newCount > firstChanged ? newCount - firstChanged : 0);
	WsdLiveApplyDelta(c, firstChanged, oldBox, newBox, incremental);
}

// 对外句柄统一用子窗口 HWND；WsdCanvas* 挂在 GWLP_USERDATA。
static WsdCanvas* FromHandle(void* h) {
	if (!h) return nullptr;
	HWND hwnd = (HWND)h;
	return (WsdCanvas*)GetWindowLongPtrW(hwnd, GWLP_USERDATA);
}
static unsigned g_lastErr = 0;

static double NowMs() {
	static LARGE_INTEGER f = {};
	if (!f.QuadPart) QueryPerformanceFrequency(&f);
	LARGE_INTEGER t; QueryPerformanceCounter(&t);
	return t.QuadPart * 1000.0 / (double)f.QuadPart;
}

static double QpcToMs(long long pc) {
	static LARGE_INTEGER f = {};
	if (!f.QuadPart) QueryPerformanceFrequency(&f);
	return (double)pc * 1000.0 / (double)f.QuadPart;
}

