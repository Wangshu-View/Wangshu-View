using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.ML.OnnxRuntime;
using OpenCvSharp;
using Exhibit.Scanning.Experimental;
using Exhibit.DocAlignerProbe;

// Standalone loading/pre/postprocessing probe, not an application detector.
if(args.Length==4 && args[0]=="--orientation-review")
{
    OrientationReview.Run(args[1],args[2],args[3]); return;
}
if(args.Length==4 && args[0]=="--padding-review")
{
    OrientationReview.Run(args[1],args[2],args[3],true); return;
}
if(args.Length==4 && args[0]=="--extent-review")
{
    using var extentImage=Cv2.ImDecode(File.ReadAllBytes(args[1]),ImreadModes.Color|ImreadModes.IgnoreOrientation);
    using var extentJson=JsonDocument.Parse(File.ReadAllText(args[2]));
    var extentRoot=extentJson.RootElement;
    if(extentRoot.ValueKind==JsonValueKind.Array) extentRoot=extentRoot.EnumerateArray().First(e=>e.GetProperty("valid").GetBoolean());
    var extentCorners=extentRoot.GetProperty("corners").EnumerateArray().Select(p=>new Point2f(p[0].GetSingle(),p[1].GetSingle())).ToArray();
    var extentResult=DocumentExtentGuard.Evaluate(extentImage,extentCorners);
    File.WriteAllText(args[3],JsonSerializer.Serialize(extentResult));
    Console.WriteLine(JsonSerializer.Serialize(extentResult));return;
}
if(args.Length==2 && args[0]=="--selfcheck")
{
    var checks=RefinementChecks.Run(args[1]);
    checks.AddRange(ChallengeChecks.Run(args[1]));
    using(var blank=new Mat(600,800,MatType.CV_8UC3,Scalar.White))
    {
        var blankResult=ScanExperiment.Analyze(blank);
        if(blankResult.Backend=="opencv-traditional") throw new InvalidOperationException("Runtime model missing in test output");
        if(blankResult.Recommended is not null) throw new InvalidOperationException("Blank frame accepted by runtime model");
        checks.Add("Packaged model is active and rejects blank frame");
    }
    using(var swatch=new Mat(256,256,MatType.CV_8UC3,new Scalar(10,20,30)))
    {
        var input=DocAlignerDecoder.Preprocess(swatch);
        if(Math.Abs(input[0]-10f/255)>1e-6||Math.Abs(input[65536]-20f/255)>1e-6||Math.Abs(input[131072]-30f/255)>1e-6)
            throw new InvalidOperationException("BGR/CHW normalization mismatch");
        var empty=DocAlignerDecoder.Decode(new float[4*16*16],16,16,new Size(200,300));
        if(empty.Corners.Length!=0)throw new InvalidOperationException("Empty heatmap invented corners");
        var fixtureHeatmaps=new float[4*16*16];
        for(var c=0;c<4;c++) for(var y=4;y<=10;y++) for(var x=4;x<=10;x++) fixtureHeatmaps[c*256+y*16+x]=0.8f;
        var centers=DocAlignerDecoder.Decode(fixtureHeatmaps,16,16,new Size(16,16));
        if(centers.Corners.Length!=4 || centers.Corners.Any(p=>Math.Abs(p.X-7)>0.001||Math.Abs(p.Y-7)>0.001))
            throw new InvalidOperationException("Heatmap centroid mismatch");
        checks.Add("Decoder BGR/CHW normalization and empty heatmaps checked");
    }
    Directory.CreateDirectory(args[1]);
    File.WriteAllText(Path.Combine(args[1],"checks.json"),JsonSerializer.Serialize(new {status="Passed",checks},new JsonSerializerOptions {WriteIndented=true}));
    Console.WriteLine(JsonSerializer.Serialize(checks,new JsonSerializerOptions {WriteIndented=true}));return;
}
if(args.Length==3 && args[0]=="--runtime")
{
    using var runtimeImage=Cv2.ImDecode(File.ReadAllBytes(args[1]),ImreadModes.Color|ImreadModes.IgnoreOrientation);
    var analysisClock=Stopwatch.StartNew();
    var runtimeAnalysis=ScanExperiment.Analyze(runtimeImage);
    var analysisMs=analysisClock.Elapsed.TotalMilliseconds;
    Directory.CreateDirectory(args[2]);
    var geometry=runtimeAnalysis.Recommended is null?"none":runtimeAnalysis.Backend.Contains("uncropped")?"full-frame":"candidate-crop";
    var runtimeReport=new {runtimeAnalysis.Backend,runtimeAnalysis.Reason,geometry,analysisMs,
        sourceSha256=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(args[1]))),inputWidth=runtimeImage.Width,inputHeight=runtimeImage.Height,
        effects=ScanOptions.For(ScanPreset.Comfortable) with {Warmth=0.3},
        corners=runtimeAnalysis.Recommended?.Corners.Select(p=>new[]{p.X,p.Y})};
    File.WriteAllText(Path.Combine(args[2],"runtime.json"),JsonSerializer.Serialize(runtimeReport));
    if(runtimeAnalysis.Recommended is not null)
    {
        using var runtimeCorrected=ScanExperiment.Correct(runtimeImage,runtimeAnalysis.Recommended.Corners,ScanPreset.OriginalColor);
        Cv2.ImEncode(".png",runtimeCorrected,out var runtimeOriginal);File.WriteAllBytes(Path.Combine(args[2],"RuntimeOriginalColor.png"),runtimeOriginal);
        ScanExperiment.ApplyPreset(runtimeCorrected,ScanOptions.For(ScanPreset.Comfortable) with {Warmth=0.3});
        Cv2.ImEncode(".png",runtimeCorrected,out var runtimePng);File.WriteAllBytes(Path.Combine(args[2],"RuntimeComfortable.png"),runtimePng);
        using var overlay=runtimeImage.Clone();
        Cv2.Polylines(overlay,new[]{runtimeAnalysis.Recommended.Corners.Select(p=>new Point((int)p.X,(int)p.Y)).ToArray()},true,new Scalar(0,220,0),4);
        ReviewImages.Save(overlay,Path.Combine(args[2],"overlay.jpg"));
        ReviewImages.Preview(runtimeCorrected,Path.Combine(args[2],"preview.jpg"));
    }
    else
    {
        ReviewImages.Save(runtimeImage,Path.Combine(args[2],"overlay.jpg"));
        ReviewImages.Preview(runtimeImage,Path.Combine(args[2],"preview.jpg"));
    }
    Console.WriteLine(JsonSerializer.Serialize(runtimeReport));return;
}
if(args.Length==4 && args[0]=="--refine")
{
    using var frame=Cv2.ImDecode(File.ReadAllBytes(args[1]),ImreadModes.Color|ImreadModes.IgnoreOrientation);
    using var refineJson=JsonDocument.Parse(File.ReadAllText(args[2]));
    var quad=refineJson.RootElement.GetProperty("corners").EnumerateArray().Select(p=>new Point2f(p[0].GetSingle(),p[1].GetSingle())).ToArray();
    RefinementReview.Run(frame,quad,args[3]); return;
}
if(args.Length==2 && args[0]=="--gallery")
{
    var folders=Directory.GetDirectories(args[1]).Where(d=>File.Exists(Path.Combine(d,"preview.jpg"))).Order().ToArray();
    if(folders.Length==0) throw new ArgumentException("No review images");
    using var sheet=new Mat(((folders.Length+2)/3)*1050,2100,MatType.CV_8UC3,new Scalar(235,235,235));
    for(var i=0;i<folders.Length;i++)
    {
        var path=Path.Combine(folders[i],"preview.jpg");
        using var page=Cv2.ImDecode(File.ReadAllBytes(path),ImreadModes.Color);
        var scale=Math.Min(670.0/page.Width,980.0/page.Height);
        using var thumb=new Mat(); Cv2.Resize(page,thumb,new Size((int)(page.Width*scale),(int)(page.Height*scale)),0,0,InterpolationFlags.Area);
        var x=i%3*700; var y=i/3*1050;
        using var region=new Mat(sheet,new Rect(x+(700-thumb.Width)/2,y+60,thumb.Width,thumb.Height)); thumb.CopyTo(region);
        var label=Path.GetFileName(folders[i]);
        var reportPath=Path.Combine(folders[i],"runtime.json");
        if(File.Exists(reportPath))
        {
            using var galleryReport=JsonDocument.Parse(File.ReadAllText(reportPath));
            var root=galleryReport.RootElement;
            label+=root.GetProperty("corners").ValueKind==JsonValueKind.Null?"  NO CROP / SOURCE":root.GetProperty("Backend").GetString()!.Contains("uncropped")?"  FULL FRAME / COMFORTABLE":"  COMFORTABLE";
        }
        Cv2.PutText(sheet,label,new Point(x+20,y+35),HersheyFonts.HersheySimplex,0.65,Scalar.Black,2);
    }
    Cv2.ImEncode(".jpg",sheet,out var gallery); File.WriteAllBytes(Path.Combine(args[1],"gallery.jpg"),gallery); return;
}
if (args.Length != 3) throw new ArgumentException("Usage: model.onnx input-image output-directory");
var modelPath = Path.GetFullPath(args[0]);
var inputPath = Path.GetFullPath(args[1]);
var output = Path.GetFullPath(args[2]);
Directory.CreateDirectory(output);
var clock = Stopwatch.StartNew();
using var sessionOptions = new SessionOptions { IntraOpNumThreads = 1, InterOpNumThreads = 1 };
using var session = new InferenceSession(modelPath, sessionOptions);
var loadMs = clock.Elapsed.TotalMilliseconds;
var metadata = new { inputs = session.InputMetadata.Select(m => new { m.Key, m.Value.Dimensions }), outputs = session.OutputMetadata.Select(m => new { m.Key, m.Value.Dimensions }) };
using var source = Cv2.ImDecode(File.ReadAllBytes(inputPath), ImreadModes.Color | ImreadModes.IgnoreOrientation);
if (source.Empty() || source.Total() > 40_000_000) throw new ArgumentException("Invalid/over-budget image");
using var resized = new Mat();
Cv2.Resize(source, resized, new Size(256,256));
var tensor = DocAlignerDecoder.Preprocess(source);
using var value = OrtValue.CreateTensorValueFromMemory(tensor, [1,3,256,256]);
using var run = new RunOptions();
var inferenceMs = new List<double>();
Point2f[] corners = [];
var peaks = new List<float>();
for (var trial=0; trial<4; trial++)
{
    clock.Restart();
    using var results = session.Run(run, new[] { session.InputNames[0] }, new[] { value }, new[] { "heatmap" });
    inferenceMs.Add(clock.Elapsed.TotalMilliseconds);
    if (trial != 3) continue;
    var info = results[0].GetTensorTypeAndShape();
    var shape = info.Shape;
    if (shape.Length!=4 || shape[0]!=1 || shape[1]<4) throw new InvalidOperationException("Unexpected heatmap shape");
    var decodedHeatmaps=DocAlignerDecoder.Decode(results[0].GetTensorDataAsSpan<float>().ToArray(),(int)shape[3],(int)shape[2],source.Size());
    corners=decodedHeatmaps.Corners; peaks.AddRange(decodedHeatmaps.Peaks);
}
var valid=false;
if(corners.Length==4)
{
    var center=new Point2f(corners.Average(p=>p.X),corners.Average(p=>p.Y));
    corners=corners.OrderBy(p=>Math.Atan2(p.Y-center.Y,p.X-center.X)).ToArray();
    var start=Array.FindIndex(corners,p=>p==corners.MinBy(c=>c.X+c.Y));
    corners=Enumerable.Range(0,4).Select(i=>corners[(start+i)%4]).ToArray();
    valid=Cv2.IsContourConvex(corners) && Math.Abs(Cv2.ContourArea(corners))>source.Total()*0.05;
    if(valid)
    {
        using var corrected=ScanExperiment.Correct(source,corners,ScanPreset.OriginalColor);
        foreach(var preset in Enum.GetValues<ScanPreset>())
        {
            using var processed=corrected.Clone();
            var effects=ScanOptions.For(preset);
            if(preset!=ScanPreset.OriginalColor) effects=effects with { Warmth=0.3 };
            ScanExperiment.ApplyPreset(processed,effects);
            Cv2.ImEncode(".png",processed,out var png);
            File.WriteAllBytes(Path.Combine(output,preset+".png"),png);
            if(preset==ScanPreset.Comfortable)
            {
                using var preview=new Mat();
                Cv2.Resize(processed,preview,new Size(800,(int)(800.0*processed.Height/processed.Width)),0,0,InterpolationFlags.Area);
                Cv2.ImEncode(".jpg",preview,out var jpg); File.WriteAllBytes(Path.Combine(output,"preview.jpg"),jpg);
                using var left=new Mat(); using var right=new Mat(); using var comparison=new Mat();
                Cv2.Resize(corrected,left,new Size(600,(int)(600.0*corrected.Height/corrected.Width)),0,0,InterpolationFlags.Area);
                Cv2.Resize(processed,right,left.Size(),0,0,InterpolationFlags.Area);
                Cv2.HConcat(new[] {left,right},comparison); Cv2.ImEncode(".jpg",comparison,out var pair);
                File.WriteAllBytes(Path.Combine(output,"comparison.jpg"),pair);
            }
        }
        Cv2.Polylines(source,new[] {corners.Select(p=>new Point((int)p.X,(int)p.Y)).ToArray()},true,new Scalar(0,0,255),4);
    }
}
Cv2.ImEncode(".jpg",source,out var encoded);
File.WriteAllBytes(Path.Combine(output,"overlay.jpg"),encoded);
var report=new { status=valid?"CandidateNeedsReview":"NoValidCandidate", metadata, loadMs, inferenceMs,
    presets=Enum.GetValues<ScanPreset>().Select(p=>ScanOptions.For(p) with {Warmth=p==ScanPreset.OriginalColor?0:0.3}),
    inputWidth=source.Width,inputHeight=source.Height, peaks, corners=corners.Select(p=>new[] {p.X,p.Y}),
    modelSha256=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(modelPath))),
    warning="Experimental postprocessing, not yet parity-checked against upstream; peak scores are not calibrated confidence; explicit orientation=identity." };
var json=JsonSerializer.Serialize(report,new JsonSerializerOptions {WriteIndented=true});
File.WriteAllText(Path.Combine(output,"result.json"),json); Console.WriteLine(json);
