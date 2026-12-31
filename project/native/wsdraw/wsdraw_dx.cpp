// WSDraw 绘制引擎 —— D3D11 独立画布后端（WSDraw 0.2.0-dev，阶段② D1/D2）
// 设计：原生子窗口 + 独立渲染线程 + DXGI Flip 交换链，不经过 WPF 合成器；页面背景以纹理绘制，
//       视图用 2D 仿射矩阵（页面像素 -> 窗口像素），墨迹管线在 D3 接入。
// 对外是 C ABI，由托管侧 WsDrawCanvasHost 通过 HwndHost 承载。
#define WIN32_LEAN_AND_MEAN
#ifndef _WIN32_WINNT
#define _WIN32_WINNT 0x0A00
#endif
#include <windows.h>
#include <windowsx.h>
#include <d3d11.h>
#include <dxgi1_2.h>
#include <dxgi1_5.h>
#include <d3dcompiler.h>
#include <wrl/client.h>
#include <atomic>
#include <mutex>
#include <thread>
#include <vector>
#include <string>
#include <cstring>
#include <cmath>
#include <cstdint>

using Microsoft::WRL::ComPtr;

static const wchar_t* kWsdWndClass = L"WSDrawCanvasChild";

// ---------------------------------------------------------------- 着色器
static const char* kBgVs =
	"cbuffer U : register(b0) {\n"
	"  float4 row0;   // m00, m01, tx\n"
	"  float4 row1;   // m10, m11, ty\n"
	"  float4 screen; // 1/w, 1/h\n"
	"  float4 img;    // imgW, imgH\n"
	"};\n"
	"struct VSOut { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; };\n"
	"VSOut main(float2 c : POSITION) {\n"
	"  VSOut o;\n"
	"  float2 w = float2(c.x * row0.x + c.y * row0.y + row0.z, c.x * row1.x + c.y * row1.y + row1.z);\n"
	"  o.pos = float4(w.x * screen.x * 2.0 - 1.0, 1.0 - w.y * screen.y * 2.0, 0.0, 1.0);\n"
	"  o.uv = c / img.xy;\n"
	"  return o;\n"
	"}\n";
static const char* kBgPs =
	"Texture2D bgTex : register(t0);\n"
	"SamplerState bgSampler : register(s0);\n"
	"struct VSOut { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; };\n"
	"float4 main(VSOut i) : SV_TARGET {\n"
	"  return bgTex.Sample(bgSampler, i.uv);\n"
	"}\n";

// 场景四边形管线（单页集成）：每顶点 4 float = 页面坐标 x,y + uv；cbuffer 带 tint 乘法（纸面纯色 / 图片白底）
static const char* kQuadVs =
	"cbuffer U : register(b0) {\n"
	"  float4 row0;\n"
	"  float4 row1;\n"
	"  float4 screen;\n"
	"  float4 img;\n"
	"  float4 tint;\n"
	"};\n"
	"struct VSOut { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; };\n"
	"VSOut main(float4 c : POSITION) {\n"
	"  float2 w = float2(c.x * row0.x + c.y * row0.y + row0.z, c.x * row1.x + c.y * row1.y + row1.z);\n"
	"  VSOut o;\n"
	"  o.pos = float4(w.x * screen.x * 2.0 - 1.0, 1.0 - w.y * screen.y * 2.0, 0.0, 1.0);\n"
	"  o.uv = c.zw;\n"
	"  return o;\n"
	"}\n";
static const char* kQuadPs =
	"cbuffer U : register(b0) {\n"
	"  float4 row0;\n"
	"  float4 row1;\n"
	"  float4 screen;\n"
	"  float4 img;\n"
	"  float4 tint;\n"
	"};\n"
	"Texture2D bgTex : register(t0);\n"
	"SamplerState bgSampler : register(s0);\n"
	"struct VSOut { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; };\n"
	"float4 main(VSOut i) : SV_TARGET {\n"
	"  return bgTex.Sample(bgSampler, i.uv) * tint;\n"
	"}\n";

// 预乘 alpha 的胶囊 SDF 墨迹管线（D3 接入实例缓冲）
static const char* kInkVs =
	"cbuffer U : register(b0) {\n"
	"  float4 row0;\n"
	"  float4 row1;\n"
	"  float4 screen;\n"
	"  float4 img;\n"
	"};\n"
	"struct VSOut {\n"
	"  float4 pos : SV_POSITION;\n"
	"  float2 A : TEXCOORD0;\n"
	"  float2 B : TEXCOORD1;\n"
	"  float2 RR : TEXCOORD2;\n"
	"  float2 dev : TEXCOORD3;\n"
	"  float4 col : COLOR0;\n"
	"};\n"
	"VSOut main(float2 corner : POSITION, float2 a : TEXCOORD0, float2 b : TEXCOORD1,\n"
	"           float2 rr : TEXCOORD2, float4 col : TEXCOORD3) {\n"
	"  VSOut o;\n"
	"  float2 aPx = float2(a.x * row0.x + a.y * row0.y + row0.z, a.x * row1.x + a.y * row1.y + row1.z);\n"
	"  float2 bPx = float2(b.x * row0.x + b.y * row0.y + row0.z, b.x * row1.x + b.y * row1.y + row1.z);\n"
	"  float sx = length(float2(row0.x, row1.x));\n"
	"  float sy = length(float2(row0.y, row1.y));\n"
	"  float sAvg = 0.5 * (sx + sy);\n"
	"  float r0 = rr.x * sAvg; float r1 = rr.y * sAvg;\n"
	"  float2 d = bPx - aPx; float len = length(d);\n"
	"  float2 dir = len > 1e-4 ? d / len : float2(1.0, 0.0);\n"
	"  float2 nrm = float2(-dir.y, dir.x);\n"
	"  float t = corner.x * 0.5 + 0.5;\n"
	"  float2 end = lerp(aPx, bPx, t); float rad = lerp(r0, r1, t);\n"
	"  float2 dev = end + dir * corner.x * rad + nrm * corner.y * rad + (dir * corner.x + nrm * corner.y) * 1.5;\n"
	"  o.pos = float4(dev.x * screen.x * 2.0 - 1.0, 1.0 - dev.y * screen.y * 2.0, 0.0, 1.0);\n"
	"  o.A = aPx; o.B = bPx; o.RR = float2(r0, r1); o.dev = dev; o.col = col;\n"
	"  return o;\n"
	"}\n";
static const char* kInkPs =
	"struct VSOut {\n"
	"  float4 pos : SV_POSITION;\n"
	"  float2 A : TEXCOORD0;\n"
	"  float2 B : TEXCOORD1;\n"
	"  float2 RR : TEXCOORD2;\n"
	"  float2 dev : TEXCOORD3;\n"
	"  float4 col : COLOR0;\n"
	"};\n"
	"float4 main(VSOut i) : SV_TARGET {\n"
	"  float2 pa = i.dev - i.A; float2 ba = i.B - i.A;\n"
	"  float len2 = max(dot(ba, ba), 1e-6); float h = saturate(dot(pa, ba) / len2);\n"
	"  float2 q = i.A + ba * h; float rad = lerp(i.RR.x, i.RR.y, h);\n"
	"  float dd = length(i.dev - q) - rad; float cov = saturate(0.5 - dd);\n"
	"  float al = i.col.a * cov; return float4(i.col.rgb * al, al);\n"
	"}\n";

// 橡皮光标环：像素空间四边形 + PS 画圆环（半透明填充 + 描边），预乘混合
static const char* kRingVs =
	"cbuffer U : register(b0) {\n"
	"  float4 p0; // centerPx.x, centerPx.y, radiusPx, thicknessPx\n"
	"  float4 p1; // fill rgb + a\n"
	"  float4 p2; // ring rgb + a\n"
	"  float4 screen;\n"
	"};\n"
	"struct VSOut { float4 pos : SV_POSITION; float2 d : TEXCOORD0; };\n"
	"VSOut main(float2 corner : POSITION) {\n"
	"  VSOut o;\n"
	"  float ext = p0.z + p0.w + 2.0;\n"
	"  float2 px = p0.xy + corner * ext;\n"
	"  o.pos = float4(px.x * screen.x * 2.0 - 1.0, 1.0 - px.y * screen.y * 2.0, 0.0, 1.0);\n"
	"  o.d = corner * ext;\n"
	"  return o;\n"
	"}\n";
static const char* kRingPs =
	"cbuffer U : register(b0) {\n"
	"  float4 p0; float4 p1; float4 p2; float4 screen;\n"
	"};\n"
	"struct VSOut { float4 pos : SV_POSITION; float2 d : TEXCOORD0; };\n"
	"float4 main(VSOut i) : SV_TARGET {\n"
	"  float dist = length(i.d);\n"
	"  float fillA = saturate(p0.z - dist + 0.5) * p1.a;\n"
	"  float ringA = saturate((p0.z + p0.w * 0.5 + 0.5) - dist) - saturate((p0.z - p0.w * 0.5 + 0.5) - dist);\n"
	"  ringA = saturate(ringA) * p2.a;\n"
	"  float3 rgb = p1.rgb * fillA + p2.rgb * ringA;\n"
	"  float a = fillA + ringA;\n"
	"  return float4(rgb, a);\n"
	"}\n";

// 原生输入：每事件 12 个 float 的环形队列容量（事件数）
static const int kInStride = 12;
static const int kInCap = 8192;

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
};

struct WsdCanvas {
	HWND hwnd = nullptr;
	HANDLE thread = nullptr;
	std::atomic<bool> stop{ false };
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
	float scenePaper[24] = {};
	float sceneImage[24] = {};
	float view[6] = { 1.f, 0.f, 0.f, 1.f, 0.f, 0.f };
	uint32_t clearArgb = 0xFF1B2030u;
	bool viewDirty = true;

	// 已提交墨迹：每实例 10 个 float = A(x,y) B(x,y) R(r0,r1) RGBA(未预乘)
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
	WsdPtrState ptrs[32];
	int ptrCount = 0;
	std::atomic<long long> stDown{ 0 }, stMove{ 0 }, stUp{ 0 }, stCancel{ 0 }, stHist{ 0 };
	std::atomic<long long> stMouse{ 0 }, stTouch{ 0 }, stPen{ 0 }, stDropped{ 0 };

	// ---- 原生实时层：当前笔画由输入线程直接追加胶囊实例（页面坐标），渲染线程绘制 ----
	std::mutex liveMtx;
	std::vector<float> live;
	unsigned long long liveVersion = 0;
	bool liveStyleSet = false;
	std::atomic<bool> liveEnabled{ true };       // non-ink tools (eraser) disable live drawing
	float liveColor[4] = { 0.10f, 0.12f, 0.16f, 1.0f };
	float liveRadius = 3.0f;
	std::atomic<bool> liveActive{ false };      // 正在写（UI 线程写，统计线程读）
	std::atomic<bool> liveFinished{ false };    // 已收笔、尚未被托管侧清理（UI 线程写）
	int livePtrId = -1;           // 当前实时笔迹的指针 id（UI 线程）
	int liveKind = 0;             // 当前实时笔迹的指针类型（1 触摸 2 笔 0 鼠标，UI 线程）
	float liveLastPageX = 0, liveLastPageY = 0;
	double livePendingArrMs = 0;    // 最早未成帧实时输入的到达时刻（liveMtx 保护）
	double livePendingSampleMs = 0; // 对应事件采样时刻
	std::atomic<double> liveLatLast{ 0 }, liveLatMax{ 0 };
	std::atomic<double> liveLatArrLast{ 0 }, liveLatArrMax{ 0 };
	std::atomic<long long> liveFrames{ 0 };
	std::mutex trMtx;
	std::vector<float> tr; // 每帧 4 float：latArr, latSample, frameGap, liveInstances（调试/自检用）
	std::vector<float> trIn; // 每次 LiveInput 5 float：type, kind, pid, liveInstances, pendingArrMs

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
	// 视图/背景同步到渲染线程
	float rView[6] = { 1.f, 0.f, 0.f, 1.f, 0.f, 0.f };
};

static WsdCanvas* g_last = nullptr;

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
	if (sNew < 0.05f) k = 0.05f / sOld;
	else if (sNew > 50.0f) k = 50.0f / sOld;
	o[0] = k * o[0];
	o[1] = k * o[1];
	o[2] = k * o[2];
	o[3] = k * o[3];
	o[4] = k * (o[4] - c0x) + c0x + panX;
	o[5] = k * (o[5] - c0y) + c0y + panY;
}

static void PushLiveInstance(WsdCanvas* c, float ax, float ay, float bx, float by, const float* col, float rad) {
	c->live.push_back(ax); c->live.push_back(ay);
	c->live.push_back(bx); c->live.push_back(by);
	c->live.push_back(rad); c->live.push_back(rad);
	c->live.push_back(col[0]); c->live.push_back(col[1]); c->live.push_back(col[2]); c->live.push_back(col[3]);
	c->liveVersion++;
}

static void LogLiveInput(WsdCanvas* c, int type, int kind, unsigned pid) {
	std::lock_guard<std::mutex> lk(c->liveMtx);
	if (c->trIn.size() < 8000) {
		c->trIn.push_back((float)type);
		c->trIn.push_back((float)kind);
		c->trIn.push_back((float)pid);
		c->trIn.push_back((float)(c->live.size() / 10));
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
		c->live.clear();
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
			c->live.clear();
			c->liveVersion++;
			c->livePendingArrMs = 0;
			c->livePendingSampleMs = 0;
			c->stTouchCancels++;
		}
	}
	c->liveActive = false;
	c->liveFinished = false;
}

// 以客户区中心 c0 缩放 k 倍并平移 (panX, panY)：p' = k*(p - c0) + c0 + pan
static void ApplyViewGesture(WsdCanvas* c, float c0x, float c0y, float k, float panX, float panY) {
	std::lock_guard<std::mutex> lk(c->mtx);
	float o[6];
	std::memcpy(o, c->view, sizeof(o));
	float sOld = std::sqrt(o[0] * o[0] + o[2] * o[2]);
	if (sOld < 1e-6f) return;
	float sNew = sOld * k;
	if (sNew < 0.05f) k = 0.05f / sOld;
	else if (sNew > 50.0f) k = 50.0f / sOld;
	c->view[0] = k * o[0];
	c->view[1] = k * o[1];
	c->view[2] = k * o[2];
	c->view[3] = k * o[3];
	c->view[4] = k * (o[4] - c0x) + c0x + panX;
	c->view[5] = k * (o[5] - c0y) + c0y + panY;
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

static LRESULT CALLBACK WsdChildProc(HWND h, UINT m, WPARAM w, LPARAM l) {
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
		if (cv && cv->crosshair && LOWORD(l) == HTCLIENT) {
			SetCursor(LoadCursorA(nullptr, IDC_CROSS));
			return TRUE;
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

struct PaneGpu {
	ComPtr<ID3D11Texture2D> bgTex;
	ComPtr<ID3D11ShaderResourceView> bgSrv;
	int bgW = 0, bgH = 0;
	ComPtr<ID3D11Buffer> instVb;
	int instCap = 0;
	int inkCount = 0;
	std::vector<float> inkScratch;
	unsigned long long inkVer = 0;
	size_t uploadedFloats = 0;
};

struct RenderCtx {
	WsdCanvas* c;
	int width, height;
	ComPtr<ID3D11Device> dev;
	ComPtr<ID3D11DeviceContext> ctx;
	ComPtr<IDXGISwapChain> sc;
	ComPtr<ID3D11RenderTargetView> rtv;
	ComPtr<ID3D11Texture2D> back;
	ComPtr<ID3D11VertexShader> bgVs, inkVs;
	ComPtr<ID3D11PixelShader> bgPs, inkPs;
	ComPtr<ID3D11InputLayout> bgLayout, inkLayout;
	ComPtr<ID3D11Buffer> quadVb, cb, dynVb;
	ComPtr<ID3D11BlendState> blend;
	ComPtr<ID3D11RasterizerState> raster;
	ComPtr<ID3D11RasterizerState> rasterScissor;
	PaneGpu paneGpu[kMaxPanes];
	ComPtr<ID3D11SamplerState> sampler;
	ComPtr<ID3D11Texture2D> bgTex;
	ComPtr<ID3D11ShaderResourceView> bgSrv;
	ComPtr<ID3D11VertexShader> quadVs;
	ComPtr<ID3D11PixelShader> quadPs;
	ComPtr<ID3D11InputLayout> quadLayout;
	ComPtr<ID3D11VertexShader> ringVs;
	ComPtr<ID3D11PixelShader> ringPs;
	ComPtr<ID3D11Texture2D> whiteTex;
	ComPtr<ID3D11ShaderResourceView> whiteSrv;
	bool rSceneMode = false;
	int rSceneFlags = 0;
	unsigned rPaperArgb = 0xFFFFFFFFu;
	float rPaper[24] = {};
	float rImage[24] = {};
	int bgW = 0, bgH = 0;
	int curW = 0, curH = 0;
	ComPtr<ID3D11Buffer> instVb;
	int instCap = 0;
	int inkInstCount = 0;
	std::vector<float> inkScratch;
	unsigned long long inkVer = 0;
	size_t uploadedFloats = 0;
	ComPtr<ID3D11Texture2D> capStaging;
	int capStagingW = 0, capStagingH = 0;
	bool tearing = false;
	ComPtr<ID3D11Buffer> liveVb;
	int liveCap = 0;
	int liveInstCount = 0;
	std::vector<float> liveScratch;
	unsigned long long liveVer = 0;
	double lastLatMs = 0;
};

static bool Compile(const char* src, const char* profile, ID3DBlob** out) {
	ID3DBlob* err = nullptr;
	HRESULT hr = D3DCompile(src, std::strlen(src), nullptr, nullptr, nullptr, "main", profile, 0, 0, out, &err);
	if (err) err->Release();
	if (FAILED(hr)) { if (*out) { (*out)->Release(); *out = nullptr; } return false; }
	return true;
}

static uint32_t PickAdapterIndex(IDXGIFactory2* factory, int* isHardware) {
	ComPtr<IDXGIAdapter1> chosen;
	UINT bestIdx = 0;
	bool have = false;
	for (UINT i = 0;; i++) {
		ComPtr<IDXGIAdapter1> a;
		if (factory->EnumAdapters1(i, &a) == DXGI_ERROR_NOT_FOUND) break;
		DXGI_ADAPTER_DESC1 d; a->GetDesc1(&d);
		if (d.VendorId == 0x1414) { if (!have) { chosen = a; bestIdx = i; } continue; }
		chosen = a; bestIdx = i; have = true; break;
	}
	*isHardware = have ? 1 : 0;
	return bestIdx;
}

static bool InitDevice(RenderCtx& r) {
	WsdCanvas* c = r.c;
	ComPtr<IDXGIFactory2> factory;
	if (FAILED(CreateDXGIFactory1(IID_PPV_ARGS(&factory)))) return false;
	int isHw = 0;
	UINT ai = PickAdapterIndex(factory.Get(), &isHw);
	c->hardware = isHw;
	ComPtr<IDXGIAdapter1> adapter;
	factory->EnumAdapters1(ai, &adapter);

	D3D_FEATURE_LEVEL flReq[] = { D3D_FEATURE_LEVEL_11_1, D3D_FEATURE_LEVEL_11_0, D3D_FEATURE_LEVEL_10_1 };
	D3D_FEATURE_LEVEL fl = {};
	HRESULT hr = D3D11CreateDevice(adapter.Get(), D3D_DRIVER_TYPE_UNKNOWN, nullptr,
		D3D11_CREATE_DEVICE_BGRA_SUPPORT, flReq, 3, D3D11_SDK_VERSION, &r.dev, &fl, &r.ctx);
	if (FAILED(hr)) return false;

	DXGI_SWAP_CHAIN_DESC1 scd = {};
	scd.Width = (UINT)r.width; scd.Height = (UINT)r.height;
	scd.Format = DXGI_FORMAT_B8G8R8A8_UNORM;
	scd.SampleDesc = { 1, 0 };
	scd.BufferUsage = DXGI_USAGE_RENDER_TARGET_OUTPUT;
	scd.BufferCount = 2;
	scd.Scaling = DXGI_SCALING_STRETCH;
	scd.SwapEffect = DXGI_SWAP_EFFECT_FLIP_DISCARD;
	scd.AlphaMode = DXGI_ALPHA_MODE_IGNORE;
	// 允许撕裂：关闭垂直同步的基准测试才能拿到真实帧耗时（新引擎默认仍开 vsync）
	{
		ComPtr<IDXGIFactory5> f5;
		BOOL allow = FALSE;
		if (SUCCEEDED(factory->QueryInterface(IID_PPV_ARGS(&f5))) && SUCCEEDED(f5->CheckFeatureSupport(DXGI_FEATURE_PRESENT_ALLOW_TEARING, &allow, sizeof(allow)))) {
			r.tearing = allow != FALSE;
		}
		if (r.tearing) scd.Flags = DXGI_SWAP_CHAIN_FLAG_ALLOW_TEARING;
	}
	ComPtr<IDXGISwapChain1> sc1;
	hr = factory->CreateSwapChainForHwnd(r.dev.Get(), c->hwnd, &scd, nullptr, nullptr, &sc1);
	if (FAILED(hr)) return false;
	sc1.As(&r.sc);
	factory->MakeWindowAssociation(c->hwnd, DXGI_MWA_NO_ALT_ENTER);
	r.sc->GetBuffer(0, IID_PPV_ARGS(&r.back));
	r.dev->CreateRenderTargetView(r.back.Get(), nullptr, &r.rtv);

	ComPtr<ID3DBlob> vsb, psb;
	if (!Compile(kBgVs, "vs_5_0", &vsb) || !Compile(kBgPs, "ps_5_0", &psb)) return false;
	r.dev->CreateVertexShader(vsb->GetBufferPointer(), vsb->GetBufferSize(), nullptr, &r.bgVs);
	r.dev->CreatePixelShader(psb->GetBufferPointer(), psb->GetBufferSize(), nullptr, &r.bgPs);
	D3D11_INPUT_ELEMENT_DESC bgIl[] = {
		{ "POSITION", 0, DXGI_FORMAT_R32G32_FLOAT, 0, 0, D3D11_INPUT_PER_VERTEX_DATA, 0 },
	};
	r.dev->CreateInputLayout(bgIl, 1, vsb->GetBufferPointer(), vsb->GetBufferSize(), &r.bgLayout);

	if (!Compile(kInkVs, "vs_5_0", &vsb) || !Compile(kInkPs, "ps_5_0", &psb)) return false;
	r.dev->CreateVertexShader(vsb->GetBufferPointer(), vsb->GetBufferSize(), nullptr, &r.inkVs);
	r.dev->CreatePixelShader(psb->GetBufferPointer(), psb->GetBufferSize(), nullptr, &r.inkPs);
	D3D11_INPUT_ELEMENT_DESC inkIl[] = {
		{ "POSITION", 0, DXGI_FORMAT_R32G32_FLOAT, 0, 0, D3D11_INPUT_PER_VERTEX_DATA, 0 },
		{ "TEXCOORD", 0, DXGI_FORMAT_R32G32_FLOAT, 1, 0, D3D11_INPUT_PER_INSTANCE_DATA, 1 },
		{ "TEXCOORD", 1, DXGI_FORMAT_R32G32_FLOAT, 1, 8, D3D11_INPUT_PER_INSTANCE_DATA, 1 },
		{ "TEXCOORD", 2, DXGI_FORMAT_R32G32_FLOAT, 1, 16, D3D11_INPUT_PER_INSTANCE_DATA, 1 },
		{ "TEXCOORD", 3, DXGI_FORMAT_R32G32B32A32_FLOAT, 1, 24, D3D11_INPUT_PER_INSTANCE_DATA, 1 },
	};
	r.dev->CreateInputLayout(inkIl, 5, vsb->GetBufferPointer(), vsb->GetBufferSize(), &r.inkLayout);

	if (!Compile(kRingVs, "vs_5_0", &vsb) || !Compile(kRingPs, "ps_5_0", &psb)) return false;
	r.dev->CreateVertexShader(vsb->GetBufferPointer(), vsb->GetBufferSize(), nullptr, &r.ringVs);
	r.dev->CreatePixelShader(psb->GetBufferPointer(), psb->GetBufferSize(), nullptr, &r.ringPs);
	if (!Compile(kQuadVs, "vs_5_0", &vsb) || !Compile(kQuadPs, "ps_5_0", &psb)) return false;
	r.dev->CreateVertexShader(vsb->GetBufferPointer(), vsb->GetBufferSize(), nullptr, &r.quadVs);
	r.dev->CreatePixelShader(psb->GetBufferPointer(), psb->GetBufferSize(), nullptr, &r.quadPs);
	D3D11_INPUT_ELEMENT_DESC qIl[] = {
		{ "POSITION", 0, DXGI_FORMAT_R32G32B32A32_FLOAT, 0, 0, D3D11_INPUT_PER_VERTEX_DATA, 0 },
	};
	r.dev->CreateInputLayout(qIl, 1, vsb->GetBufferPointer(), vsb->GetBufferSize(), &r.quadLayout);
	{
		uint32_t white = 0xFFFFFFFFu;
		D3D11_TEXTURE2D_DESC wtd = {};
		wtd.Width = 1; wtd.Height = 1; wtd.MipLevels = 1; wtd.ArraySize = 1;
		wtd.Format = DXGI_FORMAT_B8G8R8A8_UNORM; wtd.SampleDesc = { 1, 0 };
		wtd.Usage = D3D11_USAGE_DEFAULT; wtd.BindFlags = D3D11_BIND_SHADER_RESOURCE;
		D3D11_SUBRESOURCE_DATA wsd = { &white, 4, 0 };
		if (SUCCEEDED(r.dev->CreateTexture2D(&wtd, &wsd, &r.whiteTex))) {
			r.dev->CreateShaderResourceView(r.whiteTex.Get(), nullptr, &r.whiteSrv);
		}
	}

	float corners[12] = { -1,-1,  1,-1,  1,1,  -1,-1,  1,1,  -1,1 };
	D3D11_BUFFER_DESC qbd = {}; qbd.ByteWidth = sizeof(corners); qbd.BindFlags = D3D11_BIND_VERTEX_BUFFER;
	D3D11_SUBRESOURCE_DATA qsd = { corners, 0, 0 };
	r.dev->CreateBuffer(&qbd, &qsd, &r.quadVb);

	D3D11_BUFFER_DESC cbd = {}; cbd.ByteWidth = 80; cbd.Usage = D3D11_USAGE_DEFAULT; cbd.BindFlags = D3D11_BIND_CONSTANT_BUFFER;
	r.dev->CreateBuffer(&cbd, nullptr, &r.cb);

	D3D11_BUFFER_DESC dbd = {}; dbd.ByteWidth = 24 * sizeof(float); dbd.Usage = D3D11_USAGE_DYNAMIC;
	dbd.BindFlags = D3D11_BIND_VERTEX_BUFFER; dbd.CPUAccessFlags = D3D11_CPU_ACCESS_WRITE;
	r.dev->CreateBuffer(&dbd, nullptr, &r.dynVb);

	D3D11_BLEND_DESC bd = {};
	bd.RenderTarget[0].BlendEnable = TRUE;
	bd.RenderTarget[0].RenderTargetWriteMask = D3D11_COLOR_WRITE_ENABLE_ALL;
	bd.RenderTarget[0].SrcBlend = D3D11_BLEND_ONE; bd.RenderTarget[0].DestBlend = D3D11_BLEND_INV_SRC_ALPHA; bd.RenderTarget[0].BlendOp = D3D11_BLEND_OP_ADD;
	bd.RenderTarget[0].SrcBlendAlpha = D3D11_BLEND_ONE; bd.RenderTarget[0].DestBlendAlpha = D3D11_BLEND_INV_SRC_ALPHA; bd.RenderTarget[0].BlendOpAlpha = D3D11_BLEND_OP_ADD;
	r.dev->CreateBlendState(&bd, &r.blend);

	D3D11_RASTERIZER_DESC rd = {};
	rd.FillMode = D3D11_FILL_SOLID; rd.CullMode = D3D11_CULL_NONE; rd.DepthClipEnable = TRUE;
	r.dev->CreateRasterizerState(&rd, &r.raster);
	rd.ScissorEnable = TRUE;
	r.dev->CreateRasterizerState(&rd, &r.rasterScissor);

	D3D11_SAMPLER_DESC sd = {};
	sd.Filter = D3D11_FILTER_MIN_MAG_MIP_LINEAR;
	sd.AddressU = sd.AddressV = sd.AddressW = D3D11_TEXTURE_ADDRESS_CLAMP;
	sd.ComparisonFunc = D3D11_COMPARISON_NEVER;
	sd.MaxLOD = D3D11_FLOAT32_MAX;
	r.dev->CreateSamplerState(&sd, &r.sampler);
	return true;
}

static void DestroyBackground(RenderCtx& r) {
	r.bgSrv.Reset();
	r.bgTex.Reset();
	r.bgW = r.bgH = 0;
}

static bool UploadBackground(RenderCtx& r, const std::vector<uint32_t>& data, int w, int h) {
	DestroyBackground(r);
	if (w <= 0 || h <= 0 || (int)data.size() < w * h) return false;
	D3D11_TEXTURE2D_DESC td = {};
	td.Width = (UINT)w; td.Height = (UINT)h; td.MipLevels = 1; td.ArraySize = 1;
	td.Format = DXGI_FORMAT_B8G8R8A8_UNORM;
	td.SampleDesc = { 1, 0 };
	td.Usage = D3D11_USAGE_DEFAULT;
	td.BindFlags = D3D11_BIND_SHADER_RESOURCE;
	D3D11_SUBRESOURCE_DATA sd = { data.data(), (UINT)(w * 4), 0 };
	if (FAILED(r.dev->CreateTexture2D(&td, &sd, &r.bgTex))) return false;
	if (FAILED(r.dev->CreateShaderResourceView(r.bgTex.Get(), nullptr, &r.bgSrv))) return false;
	r.bgW = w; r.bgH = h;
	return true;
}

static void UploadLive(RenderCtx& r, const std::vector<float>& data) {
	int count = (int)(data.size() / 10);
	if (count <= 0) return;
	UINT bytes = (UINT)(data.size() * sizeof(float));
	if (bytes > (UINT)r.liveCap) {
		r.liveVb.Reset();
		UINT cap = 65536;
		while (cap < bytes) cap *= 2;
		D3D11_BUFFER_DESC bd = {};
		bd.ByteWidth = cap; bd.Usage = D3D11_USAGE_DYNAMIC;
		bd.BindFlags = D3D11_BIND_VERTEX_BUFFER; bd.CPUAccessFlags = D3D11_CPU_ACCESS_WRITE;
		if (FAILED(r.dev->CreateBuffer(&bd, nullptr, &r.liveVb))) { r.liveCap = 0; return; }
		r.liveCap = (int)cap;
	}
	D3D11_MAPPED_SUBRESOURCE ms;
	if (SUCCEEDED(r.ctx->Map(r.liveVb.Get(), 0, D3D11_MAP_WRITE_DISCARD, 0, &ms))) {
		std::memcpy(ms.pData, data.data(), bytes);
		r.ctx->Unmap(r.liveVb.Get(), 0);
	}
}

static void UploadInkTo(RenderCtx& r, ComPtr<ID3D11Buffer>& vb, int& capOut, const std::vector<float>& data) {
	int count = (int)(data.size() / 10);
	if (count <= 0) return;
	UINT bytes = (UINT)(data.size() * sizeof(float));
	if (bytes > (UINT)capOut) {
		vb.Reset();
		UINT cap = 65536;
		while (cap < bytes) cap *= 2;
		D3D11_BUFFER_DESC bd = {};
		bd.ByteWidth = cap; bd.Usage = D3D11_USAGE_DYNAMIC;
		bd.BindFlags = D3D11_BIND_VERTEX_BUFFER; bd.CPUAccessFlags = D3D11_CPU_ACCESS_WRITE;
		if (FAILED(r.dev->CreateBuffer(&bd, nullptr, &vb))) { capOut = 0; return; }
		capOut = (int)cap;
	}
	D3D11_MAPPED_SUBRESOURCE ms;
	if (SUCCEEDED(r.ctx->Map(vb.Get(), 0, D3D11_MAP_WRITE_DISCARD, 0, &ms))) {
		std::memcpy(ms.pData, data.data(), bytes);
		r.ctx->Unmap(vb.Get(), 0);
	}
}

static void UploadInk(RenderCtx& r, const std::vector<float>& data) {
	UploadInkTo(r, r.instVb, r.instCap, data);
}

static void UploadPaneBackground(RenderCtx& r, PaneGpu& g, const uint32_t* data, int w, int h) {
	g.bgSrv.Reset();
	g.bgTex.Reset();
	g.bgW = g.bgH = 0;
	D3D11_TEXTURE2D_DESC td = {};
	td.Width = (UINT)w; td.Height = (UINT)h; td.MipLevels = 1; td.ArraySize = 1;
	td.Format = DXGI_FORMAT_B8G8R8A8_UNORM;
	td.SampleDesc = { 1, 0 };
	td.Usage = D3D11_USAGE_DEFAULT;
	td.BindFlags = D3D11_BIND_SHADER_RESOURCE;
	D3D11_SUBRESOURCE_DATA sd = { data, (UINT)(w * 4), 0 };
	if (FAILED(r.dev->CreateTexture2D(&td, &sd, &g.bgTex))) return;
	if (FAILED(r.dev->CreateShaderResourceView(g.bgTex.Get(), nullptr, &g.bgSrv))) { g.bgTex.Reset(); return; }
	g.bgW = w; g.bgH = h;
}

// 把当前后缓冲（Present 前）回读到 capBuf，供 --wsdraw-check 做逐像素比对
static void CaptureBackBuffer(RenderCtx& r) {
	WsdCanvas* c = r.c;
	bool want = false;
	{
		std::lock_guard<std::mutex> lk(c->mtx);
		if (c->captureReq) { c->captureReq = false; want = true; }
	}
	if (!want || !r.back || !r.dev || r.width <= 0 || r.height <= 0) return;
	if (!r.capStaging || r.capStagingW != r.width || r.capStagingH != r.height) {
		r.capStaging.Reset();
		D3D11_TEXTURE2D_DESC td = {};
		td.Width = (UINT)r.width; td.Height = (UINT)r.height; td.MipLevels = 1; td.ArraySize = 1;
		td.Format = DXGI_FORMAT_B8G8R8A8_UNORM; td.SampleDesc = { 1, 0 };
		td.Usage = D3D11_USAGE_STAGING; td.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
		if (FAILED(r.dev->CreateTexture2D(&td, nullptr, &r.capStaging))) return;
		r.capStagingW = r.width; r.capStagingH = r.height;
	}
	r.ctx->CopyResource(r.capStaging.Get(), r.back.Get());
	D3D11_MAPPED_SUBRESOURCE ms;
	if (FAILED(r.ctx->Map(r.capStaging.Get(), 0, D3D11_MAP_READ, 0, &ms))) return;
	std::vector<uint8_t> out((size_t)r.width * r.height * 4);
	for (int y = 0; y < r.height; y++) {
		std::memcpy(out.data() + (size_t)y * r.width * 4, (const uint8_t*)ms.pData + (size_t)y * ms.RowPitch, (size_t)r.width * 4);
	}
	r.ctx->Unmap(r.capStaging.Get(), 0);
	{
		std::lock_guard<std::mutex> lk(c->capMtx);
		c->capBuf.swap(out);
		c->capW = r.width; c->capH = r.height;
		c->capReady = true;
	}
}

// 拉取实时层新版本（单页/多窗格共用）
static void PullLiveForFrame(RenderCtx& r, double* outPendingArr, double* outPendingSample) {
	WsdCanvas* c = r.c;
	double pa = 0, ps = 0;
	std::lock_guard<std::mutex> lk(c->liveMtx);
	if (c->liveVersion != r.liveVer) {
		r.liveScratch = c->live;
		r.liveVer = c->liveVersion;
		r.liveInstCount = (int)(r.liveScratch.size() / 10);
		if (r.liveInstCount > 0) UploadLive(r, r.liveScratch);
		if (c->livePendingArrMs > 0) {
			pa = c->livePendingArrMs;
			ps = c->livePendingSampleMs;
			c->livePendingArrMs = 0;
			c->livePendingSampleMs = 0;
		}
	}
	*outPendingArr = pa;
	*outPendingSample = ps;
}

// 输入→成帧延迟：只在本帧拉到了新输入时统计（没有新输入的帧不算延迟）
static void RecordLiveLatency(RenderCtx& r, double livePendingArr, double livePendingSample) {
	WsdCanvas* c = r.c;
	if (livePendingArr <= 0) return;
	double now = NowMs() - c->inT0;
	double latArr = now - livePendingArr;
	if (latArr < 0) latArr = 0;
	double lat = now - livePendingSample;
	if (lat < 0) lat = 0;
	c->liveLatArrLast = latArr;
	c->liveLatLast = lat;
	if (latArr > c->liveLatArrMax.load()) c->liveLatArrMax = latArr;
	if (lat > c->liveLatMax.load()) c->liveLatMax = lat;
	c->liveFrames++;
	{
		double gap = r.lastLatMs > 0 ? now - r.lastLatMs : 0;
		std::lock_guard<std::mutex> lk(c->trMtx);
		if (c->tr.size() < 8000) {
			c->tr.push_back((float)latArr);
			c->tr.push_back((float)lat);
			c->tr.push_back((float)gap);
			c->tr.push_back((float)r.liveInstCount);
		}
	}
	r.lastLatMs = now;
}

// 橡皮光标环（屏幕像素坐标，调用方负责已设置好裁剪/目标）
static void DrawEraserRing(RenderCtx& r, float cx, float cy, float rad) {
	if (!r.ringVs || !r.ringPs || !r.quadLayout || rad <= 0.5f) return;
	struct { float p0[4]; float p1[4]; float p2[4]; float screen[4]; } u;
	float w = rad * 0.08f;
	if (w < 1.5f) w = 1.5f;
	if (w > rad * 0.5f) w = rad * 0.5f;
	u.p0[0] = cx; u.p0[1] = cy; u.p0[2] = rad; u.p0[3] = w;
	u.p1[0] = 0.63f; u.p1[1] = 0.79f; u.p1[2] = 1.0f; u.p1[3] = 0.125f;
	u.p2[0] = 1.0f; u.p2[1] = 1.0f; u.p2[2] = 1.0f; u.p2[3] = 0.85f;
	u.screen[0] = 1.f / (float)r.width; u.screen[1] = 1.f / (float)r.height; u.screen[2] = 0; u.screen[3] = 0;
	r.ctx->UpdateSubresource(r.cb.Get(), 0, nullptr, &u, 0, 0);
	UINT stride = 8, off = 0;
	ID3D11Buffer* vb[] = { r.quadVb.Get() };
	r.ctx->IASetInputLayout(r.quadLayout.Get());
	r.ctx->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
	r.ctx->IASetVertexBuffers(0, 1, vb, &stride, &off);
	r.ctx->VSSetShader(r.ringVs.Get(), nullptr, 0);
	r.ctx->PSSetShader(r.ringPs.Get(), nullptr, 0);
	r.ctx->OMSetBlendState(r.blend.Get(), nullptr, 0xFFFFFFFF);
	r.ctx->Draw(6, 0);
}

// 多窗格渲染：清整窗为分割线色 → 逐窗格填充底色、绘制场景四边形、已提交墨迹与实时笔画
// （每窗格独立视图、纹理、实例缓冲；用 scissor 裁剪到窗格矩形；视图平移加窗格原点偏移，着色器无需改动）
static void RenderPanes(RenderCtx& r) {
	WsdCanvas* c = r.c;
	unsigned divider = 0xFF8E98A8u;
	int pcount = 0;
	{
		std::lock_guard<std::mutex> lk(c->mtx);
		pcount = c->paneCount;
		if (pcount > kMaxPanes) pcount = kMaxPanes;
		divider = c->dividerArgb;
	}
	float dc[4] = { ((divider >> 16) & 255) / 255.f, ((divider >> 8) & 255) / 255.f, (divider & 255) / 255.f, ((divider >> 24) & 255) / 255.f };
	r.ctx->OMSetRenderTargets(1, r.rtv.GetAddressOf(), nullptr);
	D3D11_VIEWPORT vp = { 0, 0, (float)r.width, (float)r.height, 0, 1 };
	r.ctx->RSSetViewports(1, &vp);
	r.ctx->RSSetState(r.rasterScissor.Get());
	r.ctx->ClearRenderTargetView(r.rtv.Get(), dc);
	ID3D11Buffer* cbs[] = { r.cb.Get() };
	r.ctx->VSSetConstantBuffers(0, 1, cbs);
	r.ctx->PSSetConstantBuffers(0, 1, cbs);
	ID3D11SamplerState* smp[] = { r.sampler.Get() };
	r.ctx->PSSetSamplers(0, 1, smp);
	double livePendingArr = 0, livePendingSample = 0;
	PullLiveForFrame(r, &livePendingArr, &livePendingSample);
	int livePane = -1;
	{
		std::lock_guard<std::mutex> lk(c->mtx);
		livePane = c->livePane;
		for (int i = 0; i < pcount; i++) {
			WsdPane& p = c->panes[i];
			PaneGpu& g = r.paneGpu[i];
			int x0 = p.x, y0 = p.y, x1 = p.x + p.w, y1 = p.y + p.h;
			if (p.w <= 0 || p.h <= 0) { g.inkCount = 0; continue; }
			int cx0 = x0 < 0 ? 0 : x0, cy0 = y0 < 0 ? 0 : y0;
			int cx1 = x1 > r.width ? r.width : x1, cy1 = y1 > r.height ? r.height : y1;
			if (cx1 <= cx0 || cy1 <= cy0) { g.inkCount = 0; continue; }
			if (p.bgDirty) {
				if (p.bgW > 0 && p.bgH > 0 && (int)p.bg.size() >= p.bgW * p.bgH) UploadPaneBackground(r, g, p.bg.data(), p.bgW, p.bgH);
				else { g.bgSrv.Reset(); g.bgTex.Reset(); g.bgW = g.bgH = 0; }
				p.bgDirty = false;
			}
			if (p.inkVersion != g.inkVer) {
				size_t total = p.ink.size();
				g.inkCount = (int)(total / 10);
				size_t startF = g.uploadedFloats & ~(size_t)1;
				bool tailOnly = p.inkIncremental && g.instVb && total > g.uploadedFloats && startF <= g.uploadedFloats && (total * 4) <= (size_t)g.instCap;
				if (tailOnly) {
					UINT off = (UINT)(startF * 4);
					D3D11_MAPPED_SUBRESOURCE ms;
					if (SUCCEEDED(r.ctx->Map(g.instVb.Get(), 0, D3D11_MAP_WRITE_NO_OVERWRITE, 0, &ms))) {
						std::memcpy((uint8_t*)ms.pData + off, p.ink.data() + startF, (total - startF) * 4);
						r.ctx->Unmap(g.instVb.Get(), 0);
					}
				} else if (total > 0) {
					g.inkScratch = p.ink;
					UploadInkTo(r, g.instVb, g.instCap, g.inkScratch);
				}
				g.uploadedFloats = total;
				g.inkVer = p.inkVersion;
				p.uploadedVer = p.inkVersion;
				p.inkIncremental = false;
			}
			D3D11_RECT sr = { cx0, cy0, cx1, cy1 };
			r.ctx->RSSetScissorRects(1, &sr);
			unsigned bd = p.backdropArgb;
			float ox = (float)p.x, oy = (float)p.y;
			// 1) 窗格底色：白纹理 × 底色（全等矩形填充）
			if (r.dynVb && r.quadLayout && r.quadVs && r.quadPs && r.whiteSrv) {
				float bx0 = (float)x0, by0 = (float)y0, bx1 = (float)x1, by1 = (float)y1;
				float bq[24] = { bx0, by0, 0, 0, bx1, by0, 0, 0, bx1, by1, 0, 0, bx0, by0, 0, 0, bx1, by1, 0, 0, bx0, by1, 0, 0 };
				struct { float row0[4]; float row1[4]; float screen[4]; float img[4]; float tint[4]; } bu;
				bu.row0[0] = 1; bu.row0[1] = 0; bu.row0[2] = 0; bu.row0[3] = 0;
				bu.row1[0] = 0; bu.row1[1] = 1; bu.row1[2] = 0; bu.row1[3] = 0;
				bu.screen[0] = 1.f / (float)r.width; bu.screen[1] = 1.f / (float)r.height; bu.screen[2] = 0; bu.screen[3] = 0;
				bu.img[0] = 1; bu.img[1] = 1; bu.img[2] = 0; bu.img[3] = 0;
				bu.tint[0] = ((bd >> 16) & 255) / 255.f; bu.tint[1] = ((bd >> 8) & 255) / 255.f; bu.tint[2] = (bd & 255) / 255.f; bu.tint[3] = 1.f;
				r.ctx->UpdateSubresource(r.cb.Get(), 0, nullptr, &bu, 0, 0);
				D3D11_MAPPED_SUBRESOURCE ms;
				if (SUCCEEDED(r.ctx->Map(r.dynVb.Get(), 0, D3D11_MAP_WRITE_DISCARD, 0, &ms))) {
					std::memcpy(ms.pData, bq, sizeof(bq));
					r.ctx->Unmap(r.dynVb.Get(), 0);
					UINT stride = 16, off = 0;
					ID3D11Buffer* vb[] = { r.dynVb.Get() };
					r.ctx->IASetInputLayout(r.quadLayout.Get());
					r.ctx->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
					r.ctx->IASetVertexBuffers(0, 1, vb, &stride, &off);
					r.ctx->VSSetShader(r.quadVs.Get(), nullptr, 0);
					r.ctx->PSSetShader(r.quadPs.Get(), nullptr, 0);
					r.ctx->OMSetBlendState(nullptr, nullptr, 0xFFFFFFFF);
					ID3D11ShaderResourceView* srv[] = { r.whiteSrv.Get() };
					r.ctx->PSSetShaderResources(0, 1, srv);
					r.ctx->Draw(6, 0);
				}
			}
			// 2) 场景四边形（纸面 + 图片）
			if (p.sceneFlags != 0 && r.dynVb && r.quadLayout && r.quadVs && r.quadPs) {
				struct { float row0[4]; float row1[4]; float screen[4]; float img[4]; float tint[4]; } qu;
				qu.row0[0] = p.view[0]; qu.row0[1] = p.view[1]; qu.row0[2] = p.view[4] + ox; qu.row0[3] = 0;
				qu.row1[0] = p.view[2]; qu.row1[1] = p.view[3]; qu.row1[2] = p.view[5] + oy; qu.row1[3] = 0;
				qu.screen[0] = 1.f / (float)r.width; qu.screen[1] = 1.f / (float)r.height; qu.screen[2] = 0; qu.screen[3] = 0;
				qu.img[0] = g.bgW > 0 ? (float)g.bgW : 1.f; qu.img[1] = g.bgH > 0 ? (float)g.bgH : 1.f; qu.img[2] = 0; qu.img[3] = 0;
				auto drawQuad = [&](const float* verts, ID3D11ShaderResourceView* tex, float tr, float tg, float tb, float ta) {
					qu.tint[0] = tr; qu.tint[1] = tg; qu.tint[2] = tb; qu.tint[3] = ta;
					r.ctx->UpdateSubresource(r.cb.Get(), 0, nullptr, &qu, 0, 0);
					D3D11_MAPPED_SUBRESOURCE ms;
					if (SUCCEEDED(r.ctx->Map(r.dynVb.Get(), 0, D3D11_MAP_WRITE_DISCARD, 0, &ms))) {
						std::memcpy(ms.pData, verts, 24 * sizeof(float));
						r.ctx->Unmap(r.dynVb.Get(), 0);
						UINT stride = 16, off = 0;
						ID3D11Buffer* vb[] = { r.dynVb.Get() };
						r.ctx->IASetInputLayout(r.quadLayout.Get());
						r.ctx->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
						r.ctx->IASetVertexBuffers(0, 1, vb, &stride, &off);
						r.ctx->VSSetShader(r.quadVs.Get(), nullptr, 0);
						r.ctx->PSSetShader(r.quadPs.Get(), nullptr, 0);
						r.ctx->OMSetBlendState(nullptr, nullptr, 0xFFFFFFFF);
						ID3D11ShaderResourceView* srv[] = { tex };
						r.ctx->PSSetShaderResources(0, 1, srv);
						r.ctx->Draw(6, 0);
					}
				};
				if (p.sceneFlags & 1) {
					unsigned a = p.paperArgb;
					drawQuad(p.paper, r.whiteSrv.Get(), ((a >> 16) & 255) / 255.f, ((a >> 8) & 255) / 255.f, (a & 255) / 255.f, 1.f);
				}
				if ((p.sceneFlags & 2) && g.bgSrv) {
					drawQuad(p.image, g.bgSrv.Get(), 1.f, 1.f, 1.f, 1.f);
				}
			}
			// 3) 墨迹（已提交 + 实时）
			bool needInk = g.inkCount > 0 && g.instVb && r.inkLayout && r.inkVs && r.inkPs;
			bool needLive = livePane == i && r.liveInstCount > 0 && r.liveVb && r.inkLayout && r.inkVs && r.inkPs;
			if (needInk || needLive) {
				struct { float row0[4]; float row1[4]; float screen[4]; float img[4]; } iu;
				iu.row0[0] = p.view[0]; iu.row0[1] = p.view[1]; iu.row0[2] = p.view[4] + ox; iu.row0[3] = 0;
				iu.row1[0] = p.view[2]; iu.row1[1] = p.view[3]; iu.row1[2] = p.view[5] + oy; iu.row1[3] = 0;
				iu.screen[0] = 1.f / (float)r.width; iu.screen[1] = 1.f / (float)r.height; iu.screen[2] = 0; iu.screen[3] = 0;
				iu.img[0] = 1.f; iu.img[1] = 1.f; iu.img[2] = 0; iu.img[3] = 0;
				r.ctx->UpdateSubresource(r.cb.Get(), 0, nullptr, &iu, 0, 0);
				r.ctx->IASetInputLayout(r.inkLayout.Get());
				r.ctx->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
				r.ctx->VSSetShader(r.inkVs.Get(), nullptr, 0);
				r.ctx->PSSetShader(r.inkPs.Get(), nullptr, 0);
				r.ctx->OMSetBlendState(r.blend.Get(), nullptr, 0xFFFFFFFF);
				UINT strides[2] = { 8, 40 };
				UINT offsets[2] = { 0, 0 };
				if (needInk) {
					ID3D11Buffer* vbs[2] = { r.quadVb.Get(), g.instVb.Get() };
					r.ctx->IASetVertexBuffers(0, 2, vbs, strides, offsets);
					r.ctx->DrawInstanced(6, (UINT)g.inkCount, 0, 0);
				}
				if (needLive) {
					ID3D11Buffer* vbs[2] = { r.quadVb.Get(), r.liveVb.Get() };
					r.ctx->IASetVertexBuffers(0, 2, vbs, strides, offsets);
					r.ctx->DrawInstanced(6, (UINT)r.liveInstCount, 0, 0);
				}
			}
			if (c->erCursorPane == i && c->erCursorR > 0.5f) {
				DrawEraserRing(r, c->erCursorX, c->erCursorY, c->erCursorR);
			} else if (c->hoverOn && c->hoverRadius > 0.5f && c->hoverPane == i) {
				DrawEraserRing(r, c->hoverX, c->hoverY, c->hoverRadius);
			}
		}
	}
	RecordLiveLatency(r, livePendingArr, livePendingSample);
	CaptureBackBuffer(r);
}

static void RenderFrame(RenderCtx& r) {
	WsdCanvas* c = r.c;
	int instCount = 0;
	{
		int pc = 0;
		{ std::lock_guard<std::mutex> lk(c->mtx); pc = c->paneCount; }
		if (pc > 0) { RenderPanes(r); return; }
	}
	// 拉取最新视图与背景
	{
		std::lock_guard<std::mutex> lk(c->mtx);
		std::memcpy(c->rView, c->view, sizeof(c->view));
		if (c->bgDirty) {
			bool ok = UploadBackground(r, c->bg, c->bgW, c->bgH);
			c->bgDirty = false;
			c->bgUploaded = ok;
		}
		if (c->sceneDirty) {
			r.rSceneMode = c->sceneMode;
			r.rSceneFlags = c->sceneFlags;
			r.rPaperArgb = c->scenePaperArgb;
			std::memcpy(r.rPaper, c->scenePaper, sizeof(r.rPaper));
			std::memcpy(r.rImage, c->sceneImage, sizeof(r.rImage));
			c->sceneDirty = false;
		}
		if (c->inkVersion != r.inkVer) {
			double t0 = NowMs();
			size_t total = c->ink.size();
			r.inkInstCount = (int)(total / 10);
			// 追加时只传新增尾部（起始实例对齐到偶数，即 80 字节，满足 Map 偏移 16 字节对齐）
			size_t startF = r.uploadedFloats & ~(size_t)1;
			bool tailOnly = c->inkIncremental && r.instVb && total > r.uploadedFloats && startF <= r.uploadedFloats
				&& (total * 4) <= (size_t)r.instCap;
			if (tailOnly) {
				UINT off = (UINT)(startF * 4);
				D3D11_MAPPED_SUBRESOURCE ms;
				if (SUCCEEDED(r.ctx->Map(r.instVb.Get(), 0, D3D11_MAP_WRITE_NO_OVERWRITE, 0, &ms))) {
					std::memcpy((uint8_t*)ms.pData + off, c->ink.data() + startF, (total - startF) * 4);
					r.ctx->Unmap(r.instVb.Get(), 0);
				}
			} else if (total > 0) {
				r.inkScratch = c->ink;
				UploadInk(r, r.inkScratch);
			}
			r.uploadedFloats = total;
			r.inkVer = c->inkVersion;
			c->uploadedVer = c->inkVersion;
			c->inkIncremental = false;
			c->inkUploadMs = NowMs() - t0;
		}
		instCount = r.inkInstCount;
	}
	// 常量
	struct { float row0[4]; float row1[4]; float screen[4]; float img[4]; } u;
	u.row0[0] = c->rView[0]; u.row0[1] = c->rView[1]; u.row0[2] = c->rView[4]; u.row0[3] = 0;
	u.row1[0] = c->rView[2]; u.row1[1] = c->rView[3]; u.row1[2] = c->rView[5]; u.row1[3] = 0;
	u.screen[0] = 1.f / (float)r.width; u.screen[1] = 1.f / (float)r.height; u.screen[2] = 0; u.screen[3] = 0;
	u.img[0] = r.bgW > 0 ? (float)r.bgW : 1.f; u.img[1] = r.bgH > 0 ? (float)r.bgH : 1.f; u.img[2] = 0; u.img[3] = 0;
	r.ctx->UpdateSubresource(r.cb.Get(), 0, nullptr, &u, 0, 0);

	uint32_t argb = 0;
	{
		std::lock_guard<std::mutex> lk(c->mtx);
		argb = c->clearArgb;
	}
	float cl[4] = { ((argb >> 16) & 255) / 255.f, ((argb >> 8) & 255) / 255.f, (argb & 255) / 255.f, ((argb >> 24) & 255) / 255.f };
	r.ctx->OMSetRenderTargets(1, r.rtv.GetAddressOf(), nullptr);
	D3D11_VIEWPORT vp = { 0, 0, (float)r.width, (float)r.height, 0, 1 };
	r.ctx->RSSetViewports(1, &vp);
	r.ctx->RSSetState(r.raster.Get());
	r.ctx->ClearRenderTargetView(r.rtv.Get(), cl);

	ID3D11Buffer* cbs[] = { r.cb.Get() };
	r.ctx->VSSetConstantBuffers(0, 1, cbs);

	if (r.rSceneMode && r.dynVb && r.quadLayout && r.quadVs && r.quadPs && r.whiteSrv) {
		// 场景四边形：纸面（白纹理 × 纸色）+ 图片（默认背景纹理）
		struct { float row0[4]; float row1[4]; float screen[4]; float img[4]; float tint[4]; } qu;
		qu.row0[0] = c->rView[0]; qu.row0[1] = c->rView[1]; qu.row0[2] = c->rView[4]; qu.row0[3] = 0;
		qu.row1[0] = c->rView[2]; qu.row1[1] = c->rView[3]; qu.row1[2] = c->rView[5]; qu.row1[3] = 0;
		qu.screen[0] = 1.f / (float)r.width; qu.screen[1] = 1.f / (float)r.height; qu.screen[2] = 0; qu.screen[3] = 0;
		qu.img[0] = r.bgW > 0 ? (float)r.bgW : 1.f; qu.img[1] = r.bgH > 0 ? (float)r.bgH : 1.f; qu.img[2] = 0; qu.img[3] = 0;
		r.ctx->PSSetConstantBuffers(0, 1, cbs);
		auto drawQuad = [&](const float* verts, ID3D11ShaderResourceView* tex, float tr, float tg, float tb, float ta) {
			qu.tint[0] = tr; qu.tint[1] = tg; qu.tint[2] = tb; qu.tint[3] = ta;
			r.ctx->UpdateSubresource(r.cb.Get(), 0, nullptr, &qu, 0, 0);
			D3D11_MAPPED_SUBRESOURCE ms;
			if (SUCCEEDED(r.ctx->Map(r.dynVb.Get(), 0, D3D11_MAP_WRITE_DISCARD, 0, &ms))) {
				std::memcpy(ms.pData, verts, 24 * sizeof(float));
				r.ctx->Unmap(r.dynVb.Get(), 0);
				UINT stride = 16, off = 0;
				ID3D11Buffer* vb[] = { r.dynVb.Get() };
				r.ctx->IASetInputLayout(r.quadLayout.Get());
				r.ctx->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
				r.ctx->IASetVertexBuffers(0, 1, vb, &stride, &off);
				r.ctx->VSSetShader(r.quadVs.Get(), nullptr, 0);
				r.ctx->PSSetShader(r.quadPs.Get(), nullptr, 0);
				r.ctx->OMSetBlendState(nullptr, nullptr, 0xFFFFFFFF);
				ID3D11ShaderResourceView* srv[] = { tex };
				r.ctx->PSSetShaderResources(0, 1, srv);
				ID3D11SamplerState* smp[] = { r.sampler.Get() };
				r.ctx->PSSetSamplers(0, 1, smp);
				r.ctx->Draw(6, 0);
			}
		};
		if (r.rSceneFlags & 1) {
			unsigned a = r.rPaperArgb;
			drawQuad(r.rPaper, r.whiteSrv.Get(), ((a >> 16) & 255) / 255.f, ((a >> 8) & 255) / 255.f, (a & 255) / 255.f, 1.f);
		}
		if ((r.rSceneFlags & 2) && r.bgSrv) {
			drawQuad(r.rImage, r.bgSrv.Get(), 1.f, 1.f, 1.f, 1.f);
		}
		// 恢复 64 字节视图常量布局（旧背景/墨迹管线共用前 64 字节，不受影响）
	}

	if (!r.rSceneMode && r.bgSrv && r.bgW > 0 && r.bgH > 0 && r.dynVb) {
		float quad[12] = { 0, 0,  (float)r.bgW, 0,  (float)r.bgW, (float)r.bgH,  0, 0,  (float)r.bgW, (float)r.bgH,  0, (float)r.bgH };
		D3D11_MAPPED_SUBRESOURCE ms;
		if (SUCCEEDED(r.ctx->Map(r.dynVb.Get(), 0, D3D11_MAP_WRITE_DISCARD, 0, &ms))) {
			std::memcpy(ms.pData, quad, sizeof(quad));
			r.ctx->Unmap(r.dynVb.Get(), 0);
			UINT stride = 8, off = 0;
			ID3D11Buffer* vb[] = { r.dynVb.Get() };
			r.ctx->IASetInputLayout(r.bgLayout.Get());
			r.ctx->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
			r.ctx->IASetVertexBuffers(0, 1, vb, &stride, &off);
			r.ctx->VSSetShader(r.bgVs.Get(), nullptr, 0);
			r.ctx->PSSetShader(r.bgPs.Get(), nullptr, 0);
			r.ctx->OMSetBlendState(nullptr, nullptr, 0xFFFFFFFF);
			ID3D11ShaderResourceView* srv[] = { r.bgSrv.Get() };
			r.ctx->PSSetShaderResources(0, 1, srv);
			ID3D11SamplerState* smp[] = { r.sampler.Get() };
			r.ctx->PSSetSamplers(0, 1, smp);
			r.ctx->Draw(6, 0);
		}
	}

	// 实时层：拉取当前笔画
	double livePendingArr = 0, livePendingSample = 0;
	PullLiveForFrame(r, &livePendingArr, &livePendingSample);

	// 已提交墨迹：胶囊 SDF 实例化带渲染（预乘混合，叠加在页面之上）
	if (instCount > 0 && r.instVb && r.inkLayout && r.inkVs && r.inkPs) {
		ID3D11Buffer* vbs[2] = { r.quadVb.Get(), r.instVb.Get() };
		UINT strides[2] = { 8, 40 };
		UINT offsets[2] = { 0, 0 };
		r.ctx->IASetInputLayout(r.inkLayout.Get());
		r.ctx->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
		r.ctx->IASetVertexBuffers(0, 2, vbs, strides, offsets);
		r.ctx->VSSetShader(r.inkVs.Get(), nullptr, 0);
		r.ctx->PSSetShader(r.inkPs.Get(), nullptr, 0);
		r.ctx->OMSetBlendState(r.blend.Get(), nullptr, 0xFFFFFFFF);
		r.ctx->DrawInstanced(6, (UINT)instCount, 0, 0);
	}
	// 实时层：当前笔画（同一管线、同样的预乘混合）
	if (r.liveInstCount > 0 && r.liveVb && r.inkLayout && r.inkVs && r.inkPs) {
		ID3D11Buffer* vbs[2] = { r.quadVb.Get(), r.liveVb.Get() };
		UINT strides[2] = { 8, 40 };
		UINT offsets[2] = { 0, 0 };
		r.ctx->IASetInputLayout(r.inkLayout.Get());
		r.ctx->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
		r.ctx->IASetVertexBuffers(0, 2, vbs, strides, offsets);
		r.ctx->VSSetShader(r.inkVs.Get(), nullptr, 0);
		r.ctx->PSSetShader(r.inkPs.Get(), nullptr, 0);
		r.ctx->OMSetBlendState(r.blend.Get(), nullptr, 0xFFFFFFFF);
		r.ctx->DrawInstanced(6, (UINT)r.liveInstCount, 0, 0);
	}
	{
		int cp = -2; float cxr = 0, cyr = 0, cr = 0;
		bool hov = false; float hx = 0, hy = 0, hr = 0;
		{
			std::lock_guard<std::mutex> lk(c->mtx);
			cp = c->erCursorPane; cxr = c->erCursorX; cyr = c->erCursorY; cr = c->erCursorR;
			if (c->hoverOn && c->hoverRadius > 0.5f) { hov = true; hx = c->hoverX; hy = c->hoverY; hr = c->hoverRadius; }
		}
		if (cp == -1 && cr > 0.5f) DrawEraserRing(r, cxr, cyr, cr);
		else if (hov) DrawEraserRing(r, hx, hy, hr);
	}
	RecordLiveLatency(r, livePendingArr, livePendingSample);
	CaptureBackBuffer(r);
}

// 预热墨迹管线：第一次 DrawInstanced 会触发驱动延迟编译/分配管线状态（实测首笔实时笔画多出 ~30ms），
// 在渲染线程就绪前用 1 个透明页外实例走一遍完整墨迹管线并 Present 一帧，之后第一笔不再卡。
static void WarmupInk(RenderCtx& r) {
	float dummy[10] = { -200.f, -200.f, -200.f, -200.f, 2.f, 2.f, 0.f, 0.f, 0.f, 0.f };
	std::vector<float> v(dummy, dummy + 10);
	if (!r.instVb) UploadInk(r, v);
	if (!r.liveVb) UploadLive(r, v);
	if (!r.instVb || !r.liveVb) return;
	struct { float row0[4]; float row1[4]; float screen[4]; float img[4]; } u;
	u.row0[0] = 1; u.row0[1] = 0; u.row0[2] = 0; u.row0[3] = 0;
	u.row1[0] = 0; u.row1[1] = 1; u.row1[2] = 0; u.row1[3] = 0;
	u.screen[0] = 1.f / (float)r.width; u.screen[1] = 1.f / (float)r.height; u.screen[2] = 0; u.screen[3] = 0;
	u.img[0] = 1; u.img[1] = 1; u.img[2] = 0; u.img[3] = 0;
	r.ctx->UpdateSubresource(r.cb.Get(), 0, nullptr, &u, 0, 0);
	r.ctx->OMSetRenderTargets(1, r.rtv.GetAddressOf(), nullptr);
	D3D11_VIEWPORT vp = { 0, 0, (float)r.width, (float)r.height, 0, 1 };
	r.ctx->RSSetViewports(1, &vp);
	r.ctx->RSSetState(r.raster.Get());
	float cl[4] = { 0.07f, 0.09f, 0.13f, 1.f };
	r.ctx->ClearRenderTargetView(r.rtv.Get(), cl);
	ID3D11Buffer* cbs[] = { r.cb.Get() };
	r.ctx->VSSetConstantBuffers(0, 1, cbs);
	UINT strides[2] = { 8, 40 };
	UINT offsets[2] = { 0, 0 };
	ID3D11Buffer* vbs[2] = { r.quadVb.Get(), r.instVb.Get() };
	r.ctx->IASetInputLayout(r.inkLayout.Get());
	r.ctx->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
	r.ctx->IASetVertexBuffers(0, 2, vbs, strides, offsets);
	r.ctx->VSSetShader(r.inkVs.Get(), nullptr, 0);
	r.ctx->PSSetShader(r.inkPs.Get(), nullptr, 0);
	r.ctx->OMSetBlendState(r.blend.Get(), nullptr, 0xFFFFFFFF);
	r.ctx->DrawInstanced(6, 1, 0, 0);
	vbs[1] = r.liveVb.Get();
	r.ctx->IASetVertexBuffers(0, 2, vbs, strides, offsets);
	r.ctx->DrawInstanced(6, 1, 0, 0);
	r.sc->Present(1, 0);
	r.inkInstCount = 0;
	r.liveInstCount = 0;
	r.uploadedFloats = 0;
	r.liveVer = 0;
}

// 离屏渲染：白底（可带纸面/图片/墨迹实例）按给定视图渲染到指定尺寸位图并回读 BGRA
static void ProcessOffscreen(RenderCtx& r) {
	WsdCanvas* c = r.c;
	int w = 0, h = 0, flags = 0, bgW = 0, bgH = 0, inkCount = 0;
	unsigned paperArgb = 0xFFFFFFFFu;
	float view[6], paper[24], image[24];
	std::vector<uint32_t> bg;
	std::vector<float> ink;
	{
		std::lock_guard<std::mutex> lk(c->offMtx);
		if (!c->offReq) return;
		c->offReq = false;
		w = c->offW; h = c->offH; flags = c->offFlags; paperArgb = c->offPaperArgb;
		bgW = c->offBgW; bgH = c->offBgH; inkCount = c->offInkCount;
		std::memcpy(view, c->offView, sizeof(view));
		std::memcpy(paper, c->offPaper, sizeof(paper));
		std::memcpy(image, c->offImage, sizeof(image));
		bg = c->offBg;
		ink = c->offInk;
	}
	std::vector<uint8_t> out;
	bool ok = false;
	if (w > 0 && h > 0 && (long long)w * h <= 24000000LL && r.dev && r.ctx) {
		ComPtr<ID3D11Texture2D> tex;
		ComPtr<ID3D11RenderTargetView> rtv;
		D3D11_TEXTURE2D_DESC td = {};
		td.Width = (UINT)w; td.Height = (UINT)h; td.MipLevels = 1; td.ArraySize = 1;
		td.Format = DXGI_FORMAT_B8G8R8A8_UNORM; td.SampleDesc = { 1, 0 };
		td.Usage = D3D11_USAGE_DEFAULT; td.BindFlags = D3D11_BIND_RENDER_TARGET;
		if (SUCCEEDED(r.dev->CreateTexture2D(&td, nullptr, &tex)) && SUCCEEDED(r.dev->CreateRenderTargetView(tex.Get(), nullptr, &rtv))) {
			ComPtr<ID3D11Texture2D> bgt;
			ComPtr<ID3D11ShaderResourceView> bgs;
			if ((flags & 2) && bgW > 0 && bgH > 0 && (int)bg.size() >= bgW * bgH) {
				D3D11_TEXTURE2D_DESC bd = {};
				bd.Width = (UINT)bgW; bd.Height = (UINT)bgH; bd.MipLevels = 1; bd.ArraySize = 1;
				bd.Format = DXGI_FORMAT_B8G8R8A8_UNORM; bd.SampleDesc = { 1, 0 };
				bd.Usage = D3D11_USAGE_DEFAULT; bd.BindFlags = D3D11_BIND_SHADER_RESOURCE;
				D3D11_SUBRESOURCE_DATA sd = { bg.data(), (UINT)(bgW * 4), 0 };
				if (SUCCEEDED(r.dev->CreateTexture2D(&bd, &sd, &bgt))) r.dev->CreateShaderResourceView(bgt.Get(), nullptr, &bgs);
			}
			ComPtr<ID3D11Buffer> inkVb;
			int inkInst = inkCount;
			if (inkInst > 0 && (int)ink.size() >= inkInst * 10) {
				UINT bytes = (UINT)(ink.size() * sizeof(float));
				D3D11_BUFFER_DESC ibd = {};
				ibd.ByteWidth = bytes; ibd.Usage = D3D11_USAGE_DYNAMIC;
				ibd.BindFlags = D3D11_BIND_VERTEX_BUFFER; ibd.CPUAccessFlags = D3D11_CPU_ACCESS_WRITE;
				if (SUCCEEDED(r.dev->CreateBuffer(&ibd, nullptr, &inkVb))) {
					D3D11_MAPPED_SUBRESOURCE ms;
					if (SUCCEEDED(r.ctx->Map(inkVb.Get(), 0, D3D11_MAP_WRITE_DISCARD, 0, &ms))) {
						std::memcpy(ms.pData, ink.data(), bytes);
						r.ctx->Unmap(inkVb.Get(), 0);
					} else inkInst = 0;
				} else inkInst = 0;
			} else inkInst = 0;
			r.ctx->OMSetRenderTargets(1, rtv.GetAddressOf(), nullptr);
			D3D11_VIEWPORT vp = { 0, 0, (float)w, (float)h, 0, 1 };
			r.ctx->RSSetViewports(1, &vp);
			r.ctx->RSSetState(r.raster.Get());
			float white[4] = { 1, 1, 1, 1 };
			r.ctx->ClearRenderTargetView(rtv.Get(), white);
			ID3D11Buffer* cbs[] = { r.cb.Get() };
			r.ctx->VSSetConstantBuffers(0, 1, cbs);
			r.ctx->PSSetConstantBuffers(0, 1, cbs);
			ID3D11SamplerState* smp[] = { r.sampler.Get() };
			r.ctx->PSSetSamplers(0, 1, smp);
			if (flags != 0 && r.dynVb && r.quadLayout && r.quadVs && r.quadPs) {
				struct { float row0[4]; float row1[4]; float screen[4]; float img[4]; float tint[4]; } qu;
				qu.row0[0] = view[0]; qu.row0[1] = view[1]; qu.row0[2] = view[4]; qu.row0[3] = 0;
				qu.row1[0] = view[2]; qu.row1[1] = view[3]; qu.row1[2] = view[5]; qu.row1[3] = 0;
				qu.screen[0] = 1.f / (float)w; qu.screen[1] = 1.f / (float)h; qu.screen[2] = 0; qu.screen[3] = 0;
				qu.img[0] = bgW > 0 ? (float)bgW : 1.f; qu.img[1] = bgH > 0 ? (float)bgH : 1.f; qu.img[2] = 0; qu.img[3] = 0;
				auto drawQuad = [&](const float* verts, ID3D11ShaderResourceView* texS, float tr, float tg, float tb, float ta) {
					qu.tint[0] = tr; qu.tint[1] = tg; qu.tint[2] = tb; qu.tint[3] = ta;
					r.ctx->UpdateSubresource(r.cb.Get(), 0, nullptr, &qu, 0, 0);
					D3D11_MAPPED_SUBRESOURCE ms;
					if (SUCCEEDED(r.ctx->Map(r.dynVb.Get(), 0, D3D11_MAP_WRITE_DISCARD, 0, &ms))) {
						std::memcpy(ms.pData, verts, 24 * sizeof(float));
						r.ctx->Unmap(r.dynVb.Get(), 0);
						UINT stride = 16, off = 0;
						ID3D11Buffer* vb[] = { r.dynVb.Get() };
						r.ctx->IASetInputLayout(r.quadLayout.Get());
						r.ctx->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
						r.ctx->IASetVertexBuffers(0, 1, vb, &stride, &off);
						r.ctx->VSSetShader(r.quadVs.Get(), nullptr, 0);
						r.ctx->PSSetShader(r.quadPs.Get(), nullptr, 0);
						r.ctx->OMSetBlendState(nullptr, nullptr, 0xFFFFFFFF);
						ID3D11ShaderResourceView* srv[] = { texS };
						r.ctx->PSSetShaderResources(0, 1, srv);
						r.ctx->Draw(6, 0);
					}
				};
				if ((flags & 1) && r.whiteSrv) {
					drawQuad(paper, r.whiteSrv.Get(), ((paperArgb >> 16) & 255) / 255.f, ((paperArgb >> 8) & 255) / 255.f, (paperArgb & 255) / 255.f, 1.f);
				}
				if ((flags & 2) && bgs) {
					drawQuad(image, bgs.Get(), 1.f, 1.f, 1.f, 1.f);
				}
			}
			if (inkInst > 0 && inkVb && r.inkLayout && r.inkVs && r.inkPs) {
				struct { float row0[4]; float row1[4]; float screen[4]; float img[4]; } iu;
				iu.row0[0] = view[0]; iu.row0[1] = view[1]; iu.row0[2] = view[4]; iu.row0[3] = 0;
				iu.row1[0] = view[2]; iu.row1[1] = view[3]; iu.row1[2] = view[5]; iu.row1[3] = 0;
				iu.screen[0] = 1.f / (float)w; iu.screen[1] = 1.f / (float)h; iu.screen[2] = 0; iu.screen[3] = 0;
				iu.img[0] = 1.f; iu.img[1] = 1.f; iu.img[2] = 0; iu.img[3] = 0;
				r.ctx->UpdateSubresource(r.cb.Get(), 0, nullptr, &iu, 0, 0);
				ID3D11Buffer* vbs[2] = { r.quadVb.Get(), inkVb.Get() };
				UINT strides[2] = { 8, 40 };
				UINT offsets[2] = { 0, 0 };
				r.ctx->IASetInputLayout(r.inkLayout.Get());
				r.ctx->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
				r.ctx->IASetVertexBuffers(0, 2, vbs, strides, offsets);
				r.ctx->VSSetShader(r.inkVs.Get(), nullptr, 0);
				r.ctx->PSSetShader(r.inkPs.Get(), nullptr, 0);
				r.ctx->OMSetBlendState(r.blend.Get(), nullptr, 0xFFFFFFFF);
				r.ctx->DrawInstanced(6, (UINT)inkInst, 0, 0);
			}
			// 回读
			D3D11_TEXTURE2D_DESC sdsc = td;
			sdsc.Usage = D3D11_USAGE_STAGING; sdsc.BindFlags = 0; sdsc.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
			ComPtr<ID3D11Texture2D> staging;
			if (SUCCEEDED(r.dev->CreateTexture2D(&sdsc, nullptr, &staging))) {
				r.ctx->CopyResource(staging.Get(), tex.Get());
				D3D11_MAPPED_SUBRESOURCE ms;
				if (SUCCEEDED(r.ctx->Map(staging.Get(), 0, D3D11_MAP_READ, 0, &ms))) {
					out.resize((size_t)w * h * 4);
					for (int y = 0; y < h; y++) {
						std::memcpy(out.data() + (size_t)y * w * 4, (const uint8_t*)ms.pData + (size_t)y * ms.RowPitch, (size_t)w * 4);
					}
					r.ctx->Unmap(staging.Get(), 0);
					ok = true;
				}
			}
		}
	}
	{
		std::lock_guard<std::mutex> lk(c->offMtx);
		c->offOut.swap(out);
		c->offDone = true;
	}
}

static DWORD WINAPI RenderThreadProc(LPVOID param) {
	WsdCanvas* c = (WsdCanvas*)param;
	RenderCtx r;
	r.c = c;
	r.width = c->pendingW.exchange(0);
	r.height = c->pendingH.exchange(0);
	if (r.width < 1) r.width = 800;
	if (r.height < 1) r.height = 600;
	c->curW = r.width; c->curH = r.height;
	if (!InitDevice(r)) {
		c->failed = true; c->ready = true;
		// 销毁窗口句柄由调用方负责
		return 0;
	}
	double last = NowMs(), winStart = last, winMax = 0;
	int winFrames = 0;
	WarmupInk(r);
	last = NowMs(); winStart = last;
	c->ready = true;
	while (!c->stop.load() && !c->deviceLost.load()) {
		int nw = c->pendingW.exchange(0), nh = c->pendingH.exchange(0);
		if (nw > 0 && nh > 0 && (nw != r.width || nh != r.height)) {
			r.width = nw; r.height = nh;
			c->curW = nw; c->curH = nh;
			r.ctx->OMSetRenderTargets(0, nullptr, nullptr);
			r.rtv.Reset(); r.back.Reset();
			if (SUCCEEDED(r.sc->ResizeBuffers(2, (UINT)r.width, (UINT)r.height, DXGI_FORMAT_B8G8R8A8_UNORM, r.tearing ? DXGI_SWAP_CHAIN_FLAG_ALLOW_TEARING : 0))) {
				r.sc->GetBuffer(0, IID_PPV_ARGS(&r.back));
				r.dev->CreateRenderTargetView(r.back.Get(), nullptr, &r.rtv);
			}
		}
		if (c->resetStats.exchange(false)) {
			winFrames = 0; winMax = 0; winStart = NowMs(); last = winStart;
		}
		if (c->simLost.exchange(false)) {
			c->deviceLost = true;
			c->failed = true;
			break;
		}
		RenderFrame(r);
		HRESULT phr = c->vsync.load() ? r.sc->Present(1, 0) : r.sc->Present(0, r.tearing ? DXGI_PRESENT_ALLOW_TEARING : 0);
		if (phr == DXGI_ERROR_DEVICE_REMOVED || phr == DXGI_ERROR_DEVICE_RESET || phr == DXGI_ERROR_DEVICE_HUNG) {
			c->deviceLost = true;
			c->failed = true;
			break;
		}
		{
			bool hasOff = false;
			{ std::lock_guard<std::mutex> lk(c->offMtx); hasOff = c->offReq; }
			if (hasOff) ProcessOffscreen(r);
		}
		double t = NowMs();
		double gap = t - last; last = t;
		winFrames++; c->frames++;
		if (gap > winMax) winMax = gap;
		if (winFrames >= 120) {
			double el = t - winStart;
			c->fps = winFrames / (el / 1000.0);
			c->avgMs = el / winFrames;
			c->maxGapMs = winMax;
			winFrames = 0; winMax = 0; winStart = t;
		}
	}
	return 0;
}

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

// 实时层笔刷：颜色未预乘 0..1，半径单位页面像素；调用后实时层启用
__declspec(dllexport) void __stdcall wsd_set_live_style(void* handle, float r, float g, float b, float a, float radiusPage) {
	WsdCanvas* c = FromHandle(handle);
	if (!c) return;
	std::lock_guard<std::mutex> lk(c->liveMtx);
	c->liveColor[0] = r; c->liveColor[1] = g; c->liveColor[2] = b; c->liveColor[3] = a;
	c->liveRadius = radiusPage;
	c->liveStyleSet = true;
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

// 诊断：场景状态 out[0]=sceneMode out[1]=sceneFlags out[2]=paperArgb out[3]=bgW out[4]=bgH
__declspec(dllexport) int __stdcall wsd_scene_state(void* handle, double* out, int count) {
	WsdCanvas* c = FromHandle(handle);
	if (!c || !out || count < 5) return 0;
	std::lock_guard<std::mutex> lk(c->mtx);
	out[0] = c->sceneMode ? 1.0 : 0.0;
	out[1] = (double)c->sceneFlags;
	out[2] = (double)c->scenePaperArgb;
	out[3] = (double)c->bgW;
	out[4] = (double)c->bgH;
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
