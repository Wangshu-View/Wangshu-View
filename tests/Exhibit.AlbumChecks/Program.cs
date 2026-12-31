using Exhibit.App.Album;
using Exhibit.App.Pages;
using Exhibit.Core;
using System.Windows.Media;
using System.Buffers;
using System.IO;
using Exhibit.App.Capture;
using Exhibit.App.Imaging;
using Exhibit.App.Scanning;
using Exhibit.Scanning.Experimental;
if(args.Contains("--verify-scan-settings"))
{
    var reloadedTuning=ScanTuning.Load();
    if(!reloadedTuning.Options.DocResPaperLight||reloadedTuning.Options.Preset!=ScanPreset.Clean||reloadedTuning.Options.Warmth!=0.12||
        ScanTuning.ForPreset(reloadedTuning,ScanPreset.Comfortable).InkStrength!=0.13)throw new Exception("Restart settings lost");
    Console.WriteLine("PASS: scan profiles and light switch survive a fresh process.");return;
}
var tuningPath=Path.Combine(AppContext.BaseDirectory,"data","scan-tuning.json");
var tuningBackup=File.Exists(tuningPath)?File.ReadAllBytes(tuningPath):null;
try
{
    var clean=ScanOptions.For(ScanPreset.Clean) with {DocResPaperLight=true,Warmth=0.12};
    var natural=ScanOptions.For(ScanPreset.Comfortable) with {InkStrength=0.13};
    ScanTuning.Save(new(clean));ScanTuning.Save(new(natural));
    var selected=ScanTuning.Load();
    if(ScanTuning.ForPreset(selected,ScanPreset.Clean)!=clean)throw new Exception("Preset parameters lost on switch");
    ScanTuning.Save(new(ScanTuning.ForPreset(selected,ScanPreset.Clean)));
    var start=new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!){UseShellExecute=false,CreateNoWindow=true};
    if(string.Equals(Path.GetFileNameWithoutExtension(Environment.ProcessPath),"dotnet",StringComparison.OrdinalIgnoreCase))start.ArgumentList.Add(System.Reflection.Assembly.GetExecutingAssembly().Location);
    start.ArgumentList.Add("--verify-scan-settings");
    using var restart=System.Diagnostics.Process.Start(start)!;
    if(!restart.WaitForExit(20000)){restart.Kill(true);throw new Exception("Settings restart probe timed out");}
    if(restart.ExitCode!=0)throw new Exception("Settings restart probe failed");
    File.WriteAllText(tuningPath,System.Text.Json.JsonSerializer.Serialize(new ScanTuningState(natural,false,1)));
    var legacy=ScanTuning.Load();if(legacy.AutoQueue||legacy.Options!=natural)throw new Exception("Legacy settings migration lost values");
    File.WriteAllText(tuningPath,System.Text.Json.JsonSerializer.Serialize(new ScanTuningState(new(ScanPreset.Clean,244,0,0.28,0.95,true),true,1)));
    if(ScanTuning.Load().Options!=(ScanOptions.For(ScanPreset.Clean) with {DocResPaperLight=true}))throw new Exception("Factory defaults upgrade lost light selection");
    Console.WriteLine("PASS: independent preset tuning, model switch, fresh-process persistence and legacy migration.");
}
finally
{
    if(tuningBackup is not null)File.WriteAllBytes(tuningPath,tuningBackup);else File.Delete(tuningPath);
}
using(var gradient=new OpenCvSharp.Mat(64,512,OpenCvSharp.MatType.CV_8UC3,new OpenCvSharp.Scalar(210,210,210)))
{
    for(var x=0;x<256;x++)OpenCvSharp.Cv2.Line(gradient,new(x,20),new(x,40),new OpenCvSharp.Scalar(x,x,x));
    OpenCvSharp.Cv2.Rectangle(gradient,new OpenCvSharp.Rect(320,20,40,20),new OpenCvSharp.Scalar(30,30,170),-1);
    ScanExperiment.ApplyPreset(gradient,ScanOptions.For(ScanPreset.Clean));
    var levels=Enumerable.Range(0,256).Select(x=>gradient.At<OpenCvSharp.Vec3b>(30,x).Item0).Distinct().Count();
    var red=gradient.At<OpenCvSharp.Vec3b>(30,330);
    if(levels<32||red.Item2<=red.Item0*2)throw new Exception("Clean output lost grayscale levels or red ink");
    Console.WriteLine("PASS: strong Clean retains continuous gray levels and colored ink.");
}
var image = new DrawingImage(); image.Freeze();
var a = new PageDocument("A", null, new CanvasPage(100, 200), image);
var b = new PageDocument("B", null, new CanvasPage(100, 200), image);
var album = new AlbumSession(); album.Items.Add(a); album.Items.Add(b); album.SetCurrent(a);
album.ToggleMulti(); album.ToggleMark(b);
if (!a.IsCurrent || b.IsCurrent || album.Marked.Count != 1) throw new Exception("Marking changed preview");
album.ToggleAll(); if (album.Marked.Count != 2) throw new Exception("Select all failed");
album.EndMulti(); if (album.IsMulti || album.Marked.Count != 0 || !a.IsCurrent) throw new Exception("Exit must clear marks, preserve preview");
album.ToggleMulti(); album.ToggleMark(b); album.IsBusy = true;
if (album.RemoveMarked().Count != 0 || album.Items.Count != 2) throw new Exception("Busy guard failed");
album.IsBusy = false; var removed = album.RemoveMarked();
if (removed.Count != 1 || removed[0] != b || album.Items.Count != 1 || !a.IsCurrent || b.IsMarked) throw new Exception("Remove selection failed");
album.ToggleAll(); album.RemoveMarked();
if (album.Items.Count != 0) throw new Exception("Removing all failed");
Console.WriteLine("PASS: multi-select isolated from preview, shared marks, select-all, clear-on-exit, busy guard, selected removal and empty album.");

var pooled = ArrayPool<byte>.Shared.Rent(16);
var packet = new CameraFrame(pooled, 2, 2, 1);
Parallel.For(0, 1000, _ => { using var borrowed = packet.Retain(); if (borrowed.Length != 16) throw new Exception("Frame lifetime mismatch"); });
packet.Dispose();
var rawPixels = new byte[] { 0, 0, 255, 255, 0, 255, 0, 255, 255, 0, 0, 255, 255, 255, 255, 255 };
var saved = await CaptureStore.SaveAsync(new CameraPhoto(null, new RawPhoto(rawPixels, 2, 2), 2, 2, "unit-test raw native frame"));
try
{
    var relative = Path.GetRelativePath(CaptureStore.Folder, saved).Split(Path.DirectorySeparatorChar);
    if (relative.Length != 3 || !System.Text.RegularExpressions.Regex.IsMatch(relative[0], @"^\d{4}\.\d{2}$") || !System.Text.RegularExpressions.Regex.IsMatch(relative[1], @"^\d{4}\.\d{2}\.\d{2}$") || !System.Text.RegularExpressions.Regex.IsMatch(relative[2], @"^\d{2}-\d{2}-\d{2}(-\d+)?\.png$"))
        throw new Exception("Photo date folders/time-only name incorrect");
    var decoded = ImageLoader.Load(saved);
    var actualPixels = new byte[16];new System.Windows.Media.Imaging.FormatConvertedBitmap(decoded,PixelFormats.Bgra32,null,0).CopyPixels(actualPixels, 8, 0);
    if (decoded.PixelWidth != 2 || decoded.PixelHeight != 2 || !actualPixels.SequenceEqual(rawPixels))
        throw new Exception("Raw photo PNG changed resolution or pixel values");
    Console.WriteLine("PASS: concurrent frame retention and lossless raw-frame PNG save/decode.");
}
finally { File.Delete(saved); File.Delete(saved + ".json"); }

var orientationPixels=Enumerable.Range(1,6).SelectMany(n=>new byte[]{(byte)n,(byte)(n+10),(byte)(n+20),255}).ToArray();
var originalPhoto=new CameraPhoto(null,new(orientationPixels,3,2),3,2,"orientation-check");
foreach(var (angle,expected) in new[]{(90,new byte[]{4,1,5,2,6,3}),(180,new byte[]{6,5,4,3,2,1}),(270,new byte[]{3,6,2,5,1,4})})
{
    var oriented=CameraOrientation.Rotate(originalPhoto,angle);var raw=oriented.Raw!;
    if((long)oriented.Width*oriented.Height!=6 || !Enumerable.Range(0,6).Select(n=>raw.Pixels[n*4]).SequenceEqual(expected) || !Enumerable.Range(0,6).All(n=>raw.Pixels[n*4+3]==255))
        throw new Exception("Quarter-turn rotation changed/lost pixels or orientation");
}
if(CameraOrientation.Effective(new("",null,"Portrait"),1920,1080)!=90 || CameraOrientation.Effective(new("",null,"Landscape",90),1920,1080)!=90 || CameraOrientation.Effective(new("",null,"Native",270),1920,1080)!=270 || CameraOrientation.Effective(new("",null,"Portrait",90),1920,1080)!=180)
    throw new Exception("Camera orientation preference not respected");
foreach(var cue in Enum.GetValues<Exhibit.App.Audio.SoundCue>())
{
    var pcm=Exhibit.App.Audio.SoundFeedback.CreatePcm(cue);
    if(pcm.Length<1000 || pcm.Length>44100 || pcm.Length%2!=0 || !pcm.Any(v=>v!=0))throw new Exception("Invalid PCM cue");
}
var soundError=await Exhibit.App.Audio.SoundFeedback.PlayAsync(Exhibit.App.Audio.SoundCue.Shutter,"missing-test-device",.3);
if(soundError is null || !soundError.Contains("断开"))
    throw new Exception("Missing sound output must not fall back to the default speaker");
Console.WriteLine("PASS: portrait/landscape preference, lossless quarter-turn pixels, all audio cues and missing audio device isolation.");
if(Enum.GetValues<Exhibit.App.Audio.SoundCue>().Length!=2)throw new Exception("Only shutter/page cues should remain");
foreach(var cue in Enum.GetValues<Exhibit.App.Audio.SoundCue>())
{
 var pcm=Exhibit.App.Audio.SoundFeedback.CreatePcm(cue);
 if(BitConverter.ToInt16(pcm,0)!=0 || BitConverter.ToInt16(pcm,pcm.Length-2)!=0)throw new Exception("PCM endpoints must be silent");
 if(Enumerable.Range(0,pcm.Length/2).Max(i=>Math.Abs((int)BitConverter.ToInt16(pcm,i*2)))>=32700)throw new Exception("PCM clips");
}
Console.WriteLine("PASS: two synthesized cues have silent endpoints and bounded peaks.");

var historyFolder = Path.Combine(AppContext.BaseDirectory, "history-check-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(historyFolder);
var historyFiles = new List<string>();
try
{
    for (var n = 0; n < 15; n++)
    {
        var path = Path.Combine(historyFolder, n + ".png"); File.WriteAllBytes(path, Array.Empty<byte>());
        File.SetLastWriteTimeUtc(path, new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddMinutes(n)); historyFiles.Add(path);
    }
    var recent = CaptureHistory.RecentPaths(historyFolder, 3);
    if (CaptureHistory.RecentPaths(historyFolder, 3, AlbumStartupScope.None).Length != 0 ||
        CaptureHistory.RecentPaths(historyFolder, 3, AlbumStartupScope.Today, DateTime.Today.AddDays(-1)).Length != 0 ||
        CaptureHistory.RecentPaths(historyFolder, 3, AlbumStartupScope.Today, DateTime.Today).Length != 3)
        throw new Exception("Startup album scope filter incorrect");
    if (!recent.SequenceEqual(historyFiles.TakeLast(3)) || CaptureHistory.RecentPaths(historyFolder, 0).Length != 0)
        throw new Exception("Bounded recent history selection incorrect");
    foreach(var day in new[]{"2024.03.05","2024-03-05"})
    {
        var directory=Path.Combine(historyFolder,day);Directory.CreateDirectory(directory);
        var path=Path.Combine(directory,"08-00-00.png");File.WriteAllBytes(path,[]);historyFiles.Add(path);
    }
    if(CaptureHistory.RecentPaths(historyFolder,200,AlbumStartupScope.Today,new DateTime(2024,3,5)).Length!=2)
        throw new Exception("Dotted and legacy date folders must both restore by capture day");
    Console.WriteLine("PASS: bounded recent history keeps newest entries in chronological order.");
}
finally { foreach (var path in historyFiles) File.Delete(path); foreach(var directory in Directory.GetDirectories(historyFolder))Directory.Delete(directory); Directory.Delete(historyFolder); }

var scanRoot = Path.Combine(Directory.GetCurrentDirectory(), "artifacts", "scanning-app-checks-"+Guid.NewGuid().ToString("N")[..6]);
Directory.CreateDirectory(scanRoot);
var scanInput=Path.Combine(scanRoot,"原图.png");
using(var mat=new OpenCvSharp.Mat(800,600,OpenCvSharp.MatType.CV_8UC3,new OpenCvSharp.Scalar(30,30,30)))
{
    OpenCvSharp.Cv2.Rectangle(mat,new OpenCvSharp.Rect(80,60,440,680),new OpenCvSharp.Scalar(230,230,230),-1);
    OpenCvSharp.Cv2.Line(mat,new OpenCvSharp.Point(130,200),new OpenCvSharp.Point(450,200),new OpenCvSharp.Scalar(30,30,30),2);
    OpenCvSharp.Cv2.ImWrite(scanInput,mat);
}
var sourceHash=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(scanInput)));
await using(var queue=new Exhibit.App.Scanning.ScanQueue())
{
    var options=Exhibit.Scanning.Experimental.ScanOptions.For(Exhibit.Scanning.Experimental.ScanPreset.Comfortable);
    var first=new Exhibit.App.Scanning.ScanJob(scanInput,scanRoot,options);
    var broken=new Exhibit.App.Scanning.ScanJob(scanInput,scanRoot,options with { Warmth=double.NaN });
    var second=new Exhibit.App.Scanning.ScanJob(scanInput,scanRoot,options with { Preset=Exhibit.Scanning.Experimental.ScanPreset.Pencil });
    var cancelled=new Exhibit.App.Scanning.ScanJob(scanInput,scanRoot,options);cancelled.Cancellation.Cancel();
    if(!queue.TrySubmit(first)||!queue.TrySubmit(broken)||!queue.TrySubmit(second)||!queue.TrySubmit(cancelled))throw new Exception("Unexpected queue rejection");
    var timeout=System.Diagnostics.Stopwatch.StartNew();
    while(new[]{first,broken,second,cancelled}.Any(j=>j.State is "等待处理" or "处理中")&&timeout.Elapsed.TotalSeconds<30)await Task.Delay(50);
    if(first.Result is null||second.Result is null||!broken.State.StartsWith("处理失败")||!cancelled.State.StartsWith("已取消"))throw new Exception("Queue state/recovery failure");
    if(first.Result.SourceToOutput is not {Length:9} || first.Result.OutputToSource is not {Length:9} || first.Result.OutputWidth<2)throw new Exception("Missing geometry metadata");
    var forwardMap=first.Result.SourceToOutput;var inverseMap=first.Result.OutputToSource;
    for(var n=0;n<9;n++){var value=Enumerable.Range(0,3).Sum(k=>forwardMap[n/3*3+k]*inverseMap[k*3+n%3]);if(Math.Abs(value-(n%4==0?1:0))>1e-6)throw new Exception("Geometry map round trip mismatch");}
    if(first.Result.Output==second.Result.Output||first.Result.Options.Preset!=Exhibit.Scanning.Experimental.ScanPreset.Comfortable||second.Result.Options.Preset!=Exhibit.Scanning.Experimental.ScanPreset.Pencil)throw new Exception("Version or snapshot mismatch");
    if(Exhibit.App.Scanning.ScanQueue.Versions(scanRoot,scanInput).Length!=2)throw new Exception("Version publication failed");
    if(sourceHash!=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(scanInput))))throw new Exception("Original changed");
    if(CaptureHistory.RecentPaths(scanRoot,200).Length!=1)throw new Exception("Processed versions leaked into album history");
    var noBoundaryInput=Path.Combine(scanRoot,"无边界.png");
    using(var uniform=new OpenCvSharp.Mat(480,640,OpenCvSharp.MatType.CV_8UC3,new OpenCvSharp.Scalar(180,180,180)))
        OpenCvSharp.Cv2.ImWrite(noBoundaryInput,uniform);
    foreach(var preset in new[]{Exhibit.Scanning.Experimental.ScanPreset.OriginalColor,Exhibit.Scanning.Experimental.ScanPreset.Clean})
    {
        var noBoundary=new Exhibit.App.Scanning.ScanJob(noBoundaryInput,scanRoot,Exhibit.Scanning.Experimental.ScanOptions.For(preset));
        if(!queue.TrySubmit(noBoundary))throw new Exception("Fallback job rejected");
        timeout.Restart();
        while(noBoundary.State is "等待处理" or "处理中" && timeout.Elapsed.TotalSeconds<30)await Task.Delay(50);
        var version=noBoundary.Result??throw new Exception("No-boundary image did not complete processing");
        if(version.OutputWidth!=640||version.OutputHeight!=480||!version.Algorithm.Contains("uncropped-no-boundary"))throw new Exception("Full-frame fallback metadata mismatch");
        using var result=OpenCvSharp.Cv2.ImRead(version.Output);
        if(preset==Exhibit.Scanning.Experimental.ScanPreset.OriginalColor)
        {
            using var original=OpenCvSharp.Cv2.ImRead(noBoundaryInput);
            if(OpenCvSharp.Cv2.Norm(original,result,OpenCvSharp.NormTypes.INF)!=0)throw new Exception("Full-frame original color changed pixels");
        }
        else if(OpenCvSharp.Cv2.Mean(result).Val0<=180)throw new Exception("Full-frame clean enhancement did not run");
    }
    Console.WriteLine("PASS: undetected boundaries complete original-color and clean processing with full-frame geometry.");
    var overload=Enumerable.Range(0,100).Select(_=>new Exhibit.App.Scanning.ScanJob(scanInput,scanRoot,options)).ToArray();foreach(var job in overload)job.Cancellation.Cancel();
    if(overload.Count(queue.TrySubmit)==100)throw new Exception("Queue failed to bound pending jobs");
    Console.WriteLine("PASS: async scan queue, failure continuation, cancellation, immutable snapshots, original hash, distinct published versions, hidden outputs and bounded queue.");
}

// A burst must not fan out WIC decoders, including when an old decode cannot stop.
var latestLoader=new LatestImageRequest();
using(var entered=new ManualResetEventSlim())
using(var release=new ManualResetEventSlim())
{
    var concurrent=0;var peak=0;var runs=0;
    int Decode(int value)
    {
        var active=Interlocked.Increment(ref concurrent);peak=Math.Max(peak,active);Interlocked.Increment(ref runs);
        try{if(value==0){entered.Set();if(!release.Wait(TimeSpan.FromSeconds(5)))throw new TimeoutException();}return value;}
        finally{Interlocked.Decrement(ref concurrent);}
    }
    var first=latestLoader.RunAsync(_=>Decode(0));
    if(!entered.Wait(TimeSpan.FromSeconds(5)))throw new Exception("First decode never started");
    var burst=Enumerable.Range(1,100).Select(n=>latestLoader.RunAsync(_=>Decode(n))).ToArray();
    release.Set();
    try{await first;throw new Exception("Obsolete running decode was published");}catch(OperationCanceledException){}
    for(var i=0;i<burst.Length-1;i++)try{await burst[i];throw new Exception("Obsolete queued decode ran");}catch(OperationCanceledException){}
    if(await burst[^1]!=100||peak!=1||runs!=2)throw new Exception("Latest image work was not bounded");
}
try{await latestLoader.RunAsync<int>(_=>throw new IOException("fixture"));throw new Exception("Decode exception swallowed");}catch(IOException){}
if(await latestLoader.RunAsync(_=>7)!=7)throw new Exception("Decode gate did not recover after failure");
var bulkAlbum=new AlbumSession();
for(var n=0;n<1000;n++)bulkAlbum.Items.Add(new PageDocument(n.ToString(),null,new CanvasPage(2,2),image));
bulkAlbum.ToggleMulti();var notifications=0;bulkAlbum.PropertyChanged+=(_,_)=>notifications++;
bulkAlbum.ToggleAll();if(notifications!=1||bulkAlbum.Marked.Count!=1000)throw new Exception("Bulk album mark notification storm");
bulkAlbum.Items.Clear();if(bulkAlbum.CanAct||bulkAlbum.Marked.Count!=0)throw new Exception("Album reset retained removed marks");
var returned=0;var ownedFrame=new CameraFrame(new byte[16],2,2,1,_=>returned++);
var retained=ownedFrame.Retain();ownedFrame.Dispose();if(returned!=0)throw new Exception("Frame returned before last consumer");retained.Dispose();if(returned!=1)throw new Exception("Frame owner not notified exactly once");
Console.WriteLine("PASS: latest-only serialized image decode, cancellation/failure recovery, batched selection/reset and exact frame ownership.");

var ignoredAlpha=new byte[]{12,34,56,0,78,90,123,128};
var opaquePath=await CaptureStore.SaveAsync(new CameraPhoto(null,new RawPhoto(ignoredAlpha,2,1),2,1,"opaque camera padding test"));
try
{
 var loaded=ImageLoader.Load(opaquePath);var opaque=new byte[8];
 new System.Windows.Media.Imaging.FormatConvertedBitmap(loaded,PixelFormats.Bgra32,null,0).CopyPixels(opaque,8,0);
 if(!opaque.SequenceEqual(new byte[]{12,34,56,255,78,90,123,255}))throw new Exception("Camera's ignored alpha leaked into photo transparency or changed RGB");
}
finally{File.Delete(opaquePath);File.Delete(opaquePath+".json");}
Console.WriteLine("PASS: opaque camera frames preserve RGB when the unused alpha byte is zero or undefined.");
