// WangshuInkGpu —— 望舒展台 GPU 墨迹渲染层（D3D9Ex + HLSL，D3DImage 直连 WPF）
// 参考 Inkeys3 Draw3 引擎的分层与 GPU 化思路：
//   * 已提交笔迹几何常驻 GPU 顶点缓冲（L2），新增笔迹增量追加；
//   * 实时笔迹（L0）单独一条动态顶点缓冲，每帧只更新它；
//   * 每帧只做：清屏透明 + 一次 DrawPrimitive(已提交) + 一次 DrawPrimitive(实时)；
//   * 片元着色器用胶囊 SDF + fwidth 做解析抗锯齿（无锯齿边、与缩放无关的 1px 羽化）；
//   * 渲染目标为 A8R8G8B8 预乘 alpha 表面，直接交给 WPF D3DImage 合成，可被 WPF 控件覆盖。
// 仅依赖 d3d9.dll / d3dcompiler_47.dll（Windows 8.1+ 系统自带）。
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <d3d9.h>
#include <d3dcompiler.h>
#include <vector>
#include <string>
#include <cmath>
#include <cstring>

#pragma comment(lib, "d3d9.lib")
#pragma comment(lib, "d3dcompiler.lib")

namespace {

struct Vtx {
	float px, py;   // 顶点位置（画布坐标）
	float ax, ay;   // 线段起点 A（画布坐标）
	float bx, by;   // 线段终点 B（画布坐标），A==B 时退化为圆
	float r0, r1;   // A/B 处的半径（画布坐标）
	float cr, cg, cb, ca; // 颜色（0..1 线性，未预乘）
};
static_assert(sizeof(Vtx) == 48, "vertex size");

const char* kVsSource =
	"float4 g_view : register(c0);\n"
	"float4 g_screen : register(c1);\n"
	"struct VSOut {\n"
	"  float4 pos : POSITION;\n"
	"  float2 a : TEXCOORD0;\n"
	"  float2 b : TEXCOORD1;\n"
	"  float2 r : TEXCOORD2;\n"
	"  float2 dev : TEXCOORD3;\n"
	"  float4 color : COLOR0;\n"
	"};\n"
	"VSOut main(float2 pos : POSITION, float2 a : TEXCOORD0, float2 b : TEXCOORD1,\n"
	"           float2 r : TEXCOORD2, float4 color : COLOR0) {\n"
	"  VSOut o;\n"
	"  float2 s = g_view.xy;\n"
	"  float2 o2 = g_view.zw;\n"
	"  float2 devP = pos * s + o2;\n"
	"  float2 devA = a * s + o2;\n"
	"  float2 devB = b * s + o2;\n"
	"  float2 devR = r * s;\n"
	"  o.pos = float4(devP.x * g_screen.x * 2.0 - 1.0, 1.0 - devP.y * g_screen.y * 2.0, 0.0, 1.0);\n"
	"  o.a = devA;\n"
	"  o.b = devB;\n"
	"  o.r = devR;\n"
	"  o.dev = devP;\n"
	"  o.color = color;\n"
	"  return o;\n"
	"}\n";

const char* kPsSource =
	"float4 main(float2 a : TEXCOORD0, float2 b : TEXCOORD1, float2 r : TEXCOORD2,\n"
	"            float2 dev : TEXCOORD3, float4 color : COLOR0) : COLOR0 {\n"
	"  float2 pa = dev - a;\n"
	"  float2 ba = b - a;\n"
	"  float len2 = max(dot(ba, ba), 1e-6);\n"
	"  float h = saturate(dot(pa, ba) / len2);\n"
	"  float2 q = a + ba * h;\n"
	"  float rad = lerp(r.x, r.y, h);\n"
	"  float d = length(dev - q) - rad;\n"
	"  float cov = saturate(0.5 - d);\n"
	"  float al = color.a * cov;\n"
	"  return float4(color.rgb * al, al);\n"
	"}\n";

struct Device {
	IDirect3D9Ex* d3d = nullptr;
	IDirect3DDevice9Ex* dev = nullptr;
	IDirect3DVertexDeclaration9* decl = nullptr;
	IDirect3DVertexShader9* vs = nullptr;
	IDirect3DPixelShader9* ps = nullptr;
	HWND hwnd = nullptr;
	int refs = 0;
};

struct Target {
	Device* device = nullptr;
	IDirect3DTexture9* rt = nullptr;
	IDirect3DSurface9* surface = nullptr;
	int width = 0;
	int height = 0;
	int refs = 0;

	// 已提交笔迹（L2）：CPU 影子 + 常驻动态 VB
	std::vector<Vtx> committed;
	IDirect3DVertexBuffer9* committedVb = nullptr;
	int committedCap = 0;
	int committedVerts = 0;

	// 实时笔迹（L0）
	IDirect3DVertexBuffer9* liveVb = nullptr;
	int liveCap = 0;
	int liveVerts = 0;

	float view[4] = { 1.f, 1.f, 0.f, 0.f }; // scaleX, scaleY, offX, offY（已含 dpi）
	bool dirty = true;
};

Device* g_dev = nullptr;
std::string g_err;

LRESULT CALLBACK HiddenProc(HWND h, UINT m, WPARAM w, LPARAM l) { return DefWindowProcW(h, m, w, l); }

HWND GetHiddenWindow() {
	static HWND wnd = nullptr;
	if (wnd) return wnd;
	WNDCLASSW wc;
	std::memset(&wc, 0, sizeof(wc));
	wc.lpfnWndProc = HiddenProc;
	wc.hInstance = GetModuleHandleW(nullptr);
	wc.lpszClassName = L"WangshuInkGpuHidden";
	RegisterClassW(&wc);
	wnd = CreateWindowExW(0, L"WangshuInkGpuHidden", L"", WS_POPUP, 0, 0, 8, 8, nullptr, nullptr, wc.hInstance, nullptr);
	return wnd;
}

void SetErr(const char* msg) { g_err = msg ? msg : ""; }

bool CompileShader(const char* src, const char* profile, ID3DBlob** out) {
	ID3DBlob* blob = nullptr;
	ID3DBlob* errors = nullptr;
	HRESULT hr = D3DCompile(src, std::strlen(src), nullptr, nullptr, nullptr, "main", profile, D3DCOMPILE_OPTIMIZATION_LEVEL3, 0, &blob, &errors);
	if (FAILED(hr)) {
		if (errors) {
			g_err = std::string("shader: ") + static_cast<const char*>(errors->GetBufferPointer());
			errors->Release();
		} else {
			SetErr("shader compile failed");
		}
		if (blob) blob->Release();
		return false;
	}
	if (errors) errors->Release();
	*out = blob;
	return true;
}

Device* EnsureDevice() {
	if (g_dev) return g_dev;
	Device* d = new Device();
	HRESULT hr = Direct3DCreate9Ex(D3D_SDK_VERSION, &d->d3d);
	if (FAILED(hr) || !d->d3d) { SetErr("Direct3DCreate9Ex failed"); delete d; return nullptr; }
	d->hwnd = GetHiddenWindow();
	if (!d->hwnd) { SetErr("hidden window failed"); d->d3d->Release(); delete d; return nullptr; }
	D3DPRESENT_PARAMETERS pp;
	std::memset(&pp, 0, sizeof(pp));
	pp.Windowed = TRUE;
	pp.SwapEffect = D3DSWAPEFFECT_DISCARD;
	pp.hDeviceWindow = d->hwnd;
	pp.BackBufferWidth = 8;
	pp.BackBufferHeight = 8;
	pp.BackBufferCount = 1;
	pp.BackBufferFormat = D3DFMT_X8R8G8B8;
	pp.PresentationInterval = D3DPRESENT_INTERVAL_IMMEDIATE;
	DWORD flags = D3DCREATE_HARDWARE_VERTEXPROCESSING | D3DCREATE_FPU_PRESERVE;
	hr = d->d3d->CreateDeviceEx(D3DADAPTER_DEFAULT, D3DDEVTYPE_HAL, d->hwnd, flags, &pp, nullptr, &d->dev);
	if (FAILED(hr) || !d->dev) { SetErr("CreateDeviceEx(HAL) failed"); d->d3d->Release(); delete d; return nullptr; }

	D3DCAPS9 caps;
	if (SUCCEEDED(d->dev->GetDeviceCaps(&caps))) {
		if (caps.VertexShaderVersion < D3DVS_VERSION(3, 0) || caps.PixelShaderVersion < D3DPS_VERSION(3, 0)) {
			SetErr("shader model 3.0 required");
			d->dev->Release(); d->d3d->Release(); delete d; return nullptr;
		}
	}

	ID3DBlob* vsBlob = nullptr;
	ID3DBlob* psBlob = nullptr;
	if (!CompileShader(kVsSource, "vs_3_0", &vsBlob)) { d->dev->Release(); d->d3d->Release(); delete d; return nullptr; }
	if (!CompileShader(kPsSource, "ps_3_0", &psBlob)) { vsBlob->Release(); SetErr("ps_3_0 compile failed"); d->dev->Release(); d->d3d->Release(); delete d; return nullptr; }
	hr = d->dev->CreateVertexShader(static_cast<const DWORD*>(vsBlob->GetBufferPointer()), &d->vs);
	if (SUCCEEDED(hr)) hr = d->dev->CreatePixelShader(static_cast<const DWORD*>(psBlob->GetBufferPointer()), &d->ps);
	vsBlob->Release();
	psBlob->Release();
	if (FAILED(hr)) { SetErr("CreateShader failed"); d->dev->Release(); d->d3d->Release(); delete d; return nullptr; }

	D3DVERTEXELEMENT9 elements[] = {
		{ 0, 0, D3DDECLTYPE_FLOAT2, D3DDECLMETHOD_DEFAULT, D3DDECLUSAGE_POSITION, 0 },
		{ 0, 8, D3DDECLTYPE_FLOAT2, D3DDECLMETHOD_DEFAULT, D3DDECLUSAGE_TEXCOORD, 0 },
		{ 0, 16, D3DDECLTYPE_FLOAT2, D3DDECLMETHOD_DEFAULT, D3DDECLUSAGE_TEXCOORD, 1 },
		{ 0, 24, D3DDECLTYPE_FLOAT2, D3DDECLMETHOD_DEFAULT, D3DDECLUSAGE_TEXCOORD, 2 },
		{ 0, 32, D3DDECLTYPE_FLOAT4, D3DDECLMETHOD_DEFAULT, D3DDECLUSAGE_COLOR, 0 },
		D3DDECL_END()
	};
	hr = d->dev->CreateVertexDeclaration(elements, &d->decl);
	if (FAILED(hr)) { SetErr("CreateVertexDeclaration failed"); d->dev->Release(); d->d3d->Release(); delete d; return nullptr; }

	g_dev = d;
	return d;
}

void ReleaseDeviceIfUnused() {
	if (g_dev && g_dev->refs <= 0) {
		if (g_dev->decl) g_dev->decl->Release();
		if (g_dev->vs) g_dev->vs->Release();
		if (g_dev->ps) g_dev->ps->Release();
		if (g_dev->dev) g_dev->dev->Release();
		if (g_dev->d3d) g_dev->d3d->Release();
		delete g_dev;
		g_dev = nullptr;
	}
}

bool CreateTargetRender(Target* t, int w, int h) {
	if (t->rt) { t->rt->Release(); t->rt = nullptr; }
	if (t->surface) { t->surface->Release(); t->surface = nullptr; }
	IDirect3DTexture9* tex = nullptr;
	HRESULT hr = t->device->dev->CreateTexture((UINT)w, (UINT)h, 1, D3DUSAGE_RENDERTARGET, D3DFMT_A8R8G8B8, D3DPOOL_DEFAULT, &tex, nullptr);
	if (FAILED(hr) || !tex) { SetErr("CreateTexture(RT) failed"); return false; }
	IDirect3DSurface9* surf = nullptr;
	hr = tex->GetSurfaceLevel(0, &surf);
	if (FAILED(hr) || !surf) { tex->Release(); SetErr("GetSurfaceLevel failed"); return false; }
	t->rt = tex;
	t->surface = surf;
	t->width = w;
	t->height = h;
	t->dirty = true;
	return true;
}

bool EnsureVb(IDirect3DDevice9Ex* dev, IDirect3DVertexBuffer9** vb, int* cap, int needVerts, bool* recreated) {
	if (recreated) *recreated = false;
	if (*cap >= needVerts && *vb) return true;
	int newCap = *cap > 0 ? *cap : 1024;
	while (newCap < needVerts) newCap = newCap + newCap / 2 + 64;
	IDirect3DVertexBuffer9* nb = nullptr;
	HRESULT hr = dev->CreateVertexBuffer((UINT)(newCap * sizeof(Vtx)), D3DUSAGE_DYNAMIC | D3DUSAGE_WRITEONLY, 0, D3DPOOL_DEFAULT, &nb, nullptr);
	if (FAILED(hr) || !nb) { SetErr("CreateVertexBuffer failed"); return false; }
	if (*vb) (*vb)->Release();
	*vb = nb;
	*cap = newCap;
	if (recreated) *recreated = true;
	return true;
}

bool UploadRange(IDirect3DDevice9Ex* dev, IDirect3DVertexBuffer9* vb, int startVerts, const Vtx* data, int count, bool discard) {
	if (count <= 0) return true;
	void* p = nullptr;
	HRESULT hr = vb->Lock((UINT)(startVerts * sizeof(Vtx)), (UINT)(count * sizeof(Vtx)), &p, discard ? D3DLOCK_DISCARD : D3DLOCK_NOOVERWRITE);
	if (FAILED(hr) || !p) { SetErr("vb Lock failed"); return false; }
	std::memcpy(p, data, (size_t)count * sizeof(Vtx));
	vb->Unlock();
	return true;
}

float ClampF(float v, float lo, float hi) { return v < lo ? lo : (v > hi ? hi : v); }

// 构建胶囊/圆角几何：每个节点一个圆 + 每对相邻节点一个梯形，全部 padded 以便片元阶段解析抗锯齿
void EmitQuad(std::vector<Vtx>& out, float x0, float y0, float x1, float y1, float x2, float y2, float x3, float y3,
              float ax, float ay, float bx, float by, float r0, float r1, float cr, float cg, float cb, float ca) {
	Vtx a = { x0, y0, ax, ay, bx, by, r0, r1, cr, cg, cb, ca };
	Vtx b = { x1, y1, ax, ay, bx, by, r0, r1, cr, cg, cb, ca };
	Vtx c = { x2, y2, ax, ay, bx, by, r0, r1, cr, cg, cb, ca };
	Vtx d = { x3, y3, ax, ay, bx, by, r0, r1, cr, cg, cb, ca };
	out.push_back(a); out.push_back(b); out.push_back(c);
	out.push_back(a); out.push_back(c); out.push_back(d);
}

const float kPad = 2.0f; // 画布坐标下的羽化留边

void BuildVertices(const float* nodes, int count, DWORD color, std::vector<Vtx>& out) {
	// nodes: [x, y, r] * count
	if (count <= 0) return;
	float ca = ((color >> 24) & 255) / 255.0f;
	float cr = ((color >> 16) & 255) / 255.0f;
	float cg = ((color >> 8) & 255) / 255.0f;
	float cb = (color & 255) / 255.0f;
	for (int i = 0; i < count; i++) {
		float x = nodes[i * 3 + 0], y = nodes[i * 3 + 1], r = nodes[i * 3 + 2];
		if (r <= 0.f) continue;
		float e = r + kPad;
		EmitQuad(out, x - e, y - e, x + e, y - e, x + e, y + e, x - e, y + e, x, y, x, y, r, r, cr, cg, cb, ca);
	}
	for (int i = 0; i + 1 < count; i++) {
		float ax = nodes[i * 3 + 0], ay = nodes[i * 3 + 1], ar = nodes[i * 3 + 2];
		float bx = nodes[(i + 1) * 3 + 0], by = nodes[(i + 1) * 3 + 1], br = nodes[(i + 1) * 3 + 2];
		if (ar <= 0.f && br <= 0.f) continue;
		float dx = bx - ax, dy = by - ay;
		float len = std::sqrt(dx * dx + dy * dy);
		if (len < 1e-6f) continue;
		dx /= len; dy /= len;
		float nx = -dy, ny = dx;
		float slack = std::fabs(br - ar) * 0.5f;
		float ea = (ar > 0.f ? ar : 0.f) + kPad + slack;
		float eb = (br > 0.f ? br : 0.f) + kPad + slack;
		EmitQuad(out,
			ax - nx * ea, ay - ny * ea,
			ax + nx * ea, ay + ny * ea,
			bx + nx * eb, by + ny * eb,
			bx - nx * eb, by - ny * eb,
			ax, ay, bx, by, ar > 0.f ? ar : 0.f, br > 0.f ? br : 0.f, cr, cg, cb, ca);
	}
}

} // namespace

extern "C" {

__declspec(dllexport) const char* wsg_last_error() { return g_err.c_str(); }

__declspec(dllexport) int wsg_available() {
	__try {
		return EnsureDevice() != nullptr ? 1 : 0;
	} __except (EXCEPTION_EXECUTE_HANDLER) {
		SetErr("exception in wsg_available");
		return 0;
	}
}

__declspec(dllexport) void wsg_shutdown() {
	ReleaseDeviceIfUnused();
}

__declspec(dllexport) void* wsg_target_create(int width, int height) {
	Device* d = EnsureDevice();
	if (!d) return nullptr;
	Target* t = new Target();
	t->device = d;
	if (width < 1) width = 1;
	if (height < 1) height = 1;
	if (!CreateTargetRender(t, width, height)) {
		delete t;
		return nullptr;
	}
	d->refs++;
	return t;
}

__declspec(dllexport) void wsg_target_destroy(void* handle) {
	Target* t = static_cast<Target*>(handle);
	if (!t) return;
	if (t->committedVb) t->committedVb->Release();
	if (t->liveVb) t->liveVb->Release();
	if (t->surface) t->surface->Release();
	if (t->rt) t->rt->Release();
	if (t->device) t->device->refs--;
	ReleaseDeviceIfUnused();
	delete t;
}

__declspec(dllexport) void* wsg_target_surface(void* handle) {
	Target* t = static_cast<Target*>(handle);
	return t ? static_cast<void*>(t->surface) : nullptr;
}

__declspec(dllexport) int wsg_target_resize(void* handle, int width, int height) {
	Target* t = static_cast<Target*>(handle);
	if (!t) return 0;
	if (width < 1) width = 1;
	if (height < 1) height = 1;
	if (t->width == width && t->height == height && t->surface) return 1;
	return CreateTargetRender(t, width, height) ? 1 : 0;
}

__declspec(dllexport) void wsg_set_view(void* handle, float scaleX, float scaleY, float offsetX, float offsetY) {
	Target* t = static_cast<Target*>(handle);
	if (!t) return;
	if (t->view[0] != scaleX || t->view[1] != scaleY || t->view[2] != offsetX || t->view[3] != offsetY) {
		t->view[0] = scaleX; t->view[1] = scaleY; t->view[2] = offsetX; t->view[3] = offsetY;
		t->dirty = true;
	}
}

// verts: 每顶点 9 个 float（px,py, ax,ay, bx,by, r0,r1, colorBits）
__declspec(dllexport) int wsg_set_committed(void* handle, const float* verts, int vertexCount) {
	Target* t = static_cast<Target*>(handle);
	if (!t) return 0;
	__try {
		t->committed.clear();
		if (vertexCount > 0 && verts) {
			t->committed.resize((size_t)vertexCount);
			std::memcpy(t->committed.data(), verts, (size_t)vertexCount * sizeof(Vtx));
		}
		t->committedVerts = vertexCount > 0 ? vertexCount : 0;
		if (t->committedVerts > 0) {
			bool recreated = false;
			if (!EnsureVb(t->device->dev, &t->committedVb, &t->committedCap, t->committedVerts, &recreated)) return 0;
			if (!UploadRange(t->device->dev, t->committedVb, 0, t->committed.data(), t->committedVerts, true)) return 0;
		}
		t->dirty = true;
		return 1;
	} __except (EXCEPTION_EXECUTE_HANDLER) { SetErr("exception in set_committed"); return 0; }
}

__declspec(dllexport) int wsg_append_committed(void* handle, const float* verts, int vertexCount) {
	Target* t = static_cast<Target*>(handle);
	if (!t || vertexCount <= 0 || !verts) return vertexCount <= 0 ? 1 : 0;
	__try {
		int old = t->committedVerts;
		int need = old + vertexCount;
		size_t oldSize = t->committed.size();
		t->committed.resize(oldSize + (size_t)vertexCount);
		std::memcpy(t->committed.data() + oldSize, verts, (size_t)vertexCount * sizeof(Vtx));
		bool recreated = false;
		if (!EnsureVb(t->device->dev, &t->committedVb, &t->committedCap, need, &recreated)) return 0;
		if (recreated || old == 0) {
			// 新缓冲（或首个笔迹）：整段上传
			if (!UploadRange(t->device->dev, t->committedVb, 0, t->committed.data(), need, true)) return 0;
		} else {
			// 已有缓冲有余量：只追加新段（L2 增量，不重传旧笔迹）
			if (!UploadRange(t->device->dev, t->committedVb, old, t->committed.data() + oldSize, vertexCount, false)) return 0;
		}
		t->committedVerts = need;
		t->dirty = true;
		return 1;
	} __except (EXCEPTION_EXECUTE_HANDLER) { SetErr("exception in append_committed"); return 0; }
}

__declspec(dllexport) int wsg_clear_committed(void* handle) {
	Target* t = static_cast<Target*>(handle);
	if (!t) return 0;
	t->committed.clear();
	t->committedVerts = 0;
	t->dirty = true;
	return 1;
}

__declspec(dllexport) int wsg_set_live(void* handle, const float* verts, int vertexCount) {
	Target* t = static_cast<Target*>(handle);
	if (!t) return 0;
	__try {
		if (vertexCount <= 0 || !verts) {
			t->liveVerts = 0;
			t->dirty = true;
			return 1;
		}
		bool liveRecreated = false;
		if (!EnsureVb(t->device->dev, &t->liveVb, &t->liveCap, vertexCount, &liveRecreated)) return 0;
		if (!UploadRange(t->device->dev, t->liveVb, 0, reinterpret_cast<const Vtx*>(verts), vertexCount, true)) return 0;
		t->liveVerts = vertexCount;
		t->dirty = true;
		return 1;
	} __except (EXCEPTION_EXECUTE_HANDLER) { SetErr("exception in set_live"); return 0; }
}

__declspec(dllexport) int wsg_render(void* handle) {
	Target* t = static_cast<Target*>(handle);
	if (!t || !t->surface || !t->device || !t->device->dev) return 0;
	IDirect3DDevice9Ex* dev = t->device->dev;
	__try {
		dev->SetRenderTarget(0, t->surface);
		dev->SetDepthStencilSurface(nullptr);
		D3DVIEWPORT9 vp;
		vp.X = 0; vp.Y = 0; vp.Width = (DWORD)t->width; vp.Height = (DWORD)t->height; vp.MinZ = 0.f; vp.MaxZ = 1.f;
		dev->SetViewport(&vp);
		dev->BeginScene();
		dev->Clear(0, nullptr, D3DCLEAR_TARGET, 0x00000000, 1.0f, 0);
		dev->SetRenderState(D3DRS_ZENABLE, FALSE);
		dev->SetRenderState(D3DRS_CULLMODE, D3DCULL_NONE);
		dev->SetRenderState(D3DRS_LIGHTING, FALSE);
		dev->SetRenderState(D3DRS_ALPHABLENDENABLE, TRUE);
		dev->SetRenderState(D3DRS_SEPARATEALPHABLENDENABLE, FALSE);
		dev->SetRenderState(D3DRS_SRCBLEND, D3DBLEND_ONE);
		dev->SetRenderState(D3DRS_DESTBLEND, D3DBLEND_INVSRCALPHA);
		dev->SetRenderState(D3DRS_ALPHATESTENABLE, FALSE);
		dev->SetRenderState(D3DRS_STENCILENABLE, FALSE);
		dev->SetRenderState(D3DRS_SCISSORTESTENABLE, FALSE);
		dev->SetRenderState(D3DRS_COLORWRITEENABLE, D3DCOLORWRITEENABLE_RED | D3DCOLORWRITEENABLE_GREEN | D3DCOLORWRITEENABLE_BLUE | D3DCOLORWRITEENABLE_ALPHA);
		dev->SetVertexShader(t->device->vs);
		dev->SetPixelShader(t->device->ps);
		dev->SetVertexDeclaration(t->device->decl);
		dev->SetTexture(0, nullptr);
		float consts[8] = { t->view[0], t->view[1], t->view[2], t->view[3], 1.0f / (float)t->width, 1.0f / (float)t->height, 0.f, 0.f };
		dev->SetVertexShaderConstantF(0, consts, 2);

		if (t->committedVerts > 0 && t->committedVb) {
			dev->SetStreamSource(0, t->committedVb, 0, sizeof(Vtx));
			dev->DrawPrimitive(D3DPT_TRIANGLELIST, 0, (UINT)(t->committedVerts / 3));
		}
		if (t->liveVerts > 0 && t->liveVb) {
			dev->SetStreamSource(0, t->liveVb, 0, sizeof(Vtx));
			dev->DrawPrimitive(D3DPT_TRIANGLELIST, 0, (UINT)(t->liveVerts / 3));
		}
		dev->EndScene();
		t->dirty = false;
		return 1;
	} __except (EXCEPTION_EXECUTE_HANDLER) {
		SetErr("exception in render");
		return 0;
	}
}

// 供 C# 侧构建几何使用（与 BuildVertices 一致，写入调用方缓冲）
__declspec(dllexport) int wsg_build_vertices(const float* nodes, int nodeCount, unsigned int argb, float* outFloats, int outCapacityFloats) {
	if (nodeCount <= 0 || !nodes) return 0;
	std::vector<Vtx> local;
	local.reserve((size_t)nodeCount * 12);
	BuildVertices(nodes, nodeCount, (DWORD)argb, local);
	int need = (int)(local.size() * 12);
	if (!outFloats || outCapacityFloats < need) return need;
	std::memcpy(outFloats, local.data(), (size_t)need * sizeof(float));
	return need;
}

} // extern "C"
