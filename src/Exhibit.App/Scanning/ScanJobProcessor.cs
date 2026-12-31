using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Windows.Media.Imaging;
using OpenCvSharp;
using Exhibit.Scanning.Experimental;
namespace Exhibit.App.Scanning;

// Native image and model calls run only inside the supervised worker in production.
internal static class ScanJobProcessor
{
    public static ScanVersion Process(ScanJob job, Dictionary<string,double> stages, CancellationToken ct, Action<string> progress, bool bypassModels=false, DocResPaperLight? paperLight=null)
    {
        var clock=Stopwatch.StartNew(); job.Options.Validate();progress("decode-header");
        if (new FileInfo(job.Source).Length > 128_000_000) throw new NotSupportedException("原图超过128MB预算");
        int orientation=1;
        using (var file=File.OpenRead(job.Source))
        {
            var decoder=BitmapDecoder.Create(file,BitmapCreateOptions.DelayCreation,BitmapCacheOption.None);var frame=decoder.Frames[0];
            if ((long)frame.PixelWidth*frame.PixelHeight>40_000_000) throw new NotSupportedException("原图超过4000万像素");
            if (frame.Metadata is BitmapMetadata metadata) { try { var tag=metadata.GetQuery("/app1/ifd/{ushort=274}"); if(tag is not null) orientation=Convert.ToInt32(tag); } catch(NotSupportedException) { } }
        }
        if(orientation is <1 or >8) throw new NotSupportedException("方向标记无效");
        var bytes=File.ReadAllBytes(job.Source); var hash=Convert.ToHexString(SHA256.HashData(bytes)); ct.ThrowIfCancellationRequested();
        progress("decode-pixels");
        using var decoded=Cv2.ImDecode(bytes,ImreadModes.Unchanged|ImreadModes.IgnoreOrientation);
        if(decoded.Empty() || decoded.Depth()!=MatType.CV_8U || (long)decoded.Width*decoded.Height>40_000_000) throw new NotSupportedException("只支持8位图像及4000万像素以内输入");
        var sourceWidth=decoded.Width;var sourceHeight=decoded.Height;
        using var bgr=ToBgr(decoded);
        using var oriented=Orient(bgr,orientation);
        bgr.Dispose();decoded.Dispose();
        stages["decodeOrientationMs"]=clock.Elapsed.TotalMilliseconds; clock.Restart();
        ct.ThrowIfCancellationRequested();progress("detect"); var analysis=bypassModels?ScanExperiment.AnalyzeTraditional(oriented,ct):ScanExperiment.Analyze(oriented,ct,progress);job.DetectionBackend=analysis.Backend;job.DetectionNote=analysis.Reason; stages["detectMs"]=clock.Elapsed.TotalMilliseconds;clock.Restart();
        if(bypassModels)analysis=analysis with {Backend=analysis.Backend+"-worker-recovery",Reason="Model worker terminated; traditional detection used. "+analysis.Reason};
        if (analysis.Recommended is null)
        {
            Point2f[] fullFrame = [new(0,0),new(oriented.Width-1,0),new(oriented.Width-1,oriented.Height-1),new(0,oriented.Height-1)];
            analysis = analysis with
            {
                Recommended = new Candidate(fullFrame, 0),
                Backend = analysis.Backend + "-uncropped-no-boundary-v1",
                Reason = "未确定纸面边界，已保留整幅继续处理。" + analysis.Reason
            };
        }
        job.DetectionBackend=analysis.Backend;job.DetectionNote=analysis.Reason;
        var corners=analysis.Recommended.Corners;
        progress("warp");
        using var corrected=ScanExperiment.Correct(oriented,corners,ScanPreset.OriginalColor,6000,24_000_000,ct); stages["warpMs"]=clock.Elapsed.TotalMilliseconds;clock.Restart();
        oriented.Dispose(); // Warped output owns its pixels; release original before enhancement.
        progress(job.Options.DocResPaperLight?"enhance-docres":"enhance");
        var options=bypassModels?job.Options with {DocResPaperLight=false}:job.Options;
        if(bypassModels&&job.Options.DocResPaperLight)job.PaperLight=new(false,"fallback","model-worker-terminated");
        ScanExperiment.ApplyPreset(corrected,options,ct,report=>job.PaperLight=report,paperLight);stages["enhanceMs"]=clock.Elapsed.TotalMilliseconds;clock.Restart();
        progress("encode");
        if(!Cv2.ImEncode(".png",corrected,out var encoded))throw new IOException("编码失败");stages["encodeMs"]=clock.Elapsed.TotalMilliseconds;clock.Restart();ct.ThrowIfCancellationRequested();
        progress("save-pending");
        var manifest=ScanQueue.Manifest(job.Root,job.Source);Directory.CreateDirectory(Path.GetDirectoryName(manifest)!);
        var output=Path.Combine(Path.GetDirectoryName(manifest)!,job.Id+".png");var temp=output+".pending";
        try
        {
            using(var file=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){file.Write(encoded);file.Flush(true);}ct.ThrowIfCancellationRequested();
            using var warp=Cv2.GetPerspectiveTransform(corners,new[]{new Point2f(0,0),new Point2f(corrected.Width-1,0),new Point2f(corrected.Width-1,corrected.Height-1),new Point2f(0,corrected.Height-1)});
            var h=Enumerable.Range(0,9).Select(i=>warp.At<double>(i/3,i%3)).ToArray();var o=OrientationMatrix(sourceWidth,sourceHeight,orientation);
            var forward=Enumerable.Range(0,9).Select(i=>Enumerable.Range(0,3).Sum(k=>h[i/3*3+k]*o[k*3+i%3])).ToArray();
            using var sourceMap=new Mat(3,3,MatType.CV_64FC1);for(var i=0;i<9;i++)sourceMap.Set(i/3,i%3,forward[i]);using var inverse=sourceMap.Inv().ToMat();
            var result=new ScanVersion(output,hash,job.Options,orientation,corners.Select(p=>new[]{(double)p.X,(double)p.Y}).ToArray(),DateTimeOffset.UtcNow,corrected.Width,corrected.Height,forward,Enumerable.Range(0,9).Select(i=>inverse.At<double>(i/3,i%3)).ToArray());
            result=result with { Algorithm=analysis.Backend,DetectionNote=analysis.Reason,PaperLight=job.PaperLight };
            stages["saveMs"]=clock.Elapsed.TotalMilliseconds;return result;
        }
        catch { if(File.Exists(temp))File.Delete(temp);throw; }
    }
    private static Mat Orient(Mat source,int o)
    {
        if(o==1)return new Mat(source,new Rect(0,0,source.Width,source.Height));
        var result=new Mat();try { switch(o){case 1:source.CopyTo(result);break;case 2:Cv2.Flip(source,result,FlipMode.Y);break;case 3:Cv2.Rotate(source,result,RotateFlags.Rotate180);break;case 4:Cv2.Flip(source,result,FlipMode.X);break;case 5:Cv2.Transpose(source,result);break;case 6:Cv2.Rotate(source,result,RotateFlags.Rotate90Clockwise);break;case 7:Cv2.Transpose(source,result);Cv2.Flip(result,result,FlipMode.XY);break;case 8:Cv2.Rotate(source,result,RotateFlags.Rotate90Counterclockwise);break;}return result;}catch{result.Dispose();throw;}
    }
    private static Mat ToBgr(Mat decoded)
    {
        if(decoded.Channels()==3)return new Mat(decoded,new Rect(0,0,decoded.Width,decoded.Height));
        var bgr=new Mat();
        try
        {
            if(decoded.Channels()==4)
            {
                using var alpha=new Mat();Cv2.ExtractChannel(decoded,alpha,3);Cv2.MinMaxLoc(alpha,out double min,out double _);
                if(min<255)throw new NotSupportedException("暂不处理透明图像");
                Cv2.CvtColor(decoded,bgr,ColorConversionCodes.BGRA2BGR);
            }
            else if(decoded.Channels()==1)Cv2.CvtColor(decoded,bgr,ColorConversionCodes.GRAY2BGR);
            else throw new NotSupportedException("图像通道不支持");
            return bgr;
        }
        catch{bgr.Dispose();throw;}
    }
    private static double[] OrientationMatrix(int w,int h,int o)=>o switch
    {
        1=>[1,0,0,0,1,0,0,0,1],2=>[-1,0,w-1,0,1,0,0,0,1],3=>[-1,0,w-1,0,-1,h-1,0,0,1],4=>[1,0,0,0,-1,h-1,0,0,1],
        5=>[0,1,0,1,0,0,0,0,1],6=>[0,-1,h-1,1,0,0,0,0,1],7=>[0,-1,h-1,-1,0,w-1,0,0,1],8=>[0,1,0,-1,0,w-1,0,0,1],_=>throw new ArgumentOutOfRangeException(nameof(o))
    };
}
