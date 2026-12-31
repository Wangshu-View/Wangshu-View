using System.IO;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using Exhibit.App.Scanning;
using Exhibit.Scanning.Experimental;
using OpenCvSharp;

if(args.Length!=2)throw new ArgumentException("Usage: Exhibit.DocResChecks <workspace> <output>");
var workspace=Path.GetFullPath(args[0]);var output=Path.GetFullPath(args[1]);Directory.CreateDirectory(output);Cv2.SetNumThreads(1);
var passed=new List<string>();var samples=new List<object>();
void Check(bool value,string name){if(!value)throw new InvalidOperationException(name);passed.Add(name);Console.WriteLine("PASS: "+name);}
string Hash(string path){using var file=File.OpenRead(path);return Convert.ToHexString(SHA256.HashData(file));}
Mat Read(string path)=>Cv2.ImDecode(File.ReadAllBytes(path),ImreadModes.Color|ImreadModes.IgnoreOrientation);
void Write(string path,Mat image){if(!Cv2.ImEncode(".png",image,out var bytes))throw new IOException("PNG encoding failed");File.WriteAllBytes(path,bytes);}
double Difference(Mat a,Mat b){using var difference=new Mat();Cv2.Absdiff(a,b,difference);var mean=Cv2.Mean(difference);return(mean.Val0+mean.Val1+mean.Val2)/3;}
double HueResidual(Mat source,Mat target)
{
    var width=source.Width;var height=source.Height;var a=new byte[width*3];var b=new byte[a.Length];double error=0;
    for(var y=0;y<height;y+=3){Marshal.Copy(source.Ptr(y),a,0,a.Length);Marshal.Copy(target.Ptr(y),b,0,b.Length);
        for(var x=0;x<width;x+=3){var i=x*3;var c=a[i]>=a[i+1]?(a[i]>=a[i+2]?0:2):(a[i+1]>=a[i+2]?1:2);if(a[i+c]<10)continue;var gain=b[i+c]/(double)a[i+c];for(var channel=0;channel<3;channel++)error=Math.Max(error,Math.Abs(a[i+channel]*gain-b[i+channel]));}}
    return error;
}
var legacy=JsonSerializer.Deserialize<ScanOptions>("{\"Preset\":2,\"PaperBrightness\":244,\"Warmth\":0,\"InkStrength\":0.28,\"BackgroundStrength\":0.95}")!;
Check(!legacy.DocResPaperLight&&legacy==ScanOptions.For(ScanPreset.Clean),"旧配置默认关闭DocRes，原参数不变");
var oldVersion=JsonSerializer.Deserialize<ScanVersion>("{\"Output\":\"old.png\",\"SourceHash\":\"hash\",\"Options\":{\"Preset\":2},\"Orientation\":1,\"Corners\":[],\"Created\":\"2026-11-15T00:00:00Z\"}")!;
Check(oldVersion.PaperLight is null&&!oldVersion.Options.DocResPaperLight,"旧处理版本清单可读取");
var model=Path.Combine(AppContext.BaseDirectory,"Models","docres-128-fp32.onnx");
Check(Hash(model)==DocResPaperLight.ModelSha256,"测试输出含正确SHA256的DocRes模型");
var clean=ScanOptions.For(ScanPreset.Clean);var enabled=clean with {DocResPaperLight=true};
var cases=new[]{("english","basic-02","artifacts/challenging-review-20261121/previous-samples/02/RuntimeOriginalColor.png"),
                 ("math","new-02","artifacts/challenging-review-20261121/after/02/RuntimeOriginalColor.png")};
using(var engine=new DocResPaperLight(model))
{
    foreach(var(label,reference,relative) in cases)
    {
        var folder=Path.Combine(output,label);Directory.CreateDirectory(folder);var path=Path.Combine(workspace,relative);var hash=Hash(path);
        using var source=Read(path);using var baseline=source.Clone();using var result=source.Clone();
        var watch=Stopwatch.StartNew();ScanExperiment.ApplyPreset(baseline,clean);var baselineMs=watch.Elapsed.TotalMilliseconds;
        PaperLightReport? report=null;watch.Restart();ScanExperiment.ApplyPreset(result,enabled,default,r=>report=r,engine);var completeMs=watch.Elapsed.TotalMilliseconds;
        Check(report is {Applied:true},label+"：真实模型光照校正生效");
        Check(result.Size()==source.Size()&&Hash(path)==hash,label+"：尺寸与原图哈希不变");
        var hue=HueResidual(source,result);Check(hue<=1.01,label+"：三个通道共用亮度系数，不重绘彩色批改");
        Write(Path.Combine(folder,"Original.png"),source);Write(Path.Combine(folder,"Clean.png"),baseline);Write(Path.Combine(folder,"PaperLight.png"),result);
        var expectedPath=Path.Combine(workspace,"artifacts/docres-review-20261122/fast-paper-comparison",reference,"guided.png");
        using var expected=Read(expectedPath);var difference=Difference(result,expected);
        Check(difference<1.2,label+"：与已审阅Python光照版本近似一致");
        samples.Add(new{Sample=label,Width=result.Width,Height=result.Height,SourceSha256=hash,BaselineMs=baselineMs,CompleteEnhancementMs=completeMs,Report=report,HueResidual=hue,ReferenceMeanAbsoluteError=difference});
        if(label=="english")
        {
            var prepared=DocResPaperLight.Prepare(source,default);var bytes=File.ReadAllBytes(Path.Combine(workspace,"artifacts/docres-review-20261122/onnx-128/input.f32"));var tensor=new float[bytes.Length/4];Buffer.BlockCopy(bytes,0,tensor,0,bytes.Length);
            var maximum=prepared.Tensor.Zip(tensor,(a,b)=>Math.Abs(a-b)).Max();Check(maximum<=1.01/255,"C#的BGR/CHW/appearance输入与离线夹具一致到8位舍入预算");
            var invalid=new float[3*128*128];invalid[0]=float.NaN;Check(!DocResPaperLight.ValidPrediction(invalid),"非有限推理结果被拒绝");
            using var before=source.Clone();var gain=DocResPaperLight.BuildGain(source,prepared.ModelImage,new float[3*128*128],default);
            Check(gain is null&&Difference(source,before)==0,"异常全黑输出被拒绝且尚未改写原像素");
            using var cancelled=source.Clone();using var cancellation=new CancellationTokenSource();cancellation.CancelAfter(350);var cancelledInference=false;watch.Restart();
            try{await Task.Run(()=>engine.TryApply(cancelled,cancellation.Token));}catch(OperationCanceledException){cancelledInference=true;}
            Check(cancelledInference&&watch.Elapsed.TotalSeconds<5,"取消可传入正在运行的DocRes处理");
            using var recovered=source.Clone();Check(engine.TryApply(recovered).Applied,"取消后同一推理会话仍可处理后续任务");
        }
    }
    using var input=Read(Path.Combine(workspace,cases[0].Item3));using var fallbackBaseline=input.Clone();ScanExperiment.ApplyPreset(fallbackBaseline,clean);
    foreach(var kind in new[]{"missing","invalid"})
    {
        var path=Path.Combine(output,kind+".onnx");if(kind=="invalid")File.WriteAllText(path,"not an ONNX model");
        using var absent=new DocResPaperLight(path);using var fallback=input.Clone();PaperLightReport? report=null;
        ScanExperiment.ApplyPreset(fallback,enabled,default,r=>report=r,absent);
        Check(report is {Applied:false}&&Difference(fallback,fallbackBaseline)==0,kind+"：模型不可用时精确回退现有纯净效果");
    }
    var queueRoot=Path.Combine(output,"queue");Directory.CreateDirectory(queueRoot);
    foreach(var(label,_,relative) in cases)
    {
        // Queue the actual source JPEG; use the existing detection/geometry pipeline.
        var raw=label=="english"?"artifacts/sample-inputs-20261115/02.jpg":"artifacts/sample-inputs-20261121/02.jpg";
        var copied=Path.Combine(queueRoot,label+".jpg");File.Copy(Path.Combine(workspace,raw),copied,true);var hash=Hash(copied);
        await using var queue=new ScanQueue(engine);var job=new ScanJob(copied,queueRoot,enabled);
        Check(queue.TrySubmit(job),label+"：增强任务入队");var watch=Stopwatch.StartNew();
        while(job.State is "等待处理" or "处理中"){if(watch.Elapsed.TotalSeconds>40)throw new TimeoutException();await Task.Delay(20);}
        Check(job.State=="处理完成"&&job.Result?.PaperLight?.Applied==true,label+"：完整队列发布增强版本");
        var baselineJob=new ScanJob(copied,queueRoot,clean);queue.TrySubmit(baselineJob);watch.Restart();
        while(baselineJob.State is "等待处理" or "处理中"){if(watch.Elapsed.TotalSeconds>40)throw new TimeoutException();await Task.Delay(20);}
        using var restored=Read(job.Result!.Output);
        Check(Hash(copied)==hash&&restored.Width==job.Result.OutputWidth&&restored.Height==job.Result.OutputHeight,label+"：保存后处理图尺寸正确、原图未改");
        Check(job.Result.SourceToOutput!.SequenceEqual(baselineJob.Result!.SourceToOutput!)&&job.Result.Corners.SelectMany(p=>p).SequenceEqual(baselineJob.Result.Corners.SelectMany(p=>p)),label+"：增强不改变裁切坐标与几何映射");
        var versions=ScanQueue.Versions(queueRoot,copied);Check(versions.Length==2&&versions[0].Options.DocResPaperLight&&!versions[1].Options.DocResPaperLight,label+"：版本参数快照含增强开关");
        samples.Add(new{QueueSample=label,TotalMs=job.ProcessingMs,PaperLight=job.PaperLight,PeakPrivateMiB=job.PeakProcessMiB,Output=job.Result.Output});
    }
    using var process=Process.GetCurrentProcess();var cpu=process.TotalProcessorTime;var idle=Stopwatch.StartNew();await Task.Delay(1000);
    var idleCpu=(process.TotalProcessorTime-cpu).TotalSeconds/idle.Elapsed.TotalSeconds/Environment.ProcessorCount*100;
    samples.Add(new{IdleCpuPercent=idleCpu});Check(idleCpu<4,"推理空闲期间没有持续占满工作线程");
}
using(var evicted=new DocResPaperLight(model,TimeSpan.FromMilliseconds(150)))
{
    using var source=Read(Path.Combine(workspace,cases[0].Item3));Check(evicted.TryApply(source).Applied,"短空闲租期模型可正常推理");using var memory=Process.GetCurrentProcess();memory.Refresh();var loaded=memory.PrivateMemorySize64;await Task.Delay(500);memory.Refresh();samples.Add(new{LoadedPrivateMiB=loaded/1048576d,AfterEvictionPrivateMiB=memory.PrivateMemorySize64/1048576d});
    Check(!evicted.HasCachedSession,"空闲后释放额外模型会话");
}
File.WriteAllText(Path.Combine(output,"result.json"),JsonSerializer.Serialize(new{Passed=passed,Samples=samples},new JsonSerializerOptions{WriteIndented=true}));
Console.WriteLine($"Completed {passed.Count} checks.");
