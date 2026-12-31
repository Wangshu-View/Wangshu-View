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


// ---- 分模块（单编译单元，按顺序包含；不同模块由不同人维护） ----
#include "wsdraw_types.inl"
#include "wsdraw_input.inl"
#include "wsdraw_render.inl"
#include "wsdraw_api.inl"
