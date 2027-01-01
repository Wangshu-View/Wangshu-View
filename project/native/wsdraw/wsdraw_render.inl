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
		c->renderedSceneMode = r.rSceneMode ? 1 : 0;
		c->renderedSceneFlags = r.rSceneFlags;
		c->renderedBgW = r.bgW;
		c->renderedBgH = r.bgH;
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

