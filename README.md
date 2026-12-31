![望舒展台](project/Exhibit/assets/wangshu.png)

# 望舒展台

一款为课堂展示设计的 Windows 展台软件：实况采集、拍照讲解、离线扫描增强、触控批注与展台硬件联动。自包含发布，自带 .NET、VC++ 运行库、扫描模型与批注组件，**解压即用、完全离线**。

> [!WARNING]
> **当前是测试版本，会有许多不可言喻的 BUG，如发现问题，请提出 issues 或在 QQ 群1141831041内讨论!**

## 主要功能

- **实况与拍摄**：USB 摄像头实况、曝光与画面调节、锁焦与对焦校准、断线自动重连；支持普通拍摄、延时拍摄（3 / 5 / 7 / 10 秒倒计时）与自动间隔拍摄；无摄像头时可导入图片讲解。
- **离线扫描增强**：基于 `lcnet100_h_e_bifpn_256_fp32.onnx` 与 `docres-128-fp32.onnx` 双模型，独立子进程运行并提供异常回退。内置「不处理 / 自然作业 / 纯净作业 / 铅笔」预设，参数独立记忆、自动保存，原图始终不被改写。
- **触控批注**：硬笔、软笔（基于 Google Ink Stroke Modeler，支持速度模拟粗细与设备压感）、局部橡皮（慢擦小、快擦大）、撤销 `Ctrl+Z` / 重做 `Ctrl+Y`；单指书写、双指缩放、多指平移；批注以独立侧车文件保存，可另存带批注图片而不改动原照片。
- **相册与讲解**：左右相册、卡片横滑操作、大图预览、多选批量隐藏 / 删除、照片另存与日期归档、从本轮第一张开始讲解。
- **硬件联动**：后台助手监听希沃 USB 展台 HID，实体键默认 3 号键打开望舒、1 号键拍摄并可重映射；连接或开盖自动开补光灯；支持开盖启动与冰点还原环境部署，适配 ClassIsland。
- **在线更新**：设置 →「关于」展示软件标志与版本信息，点击「检查更新」与 GitHub Releases 比对版本；已是最新会提示，发现新版本自动下载并显示进度，退出后替换程序文件、保留全部设置与照片并自动重启。更新包为 Release 中的 `win-x64` 压缩包。
- **外观、音效与诊断**：主题色、界面缩放、图标风格、过渡动画、可选合成音效；`生成诊断包.cmd` 导出环境、依赖校验与日志（不含照片）。

## 快速开始

1. 从 [Releases](../../releases) 下载 `win-x64` 压缩包，**完整解压或复制整个文件夹**到固定目录，不要只拷 `Exhibit.exe`。
2. 双击 `启动望舒展台.cmd` 或 `Exhibit.exe`。ClassIsland 请选择本目录下的 `Exhibit.exe`，参数留空。
3. 按学校授权选择运行身份；管理员启动需 Windows 正常确认。
4. 升级时先退出主程序与后台助手，保留原有 `data` 目录及照片。
5. 启动或扫描异常时运行 `生成诊断包.cmd`，并保留 `data/diagnostics/camera.jsonl`。

> Windows SmartScreen 可能提示「发布者未知」，这是程序尚未进行代码签名，并非病毒，可选择「更多信息 → 仍要运行」。

## 从源码构建

需要 **.NET 10 SDK**，在 `project` 目录执行：

```powershell
dotnet build WangshuView.slnx -c Release
dotnet publish Exhibit/Exhibit.csproj -c Release -r win-x64 --self-contained true
```

发布目录还需放入 `project/native/WangshuInkModeler.dll` 与两个 ONNX 模型（`Models/docres-128-fp32.onnx`、`Models/lcnet100_h_e_bifpn_256_fp32.onnx`）才能运行。

> **WSDraw-dev 分支说明**：本分支内置新版 WSDraw 绘图引擎（D3D11 独立画布，默认启用；无硬件适配器或遇到暂不支持的场景会自动回退旧引擎；设置环境变量 `WS_INK_DX=0` 可强制关闭）。运行所需的 `project/native/WSDrawDx.dll` 已随源码提交，`dotnet build` / `dotnet publish` 会自动复制到输出目录；如需重编原生库，在 `project/native/wsdraw` 目录执行 `build_wsdraw.bat`（需 VS 2022 Build Tools 的 C++ 工具集）。

## 目录结构

| 目录 | 说明 |
| --- | --- |
| `project/` | .NET 10 解决方案，含 `Exhibit` / `Exhibit.Core` / `Exhibit.Scanning` 三个工程及运行所需原生库 |
| `native/` | 墨迹平滑原生库的 C ABI 头文件、适配代码与 x64 反汇编分析 |
| `upstream/` | Google `ink-stroke-modeler` 上游原始 C++ 源码 |
| `extracted/` | 第三方声明、版本信息与测试说明 |

## 反馈

**当前是测试版本，会有许多不可言喻的 BUG，如发现问题，请提出 issues 或在 QQ 群1141831041内讨论!**

提交 Issue 时建议附上 `生成诊断包.cmd` 产出的诊断包、操作系统与设备型号、复现步骤（诊断包不含照片）。

## 开源许可

GNU General Public License v3.0（GPLv3），Copyright 2026 Wangshu-View。详见 [LICENSE](LICENSE)。
墨迹平滑算法来自 Google `ink-stroke-modeler` 与 Abseil（Apache-2.0，与 GPLv3 兼容），其原始许可声明保留在 [THIRD-PARTY-INK.txt](THIRD-PARTY-INK.txt)；音效为原创合成，详见 [THIRD-PARTY-AUDIO.txt](THIRD-PARTY-AUDIO.txt)。
