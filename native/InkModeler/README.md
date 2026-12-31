# 望舒展台的 Google Ink Stroke Modeler 接入

`vendor/` 内是固定版本的上游原始源码，未修改 Google/Abseil 的运行时源文件。

- Google：`2cd45e8683025c28fa2efcf672ad46607e8af869`，与所研究的 Inkeys3 清单中的 source_tree_base_revision 一致。
- Abseil：`bc257a88f7c1939f24e0379f14a3589e926c950c`（20250512.0）。
- 两者均为 Apache-2.0，完整许可证随程序的 `THIRD-PARTY-INK.txt` 分发。
- 研究参考：Inkeys `dev` 的 `c06697b1ab2ba01800edf677b4fb46d4d0e2de61`。参考其 FPS120 模型配置、原始输入速度驱动笔宽，以及时间/弧长笔锋的设计。未复制其 GPL 应用模块或定制 terminal_tail_reconstructor。

在安装了 MSVC x64、Windows SDK 和 VS CMake 的开发机运行 `./Build.ps1`。脚本从 vswhere 寻找工具，离线构建已固定的源码，输出到 `src/Exhibit.App/Annotations/Native/win-x64/WangshuInkModeler.dll`。发布 C# 项目时直接携带这个已编译 DLL，不需要在用户机器安装 C++ 工具。

构建采用静态 MSVC/Abseil 运行库（/MT）。当前 x64 DLL 约 301KiB，dumpbin 检查仅依赖系统 KERNEL32.dll。本库不会新增 .NET 或 Visual C++ 运行时安装要求；主程序仍遵循自己的发布方式。

桥接层只导出稳定的 C ABI：创建/释放、实际 Down/Move/Up、临时预览、诊断句柄计数。坐标单位是以落笔点为原点的屏幕物理像素，时间是局部秒。WPF 适配层负责有限页面坐标、基础宽度、压力、几何、历史和持久化。

采用低速 wobble smoother、11/32400 弹簧质量参数、72 阻尼、最低 360Hz 输出、1/60秒 Kalman 预测上限。真实 Up 使用模型的平顺收敛，不强行把最后一个点拉到原始触点。预测和静止追赶通过 Save/Restore 隔离，只更新实时尾部，不进入最终保存的数据。

笔身基于真实输入速度平缓变化；无设备压力时保持压力字段为空。软笔以最后55ms的弧长形成舒展的笔锋，同时平滑回落笔锋长度和强度。WPF 绘图仍保留冻结前缀和有界尾部；不在每个采样点复制整笔、重画整页或写盘。

参数参考同一模型并不等于完整复刻 Inkeys3。其终端尾部重建、输入驱动、渲染器和显示延迟与本应用仍不同。实际学校红外屏还需要实机试写。
