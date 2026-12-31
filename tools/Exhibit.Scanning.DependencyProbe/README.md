# OpenCvSharp 依赖探针

独立于应用的研究工具，不是扫描模块，不引用 Exhibit.App/Core，不打开相机、不修改相册或存储设置。候选依赖仅在本工具中固定为 OpenCvSharp5 + OpenCvSharp5.runtime.win.slim 5.0.0.20261107，包含 packages.lock.json；未选定生产依赖。

从项目根目录运行：

```powershell
$env:DOTNET_CLI_HOME = "$PWD/.tools/cli-home"
$env:NUGET_PACKAGES = "$PWD/.tools/nuget"
./.tools/dotnet/dotnet.exe restore tools/Exhibit.Scanning.DependencyProbe --locked-mode --source artifacts/scanning-dependency
./.tools/dotnet/dotnet.exe run --project tools/Exhibit.Scanning.DependencyProbe -c Release --no-restore -- artifacts/scanning-dependency/smoke
./tools/Exhibit.Scanning.DependencyProbe/Inspect-Packages.ps1
```

上述离线还原使用本轮下载的本地 nupkg。清理本地包后可用 NuGet.Config 中官方 nuget.org 源还原同一锁定版本；不要删除锁文件或自动升级版本。

探针固定 OpenCV 单线程，顺序生成 1280×960、3840×2160、8000×5000 合成彩色四边形，分析最长边 1280 的副本，运行 Canny/findContours/approxPolyDP，再使用**已知合成四角**从原图 warpPerspective。没有实现生产检测器。PNG 编解码后比较像素一致性，图像与 JSON/构建信息输出在指定目录。

输出检查原生 DLL 直接 PE 导入表及按前缀统计的导出符号，不是完整依赖审计（不递归检查系统 DLL、延迟导入或运行时动态加载）。计时包含首次 JIT、合成图生成及写盘，单次各尺寸测量不构成基准；PrivateMemorySize64 是测量时采样，PeakWorkingSet64 是整个进程累计工作集峰值，都不是独立算子的私有内存峰值。循环执行时上一轮原生内存分配器的缓存可能保留。

这些检查只证明当前环境中所调用基础算子可以工作。没有验证 EXIF/ICC、多页 TIFF、异常/取消、生产几何契约、真实手写材料、学校 Windows10/11、N 版系统、老 CPU 或冷机性能。

选型评估与待办详见根目录《扫描算法依赖评估.md》。不要把本工具加入主应用发布流程。
