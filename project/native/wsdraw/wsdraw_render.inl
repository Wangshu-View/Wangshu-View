// WSDraw 渲染管线：着色器、D3D11 设备/交换链、渲染线程、墨迹/实时层绘制、离屏导出
// 维护人：渲染管线（管理员）+ 引擎架构（功能侧）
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
// 实例 14 float：A(x,y) B(x,y) r0 r1 RGBA + 起点切分法线(x,y) 终点切分法线(x,y)（页面空间，零=不裁剪）。
// 相邻段在公共端点按角平分线互补切分：像素只被一段覆盖，消除节点处圆帽叠色/半透明双覆盖小点。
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
	"  float4 col : COLOR0;\n"
	"  float4 nn : TEXCOORD4;\n"
	"};\n"
	"float4 ToDevNormal(float4 n) {\n"
	"  // 页面空间法线(余向量) -> 设备空间：(L^-1)^T n，取行列式符号无关，再归一化\n"
	"  float2 s = float2(row1.y * n.x - row1.x * n.y, -row0.y * n.x + row0.x * n.y);\n"
	"  float l = length(s);\n"
	"  return l > 1e-6 ? float4(s / l, 0.0, 0.0) : float4(0.0, 0.0, 0.0, 0.0);\n"
	"}\n"
	"VSOut main(float2 corner : POSITION, float2 a : TEXCOORD0, float2 b : TEXCOORD1,\n"
	"           float2 rr : TEXCOORD2, float4 col : TEXCOORD3, float4 n : TEXCOORD4) {\n"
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
	"  o.A = aPx; o.B = bPx; o.RR = float2(r0, r1); o.col = col;\n"
	"  float4 n0 = ToDevNormal(n); float4 n1 = ToDevNormal(float4(n.z, n.w, 0.0, 0.0));\n"
	"  o.nn = float4(n0.xy, n1.xy);\n"
	"  return o;\n"
	"}\n";
static const char* kInkPs =
	"struct VSOut {\n"
	"  float4 pos : SV_POSITION;\n"
	"  float2 A : TEXCOORD0;\n"
	"  float2 B : TEXCOORD1;\n"
	"  float2 RR : TEXCOORD2;\n"
	"  float4 col : COLOR0;\n"
	"  float4 nn : TEXCOORD4;\n"
	"};\n"
	"// 解析式像素盒覆盖率：以 SDF 梯度（局部法线）做半平面盒滤波精确积分，\n"
	"// 轴向边过渡 1px、斜向边按 (|nx|+|ny|) 展宽到最多 1.414px，连续无采样台阶，贴近矢量光栅化。\n"
	"float InkCoverage(float2 p, float2 a, float2 b, float2 rr) {\n"
	"  float2 pa = p - a; float2 ba = b - a;\n"
	"  float len2 = max(dot(ba, ba), 1e-6); float h = dot(pa, ba) / len2;\n"
	"  float hc = saturate(h);\n"
	"  float2 q = a + ba * hc; float rad = lerp(rr.x, rr.y, hc);\n"
	"  float2 v = p - q; float vl = max(length(v), 1e-5); float2 u = v / vl;\n"
	"  float d = vl - rad; float2 g = u;\n"
	"  if (h > 0.0 && h < 1.0) {\n"
	"    // 锥形段：半径沿段线性变化，边界法线需叠加 -k*t，d 换算成真实距离 d/|∇d|\n"
	"    float il = rsqrt(len2); float2 t = ba * il; float k = (rr.y - rr.x) * il;\n"
	"    float2 gu = u - k * t; g = gu / max(length(gu), 1e-5);\n"
	"    d *= rsqrt(1.0 + k * k);\n"
	"  }\n"
	"  float2 ag = abs(g);\n"
	"  float na = max(ag.x, ag.y); float nb = min(ag.x, ag.y);\n"
	"  float sum = na + nb; float w = -d + sum * 0.5;\n"
	"  if (w <= 0.0) return 0.0;\n"
	"  if (w >= sum) return 1.0;\n"
	"  if (nb < 1e-4) return saturate(w / na);\n"
	"  if (w <= nb) return (w * w) / (2.0 * na * nb);\n"
	"  if (w <= na) return (w - 0.5 * nb) / na;\n"
	"  float e = sum - w; return 1.0 - (e * e) / (2.0 * na * nb);\n"
	"}\n"
	"float4 main(VSOut i) : SV_TARGET {\n"
	"  // 像素中心用 SV_POSITION 求：锥形胶囊的顶点 dev 含 corner×radius 二次项，插值会有偏差，\n"
	"  // 会让相邻两段在切分面两侧算出不同符号 → 双方都 discard 留下单像素白洞。\n"
	"  float2 p = i.pos.xy;\n"
	"  // 角平分线裁剪（零法线跳过）：相邻段互补，像素只落在一段里，避免圆帽重叠导致的双重覆盖\n"
	"  if (dot(i.nn.xy, i.nn.xy) > 1e-8 && dot(p - i.A, i.nn.xy) < 0.0) discard;\n"
	"  if (dot(i.nn.zw, i.nn.zw) > 1e-8 && dot(p - i.B, i.nn.zw) >= 0.0) discard;\n"
	"  // 解析式覆盖率：以 SDF 梯度做局部半平面盒滤波精确积分，边缘按设备像素连续计算；\n"
	"  // 不做 gamma 提升，避免边缘硬化。\n"
	"  float cov = InkCoverage(p, i.A, i.B, i.RR);\n"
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
	ComPtr<IDXGISwapChain1> sc1;
	ComPtr<ID3D11RenderTargetView> rtv;
	ComPtr<ID3D11Texture2D> back;
	int curBuf = 0; // 当前后缓冲内容槽位（0/1，按 Present 次数奇偶轮换）
	int bufFlip = 0;
	// 每个后缓冲槽位的内容追踪：D3D11 FLIP_SEQUENTIAL 保留物理后缓冲内容，可做增量合成
	bool bufValid[2] = { false, false };
	unsigned long long bufSceneVer[2] = { 0, 0 };
	D3D11_RECT bufOverlay[2] = {};
	bool bufOverlayValid[2] = { false, false };
	// 场景变更日志（版本 -> 屏幕脏矩形；全屏用整窗矩形表示）
	struct SceneChange { unsigned long long ver; D3D11_RECT rect; };
	enum { kSceneLog = 8 };
	SceneChange sceneLog[kSceneLog] = {};
	int sceneLogCount = 0;
	unsigned long long sceneVer = 0;
	// 单页渲染临时快照（锁外上传）
	std::vector<uint32_t> bgScratch;
	int bgScratchW = 0, bgScratchH = 0;
	bool liveRectValid = false;
	D3D11_RECT liveRect = {};
	// 实时层页面空间包围盒：视图变化时无需重扫实例，直接用当前视图换算屏幕脏矩形
	bool liveBoxValid = false;
	float liveBox[4] = {};
	bool livePull = false;
	bool livePullTail = false;
	bool livePullHasData = false;
	size_t livePullChangedF = 0;
	unsigned long long livePullVer = 0;
	double livePullArr = 0, livePullSample = 0;
	D3D11_RECT frameRects[16];
	int frameRectCount = 0;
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
	ComPtr<ID3D11InputLayout> ringLayout;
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
	// 离屏导出复用资源（按尺寸/容量缓存，避免每次导出重建纹理与缓冲）
	ComPtr<ID3D11Texture2D> offTex;
	ComPtr<ID3D11RenderTargetView> offRtv;
	ComPtr<ID3D11Texture2D> offStaging;
	int offW = 0, offH = 0;
	ComPtr<ID3D11Texture2D> offBgTex;
	ComPtr<ID3D11ShaderResourceView> offBgSrv;
	int offBgW = 0, offBgH = 0;
	ComPtr<ID3D11Buffer> offInkVb;
	int offInkCap = 0;
	bool tearing = false;
	// 场景缓存：背景 + 已提交墨迹烘焙到独立纹理；实时笔迹/光标只在合成阶段叠加
	ComPtr<ID3D11Texture2D> sceneTex;
	ComPtr<ID3D11RenderTargetView> sceneRtv;
	ComPtr<ID3D11ShaderResourceView> sceneSrv;
	int sceneW = 0, sceneH = 0;
	bool sceneValid = false;
	float bakedView[6] = { 1.f, 0.f, 0.f, 1.f, 0.f, 0.f };
	unsigned bakedClearArgb = 0;
	bool bakedClearValid = false;
	int sceneInkInstances = 0;
	ComPtr<ID3D11Buffer> liveVb;
	int liveCap = 0;
	int liveInstCount = 0;
	std::vector<float> liveScratch;
	unsigned long long liveVer = 0;
	size_t liveUploadedFloats = 0;
	double lastLatMs = 0;
	// 每帧脏区：实时笔迹增量矩形 / 环形光标旧新矩形
	D3D11_RECT liveDeltaRect = { 0, 0, 0, 0 };
	bool liveDeltaValid = false;
	D3D11_RECT inkDeltaRect = { 0, 0, 0, 0 };
	bool inkDeltaValid = false;
	D3D11_RECT lastRingRect = { 0, 0, 0, 0 };
	bool lastRingValid = false;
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
	if (g_forceWarp) {
		// 自检专用：强制 WARP（软件渲染）路径
		for (UINT i = 0;; i++) {
			ComPtr<IDXGIAdapter1> a;
			if (factory->EnumAdapters1(i, &a) == DXGI_ERROR_NOT_FOUND) break;
			DXGI_ADAPTER_DESC1 d; a->GetDesc1(&d);
			if (d.VendorId == 0x1414) { chosen = a; bestIdx = i; have = true; break; }
		}
		*isHardware = 0;
		return bestIdx;
	}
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

	// 填充适配器能力（供 wsd_get_caps / 托管自动选型）
	DXGI_ADAPTER_DESC1 adesc = {};
	adapter->GetDesc1(&adesc);
	c->capsIsHardware = (adesc.VendorId != 0x1414) ? 1 : 0;
	c->capsDedicatedVideoMB = adesc.DedicatedVideoMemory / (1024ull * 1024ull);
	c->capsDedicatedSystemMB = adesc.DedicatedSystemMemory / (1024ull * 1024ull);
	c->capsSharedSystemMB = adesc.SharedSystemMemory / (1024ull * 1024ull);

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
	scd.SwapEffect = DXGI_SWAP_EFFECT_FLIP_SEQUENTIAL; // 保留后缓冲内容以支持脏矩形增量合成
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
	hr = factory->CreateSwapChainForHwnd(r.dev.Get(), c->hwnd, &scd, nullptr, nullptr, &r.sc1);
	if (FAILED(hr)) return false;
	r.sc1.As(&r.sc);
	factory->MakeWindowAssociation(c->hwnd, DXGI_MWA_NO_ALT_ENTER);
	// D3D11 flip 模型下 GetBuffer(0) 始终指向当前后缓冲（物理缓冲由 DXGI 内部轮换），只需一个 RTV
	if (FAILED(r.sc->GetBuffer(0, IID_PPV_ARGS(&r.back)))) return false;
	if (FAILED(r.dev->CreateRenderTargetView(r.back.Get(), nullptr, &r.rtv))) return false;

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
		{ "TEXCOORD", 4, DXGI_FORMAT_R32G32B32A32_FLOAT, 1, 40, D3D11_INPUT_PER_INSTANCE_DATA, 1 },
	};
	r.dev->CreateInputLayout(inkIl, 6, vsb->GetBufferPointer(), vsb->GetBufferSize(), &r.inkLayout);

	if (!Compile(kRingVs, "vs_5_0", &vsb) || !Compile(kRingPs, "ps_5_0", &psb)) return false;
	r.dev->CreateVertexShader(vsb->GetBufferPointer(), vsb->GetBufferSize(), nullptr, &r.ringVs);
	r.dev->CreatePixelShader(psb->GetBufferPointer(), psb->GetBufferSize(), nullptr, &r.ringPs);
	{
		// 橡皮环顶点只有 2 个 float（quadVb 步长 8 字节）；误用 quadLayout(16 字节) 会让末顶点越界，环被裁成半个
		D3D11_INPUT_ELEMENT_DESC rIl[] = {
			{ "POSITION", 0, DXGI_FORMAT_R32G32_FLOAT, 0, 0, D3D11_INPUT_PER_VERTEX_DATA, 0 },
		};
		r.dev->CreateInputLayout(rIl, 1, vsb->GetBufferPointer(), vsb->GetBufferSize(), &r.ringLayout);
	}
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
	if (w <= 0 || h <= 0 || (int)data.size() < w * h) return false;
	// 同尺寸复用纹理，仅更新内容（避免每次换图重建纹理）
	if (r.bgTex && r.bgSrv && r.bgW == w && r.bgH == h) {
		r.ctx->UpdateSubresource(r.bgTex.Get(), 0, nullptr, data.data(), (UINT)(w * 4), 0);
		return true;
	}
	DestroyBackground(r);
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
	int count = (int)(data.size() / kInkFloats);
	if (count <= 0) return;
	UINT bytes = (UINT)(data.size() * sizeof(float));
	if (bytes > (UINT)r.liveCap) {
		r.liveVb.Reset();
		UINT cap = 65536;
		UINT want = bytes + bytes / 2;
		while (cap < want) cap *= 2;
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
	int count = (int)(data.size() / kInkFloats);
	if (count <= 0) return;
	UINT bytes = (UINT)(data.size() * sizeof(float));
	if (bytes > (UINT)capOut) {
		vb.Reset();
		UINT cap = 65536;
		UINT want = bytes + bytes / 2;
		while (cap < want) cap *= 2;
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
	if (g.bgTex && g.bgSrv && g.bgW == w && g.bgH == h) {
		r.ctx->UpdateSubresource(g.bgTex.Get(), 0, nullptr, data, (UINT)(w * 4), 0);
		return;
	}
	g.bgSrv.Reset();
	g.bgTex.Reset();
	g.bgW = g.bgH = 0;
	if (w <= 0 || h <= 0) return;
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

// Present 并轮换内容槽位（BufferCount=2：物理后缓冲按 Present 次数奇偶交替，FLIP_SEQUENTIAL 保留各自内容）
static HRESULT PresentBack(RenderCtx& r, UINT syncInterval, UINT flags) {
	HRESULT hr = r.sc->Present(syncInterval, flags);
	if (SUCCEEDED(hr)) {
		r.bufFlip ^= 1;
	} else {
		// 未成功呈现：内容追踪失效，下一帧强制整帧重画
		r.bufValid[0] = false;
		r.bufValid[1] = false;
	}
	return hr;
}

// 把当前后缓冲（Present 前）回读到 capBuf，供 --wsdraw-check 做逐像素比对
static void CaptureBackBuffer(RenderCtx& r) {
	WsdCanvas* c = r.c;
	bool want = false;
	{
		std::lock_guard<std::mutex> lk(c->mtx);
		if (c->captureReq) { c->captureReq = false; want = true; }
	}
	ID3D11Texture2D* backTex = r.back.Get();
	if (!want || !backTex || !r.dev || r.width <= 0 || r.height <= 0) return;
	if (!r.capStaging || r.capStagingW != r.width || r.capStagingH != r.height) {
		r.capStaging.Reset();
		D3D11_TEXTURE2D_DESC td = {};
		td.Width = (UINT)r.width; td.Height = (UINT)r.height; td.MipLevels = 1; td.ArraySize = 1;
		td.Format = DXGI_FORMAT_B8G8R8A8_UNORM; td.SampleDesc = { 1, 0 };
		td.Usage = D3D11_USAGE_STAGING; td.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
		if (FAILED(r.dev->CreateTexture2D(&td, nullptr, &r.capStaging))) return;
		r.capStagingW = r.width; r.capStagingH = r.height;
	}
	r.ctx->CopyResource(r.capStaging.Get(), backTex);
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

static bool WsdRectEmpty(const D3D11_RECT& q) { return q.right <= q.left || q.bottom <= q.top; }
static D3D11_RECT WsdRectUnion(const D3D11_RECT& a, const D3D11_RECT& b) {
	D3D11_RECT o;
	o.left = a.left < b.left ? a.left : b.left;
	o.top = a.top < b.top ? a.top : b.top;
	o.right = a.right > b.right ? a.right : b.right;
	o.bottom = a.bottom > b.bottom ? a.bottom : b.bottom;
	return o;
}
static D3D11_RECT WsdRectClip(const D3D11_RECT& q, int w, int h) {
	D3D11_RECT o = q;
	if (o.left < 0) o.left = 0;
	if (o.top < 0) o.top = 0;
	if (o.right > w) o.right = w;
	if (o.bottom > h) o.bottom = h;
	if (o.right < o.left) o.right = o.left;
	if (o.bottom < o.top) o.bottom = o.top;
	return o;
}
// 记录一次场景缓存变更（版本 -> 屏幕脏矩形；rect=null 表示整帧重烘焙）
static void PushSceneChange(RenderCtx& r, const D3D11_RECT* rect) {
	r.sceneVer++;
	D3D11_RECT q;
	if (rect) q = WsdRectClip(*rect, r.width, r.height);
	else { q.left = 0; q.top = 0; q.right = r.width; q.bottom = r.height; }
	if (WsdRectEmpty(q)) { q.left = q.top = q.right = q.bottom = 0; }
	if (r.sceneLogCount < RenderCtx::kSceneLog) {
		r.sceneLog[r.sceneLogCount].ver = r.sceneVer;
		r.sceneLog[r.sceneLogCount].rect = q;
		r.sceneLogCount++;
	} else {
		for (int i = 1; i < RenderCtx::kSceneLog; ++i) r.sceneLog[i - 1] = r.sceneLog[i];
		r.sceneLog[RenderCtx::kSceneLog - 1].ver = r.sceneVer;
		r.sceneLog[RenderCtx::kSceneLog - 1].rect = q;
	}
}
// 计算 fromVer -> 当前版本的场景脏区：0=无变化 1=脏矩形写入 out 2=需要整帧拷贝
static int SceneDeltaSince(RenderCtx& r, unsigned long long fromVer, D3D11_RECT& out) {
	if (fromVer == r.sceneVer) return 0;
	if (r.sceneLogCount <= 0 || r.sceneLog[r.sceneLogCount - 1].ver != r.sceneVer) return 2;
	int first = -1;
	for (int i = 0; i < r.sceneLogCount; ++i) {
		if (r.sceneLog[i].ver > fromVer) { first = i; break; }
	}
	if (first < 0 || r.sceneLog[first].ver != fromVer + 1) return 2;
	D3D11_RECT acc = r.sceneLog[first].rect;
	for (int i = first + 1; i < r.sceneLogCount; ++i) acc = WsdRectUnion(acc, r.sceneLog[i].rect);
	if (acc.left <= 0 && acc.top <= 0 && acc.right >= r.width && acc.bottom >= r.height) return 2;
	if (WsdRectEmpty(acc)) return 0;
	out = acc;
	return 1;
}

// 拉取实时层新版本（单页/多窗格共用）
// 页面坐标包围盒 -> 屏幕像素矩形（含 2px 外扩，覆盖 SDF 抗锯齿边缘）。
static void PageBoxToRect(RenderCtx& r, const float* box, D3D11_RECT& out) {
	const float* m = r.c->rView;
	float l = box[0], t = box[1], rr = box[2], bb = box[3];
	float xs[4] = { m[0] * l + m[1] * t + m[4], m[0] * rr + m[1] * t + m[4], m[0] * rr + m[1] * bb + m[4], m[0] * l + m[1] * bb + m[4] };
	float ys[4] = { m[2] * l + m[3] * t + m[5], m[2] * rr + m[3] * t + m[5], m[2] * rr + m[3] * bb + m[5], m[2] * l + m[3] * bb + m[5] };
	float x0 = xs[0], x1 = xs[0], y0 = ys[0], y1 = ys[0];
	for (int i = 1; i < 4; ++i) {
		x0 = xs[i] < x0 ? xs[i] : x0; x1 = xs[i] > x1 ? xs[i] : x1;
		y0 = ys[i] < y0 ? ys[i] : y0; y1 = ys[i] > y1 ? ys[i] : y1;
	}
	out.left = (LONG)std::floor(x0 - 2.f); out.top = (LONG)std::floor(y0 - 2.f);
	out.right = (LONG)std::ceil(x1 + 2.f); out.bottom = (LONG)std::ceil(y1 + 2.f);
	if (out.left < 0) out.left = 0;
	if (out.top < 0) out.top = 0;
	if (out.right > r.width) out.right = r.width;
	if (out.bottom > r.height) out.bottom = r.height;
}

static void PullLiveForFrame(RenderCtx& r, double* outPendingArr, double* outPendingSample) {
	WsdCanvas* c = r.c;
	double pa = 0, ps = 0;
	r.liveDeltaValid = false;
	bool changed = false;
	unsigned long long ver = 0;
	{
		// 锁内只做快照/拷贝，GPU 上传放到锁外，避免阻塞输入线程
		std::lock_guard<std::mutex> lk(c->liveMtx);
		if (c->liveVersion != r.liveVer) {
			size_t total = c->live.size();
			size_t changedF = c->liveChangedFloat & ~(size_t)1;
			r.liveInstCount = (int)(total / kInkFloats);
			r.livePullTail = c->liveIncremental && r.liveVb && total > 0 && changedF < total
				&& r.liveUploadedFloats > 0 && changedF <= r.liveUploadedFloats
				&& (total * 4) <= (size_t)r.liveCap;
			r.livePullChangedF = changedF;
			r.livePullHasData = total > 0;
			r.liveScratch.assign(c->live.begin(), c->live.end());
			ver = c->liveVersion;
			// 当前整层实时笔迹的页面空间包围盒（视图变化时仍需按新视图换算屏幕脏矩形）
			if (total >= (size_t)kInkFloats) {
				float box[4];
				WsdBoxInstances(box, c->live.data(), 0, (int)(total / kInkFloats));
				if (WsdBoxValid(box)) {
					std::memcpy(r.liveBox, box, sizeof(r.liveBox));
					r.liveBoxValid = true;
				} else {
					r.liveBoxValid = false;
				}
			} else {
				r.liveBoxValid = false;
			}
			if (c->liveDeltaValid) {
				float ub[4];
				WsdBoxReset(ub);
				WsdBoxUnion(ub, c->liveOldBox);
				WsdBoxUnion(ub, c->liveNewBox);
				if (WsdBoxValid(ub)) {
					PageBoxToRect(r, ub, r.liveDeltaRect);
					if (!WsdRectEmpty(r.liveDeltaRect)) r.liveDeltaValid = true;
				}
				c->liveDeltaValid = false;
				c->liveIncremental = false;
				c->liveChangedFloat = 0;
			}
			if (c->livePendingArrMs > 0) {
				pa = c->livePendingArrMs;
				ps = c->livePendingSampleMs;
				c->livePendingArrMs = 0;
				c->livePendingSampleMs = 0;
			}
			changed = true;
		}
	}
	if (changed) {
		size_t totalF = r.liveScratch.size();
		long long addF = 0;
		if (totalF > 0) {
			if (r.livePullTail) {
				UINT off = (UINT)(r.livePullChangedF * 4);
				D3D11_MAPPED_SUBRESOURCE ms;
				if (SUCCEEDED(r.ctx->Map(r.liveVb.Get(), 0, D3D11_MAP_WRITE_NO_OVERWRITE, 0, &ms))) {
					std::memcpy((uint8_t*)ms.pData + off, r.liveScratch.data() + r.livePullChangedF, (totalF - r.livePullChangedF) * 4);
					r.ctx->Unmap(r.liveVb.Get(), 0);
					addF = (long long)(totalF - r.livePullChangedF);
				} else {
					UploadLive(r, r.liveScratch);
					addF = (long long)totalF;
				}
			} else {
				UploadLive(r, r.liveScratch);
				addF = (long long)totalF;
			}
		}
		if (addF > 0) {
			std::lock_guard<std::mutex> lk(c->liveMtx);
			c->liveUploadFloats += addF;
		}
		r.liveUploadedFloats = totalF;
		r.liveVer = ver;
	}
	// 每帧按当前视图刷新实时层屏幕包围盒（视图变换后叠加层脏区必须跟随，否则清理时残留旧位置/漏清）
	if (r.liveBoxValid) {
		PageBoxToRect(r, r.liveBox, r.liveRect);
		r.liveRectValid = !WsdRectEmpty(r.liveRect);
	} else {
		r.liveRectValid = false;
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
	if (c->traceEnabled.load(std::memory_order_relaxed)) {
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
	if (!r.ringVs || !r.ringPs || !r.ringLayout || rad <= 0.5f) return;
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
	r.ctx->IASetInputLayout(r.ringLayout.Get());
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
	ID3D11RenderTargetView* prtv = r.rtv.Get();
	if (!prtv) return;
	r.ctx->OMSetRenderTargets(1, &prtv, nullptr);
	D3D11_VIEWPORT vp = { 0, 0, (float)r.width, (float)r.height, 0, 1 };
	r.ctx->RSSetViewports(1, &vp);
	r.ctx->RSSetState(r.rasterScissor.Get());
	r.ctx->ClearRenderTargetView(prtv, dc);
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
				g.inkCount = (int)(total / kInkFloats);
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
				UINT strides[2] = { 8, (UINT)(kInkFloats * 4) };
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
	// 多窗格每帧整窗重绘，不参与单页脏区追踪；切回单页时强制整帧合成
	r.bufValid[0] = false;
	r.bufValid[1] = false;
	r.bufOverlayValid[0] = false;
	r.bufOverlayValid[1] = false;
	RecordLiveLatency(r, livePendingArr, livePendingSample);
	CaptureBackBuffer(r);
}

// ---------- 场景缓存与合成（性能核心） ----------
// 只在尺寸变化时重建场景缓存纹理（BGRA8，渲染目标 + 采样源）。
static bool EnsureSceneTarget(RenderCtx& r) {
	if (r.sceneTex && r.sceneW == r.width && r.sceneH == r.height) return true;
	r.sceneSrv.Reset(); r.sceneRtv.Reset(); r.sceneTex.Reset();
	r.sceneW = r.sceneH = 0; r.sceneValid = false;
	if (!r.dev || r.width <= 0 || r.height <= 0) return false;
	D3D11_TEXTURE2D_DESC td = {};
	td.Width = (UINT)r.width; td.Height = (UINT)r.height; td.MipLevels = 1; td.ArraySize = 1;
	td.Format = DXGI_FORMAT_B8G8R8A8_UNORM; td.SampleDesc = { 1, 0 };
	td.Usage = D3D11_USAGE_DEFAULT; td.BindFlags = D3D11_BIND_RENDER_TARGET | D3D11_BIND_SHADER_RESOURCE;
	if (FAILED(r.dev->CreateTexture2D(&td, nullptr, &r.sceneTex))) return false;
	if (FAILED(r.dev->CreateRenderTargetView(r.sceneTex.Get(), nullptr, &r.sceneRtv))) { r.sceneTex.Reset(); return false; }
	if (FAILED(r.dev->CreateShaderResourceView(r.sceneTex.Get(), nullptr, &r.sceneSrv))) { r.sceneRtv.Reset(); r.sceneTex.Reset(); return false; }
	r.sceneW = r.width; r.sceneH = r.height;
	return true;
}

// 墨迹管线常量（视图矩阵 + 屏幕尺寸）；与旧背景/场景管线共用前 64 字节布局。
static void SetInkConstants(RenderCtx& r, const float* view) {
	struct { float row0[4]; float row1[4]; float screen[4]; float img[4]; } u;
	u.row0[0] = view[0]; u.row0[1] = view[1]; u.row0[2] = view[4]; u.row0[3] = 0;
	u.row1[0] = view[2]; u.row1[1] = view[3]; u.row1[2] = view[5]; u.row1[3] = 0;
	u.screen[0] = 1.f / (float)r.width; u.screen[1] = 1.f / (float)r.height; u.screen[2] = 0; u.screen[3] = 0;
	u.img[0] = 1.f; u.img[1] = 1.f; u.img[2] = 0; u.img[3] = 0;
	r.ctx->UpdateSubresource(r.cb.Get(), 0, nullptr, &u, 0, 0);
	ID3D11Buffer* cbs[] = { r.cb.Get() };
	r.ctx->VSSetConstantBuffers(0, 1, cbs);
	r.ctx->PSSetConstantBuffers(0, 1, cbs);
}

// 以 startInst 起始绘制 count 个墨迹胶囊实例（已提交/实时共用）。
static void DrawInkInstances(RenderCtx& r, int startInst, int count, ID3D11Buffer* vb) {
	if (count <= 0 || !vb || !r.quadVb || !r.inkLayout || !r.inkVs || !r.inkPs) return;
	UINT strides[2] = { 8, (UINT)(kInkFloats * 4) };
	UINT offsets[2] = { 0, 0 };
	ID3D11Buffer* vbs[2] = { r.quadVb.Get(), vb };
	r.ctx->IASetInputLayout(r.inkLayout.Get());
	r.ctx->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
	r.ctx->IASetVertexBuffers(0, 2, vbs, strides, offsets);
	r.ctx->VSSetShader(r.inkVs.Get(), nullptr, 0);
	r.ctx->PSSetShader(r.inkPs.Get(), nullptr, 0);
	r.ctx->OMSetBlendState(r.blend.Get(), nullptr, 0xFFFFFFFF);
	r.ctx->DrawInstanced(6, (UINT)count, 0, (UINT)startInst);
}

// 把背景（场景四边形：纸面+图片 / 旧整图背景）画到当前绑定的渲染目标（场景缓存）。
static void DrawSceneBackground(RenderCtx& r) {
	ID3D11Buffer* cbs[] = { r.cb.Get() };
	r.ctx->VSSetConstantBuffers(0, 1, cbs);
	{
		// 旧整图背景管线（bgVs）用 b0 里的视图矩阵 + 背景尺寸；场景四边形分支会在 drawQuad 里自行覆盖，这里先写一份。
		struct { float row0[4]; float row1[4]; float screen[4]; float img[4]; } u;
		u.row0[0] = r.c->rView[0]; u.row0[1] = r.c->rView[1]; u.row0[2] = r.c->rView[4]; u.row0[3] = 0;
		u.row1[0] = r.c->rView[2]; u.row1[1] = r.c->rView[3]; u.row1[2] = r.c->rView[5]; u.row1[3] = 0;
		u.screen[0] = 1.f / (float)r.width; u.screen[1] = 1.f / (float)r.height; u.screen[2] = 0; u.screen[3] = 0;
		u.img[0] = r.bgW > 0 ? (float)r.bgW : 1.f; u.img[1] = r.bgH > 0 ? (float)r.bgH : 1.f; u.img[2] = 0; u.img[3] = 0;
		r.ctx->UpdateSubresource(r.cb.Get(), 0, nullptr, &u, 0, 0);
	}
	if (r.rSceneMode && r.dynVb && r.quadLayout && r.quadVs && r.quadPs && r.whiteSrv) {
		struct { float row0[4]; float row1[4]; float screen[4]; float img[4]; float tint[4]; } qu;
		qu.row0[0] = r.c->rView[0]; qu.row0[1] = r.c->rView[1]; qu.row0[2] = r.c->rView[4]; qu.row0[3] = 0;
		qu.row1[0] = r.c->rView[2]; qu.row1[1] = r.c->rView[3]; qu.row1[2] = r.c->rView[5]; qu.row1[3] = 0;
		qu.screen[0] = 1.f / (float)r.width; qu.screen[1] = 1.f / (float)r.height; qu.screen[2] = 0; qu.screen[3] = 0;
		qu.img[0] = r.bgW > 0 ? (float)r.bgW : 1.f; qu.img[1] = r.bgH > 0 ? (float)r.bgH : 1.f; qu.img[2] = 0; qu.img[3] = 0;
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
}

// 整层重烘焙场景缓存：底色 -> 背景/场景四边形 -> 全部已提交墨迹。
static void BakeScene(RenderCtx& r, unsigned argb, int instCount) {
	EnsureSceneTarget(r);
	if (!r.sceneRtv) return;
	r.ctx->OMSetRenderTargets(1, r.sceneRtv.GetAddressOf(), nullptr);
	D3D11_VIEWPORT vp = { 0, 0, (float)r.width, (float)r.height, 0, 1 };
	r.ctx->RSSetViewports(1, &vp);
	r.ctx->RSSetState(r.raster.Get());
	float cl[4] = { ((argb >> 16) & 255) / 255.f, ((argb >> 8) & 255) / 255.f, (argb & 255) / 255.f, ((argb >> 24) & 255) / 255.f };
	r.ctx->ClearRenderTargetView(r.sceneRtv.Get(), cl);
	DrawSceneBackground(r);
	SetInkConstants(r, r.c->rView);
	DrawInkInstances(r, 0, instCount, r.instVb.Get());
	r.sceneInkInstances = instCount;
	std::memcpy(r.bakedView, r.c->rView, sizeof(r.bakedView));
	r.bakedClearArgb = argb;
	r.bakedClearValid = true;
	r.sceneValid = true;
	PushSceneChange(r, nullptr);
}

// 追加烘焙：仅把新增的已提交墨迹叠加进已有场景缓存（O(新增笔迹)）。
static void AppendSceneInk(RenderCtx& r, int instCount, const D3D11_RECT* addedRect) {
	if (!r.sceneValid || !r.sceneRtv) return;
	int start = r.sceneInkInstances;
	if (instCount <= start) return;
	r.ctx->OMSetRenderTargets(1, r.sceneRtv.GetAddressOf(), nullptr);
	D3D11_VIEWPORT vp = { 0, 0, (float)r.width, (float)r.height, 0, 1 };
	r.ctx->RSSetViewports(1, &vp);
	r.ctx->RSSetState(r.raster.Get());
	SetInkConstants(r, r.c->rView);
	DrawInkInstances(r, start, instCount - start, r.instVb.Get());
	r.sceneInkInstances = instCount;
	PushSceneChange(r, addedRect);
}

// 光标环屏幕包围盒（与 DrawEraserRing 的外扩保持一致）
static bool RingScreenRect(const RenderCtx& r, float cx, float cy, float rad, D3D11_RECT& out) {
	if (rad <= 0.5f) return false;
	float w = rad * 0.08f;
	if (w < 1.5f) w = 1.5f;
	if (w > rad * 0.5f) w = rad * 0.5f;
	float ext = rad + w + 2.0f;
	LONG l = (LONG)std::floor(cx - ext), t = (LONG)std::floor(cy - ext);
	LONG rr = (LONG)std::ceil(cx + ext), b = (LONG)std::ceil(cy + ext);
	if (l < 0) l = 0;
	if (t < 0) t = 0;
	if (rr > r.width) rr = r.width;
	if (b > r.height) b = r.height;
	out.left = l; out.top = t; out.right = rr; out.bottom = b;
	return !WsdRectEmpty(out);
}

// 每帧合成：FLIP_SEQUENTIAL 保留每个后缓冲的内容，按脏区做增量合成：
//   - 仅当该后缓冲的场景版本落后时，CopySubresourceRegion 拷入场景缓存的脏区；
//   - 再用 scissor 裁剪到脏区重绘整层实时笔迹与光标环；
//   - 没有任何变化（场景未变且叠加层未变）时直接跳过绘制，仅保留截帧/统计。
// 首次、ResizeBuffers、场景重建等情形回退整帧拷贝。
static void ComposeFrame(RenderCtx& r, double livePendingArr, double livePendingSample) {
	WsdCanvas* c = r.c;
	int bi = r.curBuf;
	ID3D11Texture2D* backTex = r.back.Get();
	ID3D11RenderTargetView* rtv = r.rtv.Get();

	int cp = -2; float cxr = 0, cyr = 0, cr = 0;
	bool hov = false; float hx = 0, hy = 0, hr = 0;
	{
		std::lock_guard<std::mutex> lk(c->mtx);
		cp = c->erCursorPane; cxr = c->erCursorX; cyr = c->erCursorY; cr = c->erCursorR;
		if (c->hoverOn && c->hoverRadius > 0.5f) { hov = true; hx = c->hoverX; hy = c->hoverY; hr = c->hoverRadius; }
	}
	bool ringOn = false;
	float rcx = 0, rcy = 0, rcr = 0;
	if (cp == -1 && cr > 0.5f) { ringOn = true; rcx = cxr; rcy = cyr; rcr = cr; }
	else if (hov) { ringOn = true; rcx = hx; rcy = hy; rcr = hr; }

	bool overlayValid = false;
	D3D11_RECT overlay = {};
	if (r.liveRectValid && r.liveInstCount > 0) { overlay = r.liveRect; overlayValid = true; }
	D3D11_RECT ringRect;
	if (ringOn && RingScreenRect(r, rcx, rcy, rcr, ringRect)) {
		overlay = overlayValid ? WsdRectUnion(overlay, ringRect) : ringRect;
		overlayValid = true;
	}

	bool fullRedraw = true;
	D3D11_RECT dirty = { 0, 0, r.width, r.height };
	if (backTex && r.rtv && r.bufValid[bi] && r.sceneValid && r.sceneTex) {
		D3D11_RECT sceneDelta = {};
		int sd = SceneDeltaSince(r, r.bufSceneVer[bi], sceneDelta);
		if (sd != 2) {
			bool has = false;
			D3D11_RECT acc = {};
			auto uni = [&](const D3D11_RECT& q) {
				if (WsdRectEmpty(q)) return;
				acc = has ? WsdRectUnion(acc, q) : q;
				has = true;
			};
			if (sd == 1) uni(sceneDelta);
			if (r.bufOverlayValid[bi]) uni(r.bufOverlay[bi]);
			if (overlayValid) uni(overlay);
			if (has) {
				acc = WsdRectClip(acc, r.width, r.height);
				if (!WsdRectEmpty(acc)) { dirty = acc; fullRedraw = false; }
				else has = false;
			}
			if (!has) {
				// 该后缓冲内容已是目标画面：只推进版本状态
				r.bufSceneVer[bi] = r.sceneVer;
				r.bufOverlayValid[bi] = overlayValid;
				if (overlayValid) r.bufOverlay[bi] = overlay;
				RecordLiveLatency(r, livePendingArr, livePendingSample);
				CaptureBackBuffer(r);
				return;
			}
		}
	}

	if (!backTex || !rtv) return;
	r.ctx->OMSetRenderTargets(1, &rtv, nullptr);
	D3D11_VIEWPORT vp = { 0, 0, (float)r.width, (float)r.height, 0, 1 };
	r.ctx->RSSetViewports(1, &vp);
	if (fullRedraw) {
		r.ctx->RSSetState(r.raster.Get());
		r.ctx->RSSetScissorRects(0, nullptr);
		if (r.sceneValid && r.sceneTex) {
			r.ctx->CopyResource(backTex, r.sceneTex.Get());
		} else {
			float cl[4] = { 0.07f, 0.09f, 0.13f, 1.f };
			r.ctx->ClearRenderTargetView(rtv, cl);
		}
	} else {
		D3D11_BOX box;
		box.left = (UINT)dirty.left; box.top = (UINT)dirty.top; box.front = 0;
		box.right = (UINT)dirty.right; box.bottom = (UINT)dirty.bottom; box.back = 1;
		r.ctx->CopySubresourceRegion(backTex, 0, (UINT)dirty.left, (UINT)dirty.top, 0, r.sceneTex.Get(), 0, &box);
		r.ctx->RSSetState(r.rasterScissor.Get());
		r.ctx->RSSetScissorRects(1, &dirty);
	}

	if (r.liveInstCount > 0 && r.liveVb && r.inkLayout && r.inkVs && r.inkPs) {
		SetInkConstants(r, c->rView);
		DrawInkInstances(r, 0, r.liveInstCount, r.liveVb.Get());
	}
	if (ringOn) DrawEraserRing(r, rcx, rcy, rcr);
	if (!fullRedraw) r.ctx->RSSetScissorRects(0, nullptr);

	r.bufValid[bi] = true;
	r.bufSceneVer[bi] = r.sceneVer;
	r.bufOverlayValid[bi] = overlayValid;
	if (overlayValid) r.bufOverlay[bi] = overlay;

	RecordLiveLatency(r, livePendingArr, livePendingSample);
	CaptureBackBuffer(r);
}

static void RenderFrame(RenderCtx& r) {
	WsdCanvas* c = r.c;
	r.frameRectCount = 0;
	r.curBuf = r.bufFlip & 1;
	{
		int pc = 0;
		{ std::lock_guard<std::mutex> lk(c->mtx); pc = c->paneCount; }
		if (pc > 0) { RenderPanes(r); return; }
	}
	bool bgChanged = false, sceneChanged = false, inkChanged = false, inkTail = false;
	bool doBgUpload = false;
	unsigned argb = 0;
	size_t inkTotal = 0, inkStartF = 0;
	unsigned long long inkCapVer = 0;
	int newInstCount = 0;
	D3D11_RECT inkAddedRect = {};
	bool inkAddedValid = false;
	{
		std::lock_guard<std::mutex> lk(c->mtx);
		std::memcpy(c->rView, c->view, sizeof(c->view));
		if (c->bgDirty) {
			r.bgScratch.swap(c->bg);
			r.bgScratchW = c->bgW; r.bgScratchH = c->bgH;
			c->bgDirty = false;
			bgChanged = true; doBgUpload = true;
		}
		if (c->sceneDirty) {
			r.rSceneMode = c->sceneMode;
			r.rSceneFlags = c->sceneFlags;
			r.rPaperArgb = c->scenePaperArgb;
			std::memcpy(r.rPaper, c->scenePaper, sizeof(r.rPaper));
			std::memcpy(r.rImage, c->sceneImage, sizeof(r.rImage));
			c->sceneDirty = false;
			sceneChanged = true;
		}
		if (c->inkVersion != r.inkVer) {
			inkCapVer = c->inkVersion;
			inkTotal = c->ink.size();
			newInstCount = (int)(inkTotal / kInkFloats);
			// 追加时只传新增尾部（起始实例对齐到偶数，即 112 字节，满足 Map 偏移 16 字节对齐）
			inkStartF = r.uploadedFloats & ~(size_t)1;
			bool tailOnly = c->inkIncremental && r.instVb && inkTotal > r.uploadedFloats && inkStartF <= r.uploadedFloats
				&& (inkTotal * 4) <= (size_t)r.instCap;
			if (tailOnly) {
				r.inkScratch.assign(c->ink.begin() + inkStartF, c->ink.end());
				// 计算本次追加实例的屏幕脏区（用于场景缓存与后缓冲增量合成）
				int startInst = r.sceneInkInstances;
				if (startInst < newInstCount) {
					float box[4];
					WsdBoxInstances(box, c->ink.data(), startInst, newInstCount - startInst);
					if (WsdBoxValid(box)) {
						PageBoxToRect(r, box, inkAddedRect);
						if (!WsdRectEmpty(inkAddedRect)) inkAddedValid = true;
					}
				}
			} else {
				r.inkScratch.assign(c->ink.begin(), c->ink.end());
			}
			inkChanged = true;
			inkTail = tailOnly;
		}
		argb = c->clearArgb;
	}
	// 锁外上传：背景纹理（同尺寸复用 UpdateSubresource）与已提交墨迹实例缓冲
	if (doBgUpload) {
		bool ok = UploadBackground(r, r.bgScratch, r.bgScratchW, r.bgScratchH);
		std::lock_guard<std::mutex> lk(c->mtx);
		c->bgUploaded = ok;
		if (c->bg.empty()) c->bg.swap(r.bgScratch);
		else r.bgScratch.clear();
	}
	if (inkChanged) {
		double t0 = NowMs();
		bool ok = true;
		if (inkTail) {
			UINT off = (UINT)(inkStartF * 4);
			D3D11_MAPPED_SUBRESOURCE ms;
			if (SUCCEEDED(r.ctx->Map(r.instVb.Get(), 0, D3D11_MAP_WRITE_NO_OVERWRITE, 0, &ms))) {
				std::memcpy((uint8_t*)ms.pData + off, r.inkScratch.data(), r.inkScratch.size() * sizeof(float));
				r.ctx->Unmap(r.instVb.Get(), 0);
			} else {
				ok = false; // Map 失败：保持版本落后，下一帧整层重传
			}
		} else if (!r.inkScratch.empty()) {
			UploadInk(r, r.inkScratch);
		}
		double upMs = NowMs() - t0;
		if (ok) {
			r.uploadedFloats = inkTotal;
			r.inkVer = inkCapVer;
			r.inkInstCount = newInstCount;
		} else {
			inkChanged = false;
			inkTail = false;
			inkAddedValid = false;
			r.inkScratch.clear();
		}
		{
			std::lock_guard<std::mutex> lk(c->mtx);
			if (ok) c->uploadedVer = inkCapVer;
			c->inkIncremental = false;
			c->inkUploadMs = upMs;
		}
	}
	{
		std::lock_guard<std::mutex> lk(c->mtx);
		c->renderedSceneMode = r.rSceneMode ? 1 : 0;
		c->renderedSceneFlags = r.rSceneFlags;
		c->renderedBgW = r.bgW;
		c->renderedBgH = r.bgH;
	}
	int instCount = r.inkInstCount;
	double livePendingArr = 0, livePendingSample = 0;
	PullLiveForFrame(r, &livePendingArr, &livePendingSample);

	const bool viewChanged = std::memcmp(r.bakedView, c->rView, sizeof(r.bakedView)) != 0;
	const bool clearChanged = !r.bakedClearValid || r.bakedClearArgb != argb;
	bool needBake = !r.sceneValid || viewChanged || bgChanged || sceneChanged || clearChanged;
	if (inkChanged && !inkTail) needBake = true;
	if (inkChanged && inkTail && r.sceneInkInstances > instCount) needBake = true;
	if (!r.sceneRtv || r.sceneW != r.width || r.sceneH != r.height) needBake = true;

	if (needBake) {
		BakeScene(r, argb, instCount);
	} else if (inkChanged && instCount > r.sceneInkInstances) {
		AppendSceneInk(r, instCount, inkAddedValid ? &inkAddedRect : nullptr);
	}
	ComposeFrame(r, livePendingArr, livePendingSample);
}

// 预热墨迹管线：第一次 DrawInstanced 会触发驱动延迟编译/分配管线状态（实测首笔实时笔画多出 ~30ms），
// 在渲染线程就绪前用 1 个透明页外实例走一遍完整墨迹管线并 Present 一帧，之后第一笔不再卡。
static void WarmupInk(RenderCtx& r) {
	float dummy[kInkFloats] = { -200.f, -200.f, -200.f, -200.f, 2.f, 2.f, 0.f, 0.f, 0.f, 0.f, 0.f, 0.f, 0.f, 0.f };
	std::vector<float> v(dummy, dummy + kInkFloats);
	if (!r.instVb) UploadInk(r, v);
	if (!r.liveVb) UploadLive(r, v);
	if (!r.instVb || !r.liveVb) return;
	r.curBuf = r.bufFlip & 1;
	ID3D11RenderTargetView* wrtv = r.rtv.Get();
	if (!wrtv) return;
	struct { float row0[4]; float row1[4]; float screen[4]; float img[4]; } u;
	u.row0[0] = 1; u.row0[1] = 0; u.row0[2] = 0; u.row0[3] = 0;
	u.row1[0] = 0; u.row1[1] = 1; u.row1[2] = 0; u.row1[3] = 0;
	u.screen[0] = 1.f / (float)r.width; u.screen[1] = 1.f / (float)r.height; u.screen[2] = 0; u.screen[3] = 0;
	u.img[0] = 1; u.img[1] = 1; u.img[2] = 0; u.img[3] = 0;
	r.ctx->UpdateSubresource(r.cb.Get(), 0, nullptr, &u, 0, 0);
	r.ctx->OMSetRenderTargets(1, &wrtv, nullptr);
	D3D11_VIEWPORT vp = { 0, 0, (float)r.width, (float)r.height, 0, 1 };
	r.ctx->RSSetViewports(1, &vp);
	r.ctx->RSSetState(r.raster.Get());
	float cl[4] = { 0.07f, 0.09f, 0.13f, 1.f };
	r.ctx->ClearRenderTargetView(wrtv, cl);
	ID3D11Buffer* cbs[] = { r.cb.Get() };
	r.ctx->VSSetConstantBuffers(0, 1, cbs);
	UINT strides[2] = { 8, (UINT)(kInkFloats * 4) };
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
	// 预热场景缓存管线（四边形 + 墨迹 + 合成 blit），把驱动首次管线编译成本挪到就绪之前。
	{
		float saveView[6];
		std::memcpy(saveView, r.c->rView, sizeof(saveView));
		r.rSceneMode = true;
		r.rSceneFlags = 1;
		r.rPaperArgb = 0xFFFFFFFFu;
		float paper[24] = { 0, 0, 0, 0,  1, 0, 1, 0,  1, 1, 1, 1,  0, 0, 0, 0,  1, 1, 1, 1,  0, 1, 0, 1 };
		std::memcpy(r.rPaper, paper, sizeof(paper));
		BakeScene(r, 0xFF000000u, 0);
		ComposeFrame(r, 0, 0);
		r.sceneValid = false;
		r.bufValid[0] = false;
		r.bufValid[1] = false;
		r.bufOverlayValid[0] = false;
		r.bufOverlayValid[1] = false;
		r.sceneLogCount = 0;
		r.sceneVer = 0;
		r.bufSceneVer[0] = 0;
		r.bufSceneVer[1] = 0;
		r.bakedClearValid = false;
		r.sceneInkInstances = 0;
		r.rSceneMode = false;
		r.rSceneFlags = 0;
		r.rPaperArgb = 0xFFFFFFFFu;
		std::memset(r.rPaper, 0, sizeof(r.rPaper));
		std::memset(r.rImage, 0, sizeof(r.rImage));
		std::memcpy(r.c->rView, saveView, sizeof(saveView));
	}
	PresentBack(r, 1, 0);
	r.inkInstCount = 0;
	r.liveInstCount = 0;
	r.liveRectValid = false;
	r.liveBoxValid = false;
	r.uploadedFloats = 0;
	r.liveVer = 0;
	r.liveUploadedFloats = 0;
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
		if (!r.offTex || r.offW != w || r.offH != h) {
			r.offRtv.Reset(); r.offTex.Reset(); r.offStaging.Reset();
			r.offW = r.offH = 0;
			D3D11_TEXTURE2D_DESC td = {};
			td.Width = (UINT)w; td.Height = (UINT)h; td.MipLevels = 1; td.ArraySize = 1;
			td.Format = DXGI_FORMAT_B8G8R8A8_UNORM; td.SampleDesc = { 1, 0 };
			td.Usage = D3D11_USAGE_DEFAULT; td.BindFlags = D3D11_BIND_RENDER_TARGET;
			if (SUCCEEDED(r.dev->CreateTexture2D(&td, nullptr, &r.offTex)) && SUCCEEDED(r.dev->CreateRenderTargetView(r.offTex.Get(), nullptr, &r.offRtv))) {
				td.Usage = D3D11_USAGE_STAGING; td.BindFlags = 0; td.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
				if (SUCCEEDED(r.dev->CreateTexture2D(&td, nullptr, &r.offStaging))) { r.offW = w; r.offH = h; }
				else { r.offRtv.Reset(); r.offTex.Reset(); }
			} else { r.offRtv.Reset(); r.offTex.Reset(); }
		}
		if (r.offTex && r.offRtv && r.offStaging) {
			ID3D11Texture2D* tex = r.offTex.Get();
			ID3D11RenderTargetView* rtv = r.offRtv.Get();
			ID3D11ShaderResourceView* bgs = nullptr;
			if ((flags & 2) && bgW > 0 && bgH > 0 && (int)bg.size() >= bgW * bgH) {
				if (!r.offBgTex || r.offBgW != bgW || r.offBgH != bgH) {
					r.offBgSrv.Reset(); r.offBgTex.Reset(); r.offBgW = r.offBgH = 0;
					D3D11_TEXTURE2D_DESC bd = {};
					bd.Width = (UINT)bgW; bd.Height = (UINT)bgH; bd.MipLevels = 1; bd.ArraySize = 1;
					bd.Format = DXGI_FORMAT_B8G8R8A8_UNORM; bd.SampleDesc = { 1, 0 };
					bd.Usage = D3D11_USAGE_DEFAULT; bd.BindFlags = D3D11_BIND_SHADER_RESOURCE;
					D3D11_SUBRESOURCE_DATA sd = { bg.data(), (UINT)(bgW * 4), 0 };
					if (SUCCEEDED(r.dev->CreateTexture2D(&bd, &sd, &r.offBgTex)) && SUCCEEDED(r.dev->CreateShaderResourceView(r.offBgTex.Get(), nullptr, &r.offBgSrv))) {
						r.offBgW = bgW; r.offBgH = bgH;
					} else { r.offBgSrv.Reset(); r.offBgTex.Reset(); }
				} else {
					r.ctx->UpdateSubresource(r.offBgTex.Get(), 0, nullptr, bg.data(), (UINT)(bgW * 4), 0);
				}
				if (r.offBgSrv) bgs = r.offBgSrv.Get();
			}
			ID3D11Buffer* inkVb = nullptr;
			int inkInst = inkCount;
			if (inkInst > 0 && (int)ink.size() >= inkInst * kInkFloats) {
				UINT bytes = (UINT)((size_t)inkInst * kInkFloats * sizeof(float));
				if (bytes > (UINT)r.offInkCap) {
					r.offInkVb.Reset();
					UINT cap = 65536;
					UINT want = bytes + bytes / 2;
					while (cap < want) cap *= 2;
					D3D11_BUFFER_DESC ibd = {};
					ibd.ByteWidth = cap; ibd.Usage = D3D11_USAGE_DYNAMIC;
					ibd.BindFlags = D3D11_BIND_VERTEX_BUFFER; ibd.CPUAccessFlags = D3D11_CPU_ACCESS_WRITE;
					if (SUCCEEDED(r.dev->CreateBuffer(&ibd, nullptr, &r.offInkVb))) r.offInkCap = (int)cap;
					else r.offInkCap = 0;
				}
				if (r.offInkVb) {
					D3D11_MAPPED_SUBRESOURCE ms;
					if (SUCCEEDED(r.ctx->Map(r.offInkVb.Get(), 0, D3D11_MAP_WRITE_DISCARD, 0, &ms))) {
						std::memcpy(ms.pData, ink.data(), bytes);
						r.ctx->Unmap(r.offInkVb.Get(), 0);
						inkVb = r.offInkVb.Get();
					} else inkInst = 0;
				} else inkInst = 0;
			} else inkInst = 0;
			r.ctx->OMSetRenderTargets(1, &rtv, nullptr);
			D3D11_VIEWPORT vp = { 0, 0, (float)w, (float)h, 0, 1 };
			r.ctx->RSSetViewports(1, &vp);
			r.ctx->RSSetState(r.raster.Get());
			float white[4] = { 1, 1, 1, 1 };
			r.ctx->ClearRenderTargetView(rtv, white);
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
					drawQuad(image, bgs, 1.f, 1.f, 1.f, 1.f);
				}
			}
			if (inkInst > 0 && inkVb && r.inkLayout && r.inkVs && r.inkPs) {
				struct { float row0[4]; float row1[4]; float screen[4]; float img[4]; } iu;
				iu.row0[0] = view[0]; iu.row0[1] = view[1]; iu.row0[2] = view[4]; iu.row0[3] = 0;
				iu.row1[0] = view[2]; iu.row1[1] = view[3]; iu.row1[2] = view[5]; iu.row1[3] = 0;
				iu.screen[0] = 1.f / (float)w; iu.screen[1] = 1.f / (float)h; iu.screen[2] = 0; iu.screen[3] = 0;
				iu.img[0] = 1.f; iu.img[1] = 1.f; iu.img[2] = 0; iu.img[3] = 0;
				r.ctx->UpdateSubresource(r.cb.Get(), 0, nullptr, &iu, 0, 0);
				ID3D11Buffer* vbs[2] = { r.quadVb.Get(), inkVb };
				UINT strides[2] = { 8, (UINT)(kInkFloats * 4) };
				UINT offsets[2] = { 0, 0 };
				r.ctx->IASetInputLayout(r.inkLayout.Get());
				r.ctx->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
				r.ctx->IASetVertexBuffers(0, 2, vbs, strides, offsets);
				r.ctx->VSSetShader(r.inkVs.Get(), nullptr, 0);
				r.ctx->PSSetShader(r.inkPs.Get(), nullptr, 0);
				r.ctx->OMSetBlendState(r.blend.Get(), nullptr, 0xFFFFFFFF);
				r.ctx->DrawInstanced(6, (UINT)inkInst, 0, 0);
			}
			// 回读（复用 staging 纹理）
			r.ctx->CopyResource(r.offStaging.Get(), tex);
			D3D11_MAPPED_SUBRESOURCE ms;
			if (SUCCEEDED(r.ctx->Map(r.offStaging.Get(), 0, D3D11_MAP_READ, 0, &ms))) {
				out.resize((size_t)w * h * 4);
				for (int y = 0; y < h; y++) {
					std::memcpy(out.data() + (size_t)y * w * 4, (const uint8_t*)ms.pData + (size_t)y * ms.RowPitch, (size_t)w * 4);
				}
				r.ctx->Unmap(r.offStaging.Get(), 0);
				ok = true;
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
		c->failed = true;
		c->ready = true;
		// 销毁窗口句柄由调用方负责
		return 0;
	}
	double last = NowMs(), winStart = last, winMax = 0;
	int winFrames = 0;
	WarmupInk(r);
	last = NowMs(); winStart = last;
	r.sceneValid = false;
	c->ready = true;
	c->dirty = true;
	while (!c->stop.load() && !c->deviceLost.load()) {
		// 事件驱动：只有状态变化（dirty）才渲染并 Present；空闲阻塞等待，不再每帧全量重画。
		bool work = c->dirty.exchange(false, std::memory_order_acq_rel);
		int nw = c->pendingW.exchange(0), nh = c->pendingH.exchange(0);
		if (nw > 0 && nh > 0 && (nw != r.width || nh != r.height)) {
			r.width = nw; r.height = nh;
			c->curW = nw; c->curH = nh;
			r.ctx->OMSetRenderTargets(0, nullptr, nullptr);
			r.rtv.Reset(); r.back.Reset();
			if (SUCCEEDED(r.sc->ResizeBuffers(2, (UINT)r.width, (UINT)r.height, DXGI_FORMAT_B8G8R8A8_UNORM, r.tearing ? DXGI_SWAP_CHAIN_FLAG_ALLOW_TEARING : 0))) {
				if (SUCCEEDED(r.sc->GetBuffer(0, IID_PPV_ARGS(&r.back)))) r.dev->CreateRenderTargetView(r.back.Get(), nullptr, &r.rtv);
			}
			r.sceneValid = false; // 场景缓存随尺寸重建
			r.bufValid[0] = false; r.bufValid[1] = false;
			r.bufOverlayValid[0] = false; r.bufOverlayValid[1] = false;
			r.bufSceneVer[0] = 0; r.bufSceneVer[1] = 0;
			r.sceneLogCount = 0;
			work = true;
		}
		if (c->resetStats.exchange(false)) {
			winFrames = 0; winMax = 0; winStart = NowMs(); last = winStart;
		}
		if (c->simLost.exchange(false)) {
			c->deviceLost = true;
			c->failed = true;
			break;
		}
		bool hasOff = false;
		{ std::lock_guard<std::mutex> lk(c->offMtx); hasOff = c->offReq; }
		if (!work && !hasOff) {
			WaitForSingleObject(c->wakeEvent, 100); // 唤醒立即返回；超时仅兜底轮询
			continue;
		}
		if (work) {
			RenderFrame(r);
			HRESULT phr = c->vsync.load() ? PresentBack(r, 1, 0) : PresentBack(r, 0, r.tearing ? DXGI_PRESENT_ALLOW_TEARING : 0);
			if (phr == DXGI_ERROR_DEVICE_REMOVED || phr == DXGI_ERROR_DEVICE_RESET || phr == DXGI_ERROR_DEVICE_HUNG) {
				c->deviceLost = true;
				c->failed = true;
				break;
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
		if (hasOff) ProcessOffscreen(r);
	}
	return 0;
}
