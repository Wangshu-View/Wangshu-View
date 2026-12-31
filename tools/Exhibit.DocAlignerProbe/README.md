# DocAligner 扫描诊断工具

更新：2026-11-21。生产算法在`src/Exhibit.Scanning`；本工具离线调用它并保存可核对的图片与报告。模块现状从根目录《扫描模块说明.md》进入，详细记录见《扫描管线交接.md》最新节。

```powershell
$env:DOTNET_CLI_HOME="$PWD/.tools/cli-home"
$env:NUGET_PACKAGES="$PWD/.tools/nuget"
./.tools/dotnet/dotnet.exe build tools/Exhibit.DocAlignerProbe -c Release --no-restore
$probe='tools/Exhibit.DocAlignerProbe/bin/Release/net10.0/Exhibit.DocAlignerProbe.dll'
./.tools/dotnet/dotnet.exe $probe --runtime '原图路径' '一次新的结果目录'
./.tools/dotnet/dotnet.exe $probe --selfcheck '自检结果目录'
```

`--runtime`调用应用实际Analyze，输出`runtime.json`、实际角点叠图`overlay.jpg`、`RuntimeOriginalColor.png`、`RuntimeComfortable.png`和`preview.jpg`。舒适参数为亮度238、微暖0.3、字迹0.18、背景0.85。疑似漏页时geometry为full-frame，输出整幅增强，不能当精确裁边成功。无推荐结果时只生成源图预览，不伪造处理图。不会对最终角点二次精修。

`--gallery 结果根目录`汇总有preview.jpg的子目录，区分无裁切、整幅增强和普通处理，支持不同图片数。`--selfcheck`目前37项，覆盖原纸边精修、模型加载、补边坐标、保守边界、左右漏页与取消等，不代表实拍识别率。原40项离线检查仍在另一个实验工具。

以下是研究入口，不是应用选择逻辑：

- `模型.onnx 原图 输出目录`：指定模型直接运行，保存四预设及原始模型叠图/报告。
- `--orientation-review 模型.onnx 原图 输出目录`：四个方向的结果映射回原图，仅输出四点不说明框住整本书。
- `--padding-review 模型.onnx 原图 输出目录`：比较全尺寸补边、边缘复制、正方形补边的四向结果。生产使用有界256px Remap重试，不照搬此研究入口的内存分配。
- `--extent-review 原图 角点JSON 输出JSON`：检查框外疑似正文延续；输入runtime.json或研究orientations.json，后者取首个有效候选。
- `--refine 原图 模型角点JSON 输出目录`：单独研究纸边精修，输出before-after.jpg等辅助图，与runtime结果分开保存。

本轮样本/结果在`artifacts/sample-inputs-20261121`、`artifacts/challenging-review-20261121`。不要把同一结果目录用作输入，重复指定结果目录会覆盖本工具的报告与图像。源文件不改动，不上传作业，不使用生成式图像处理。输入方向显式为identity，应用应先按接口约定转正。

模型来自DocsaidLab/DocAligner，固定代码提交3275b0f07f8e99d8c01cb0774dea2549be1416b6。LCNet100权重4,767,987字节，SHA256 F4117B786E3A18470F3865C93F3C2BD69D9B998EDD60F385574A5C665E79594E，完整来源见扫描类库Models/SOURCE.txt。原始输入为直接缩到256、BGR/CHW/float÷255；热图抑制低于0.3、uint8截断、Otsu后取最大有效轮廓质心。共享C#解析已做源级对齐，尚未与官方Python全链路逐像素数值对照，峰值不是校准置信概率。v2补边重试与漏页保护是本项目扩展。

已比较较大的FastViT-SA24，但未加入生产包；两模型在双页照片上都可能只选一页。学校兼容、权重分发许可与原生依赖审核仍以交接待办为准。
