using System.Text.Json;
using Exhibit.Scanning.Experimental;
using Microsoft.ML.OnnxRuntime;
using OpenCvSharp;

namespace Exhibit.DocAlignerProbe;

internal static class ReviewImages
{
    internal static void Save(Mat image,string path)
    {
        Cv2.ImEncode(Path.GetExtension(path),image,out var bytes);
        File.WriteAllBytes(path,bytes);
    }
    internal static void Preview(Mat image,string path)
    {
        var scale=Math.Min(1,1000.0/Math.Max(image.Width,image.Height));
        using var preview=new Mat();
        Cv2.Resize(image,preview,new Size((int)(image.Width*scale),(int)(image.Height*scale)),0,0,InterpolationFlags.Area);
        Save(preview,path);
    }
}

internal static class OrientationReview
{
    internal static void Run(string model,string input,string output,bool padding=false)
    {
        Directory.CreateDirectory(output);
        using var source=Cv2.ImDecode(File.ReadAllBytes(input),ImreadModes.Color|ImreadModes.IgnoreOrientation);
        using var options=new SessionOptions {IntraOpNumThreads=1,InterOpNumThreads=1};
        using var session=new InferenceSession(model,options);
        var reports=new List<object>();
        for(var turn=0;turn<(padding?12:4);turn++)
        {
            using var rotated=new Mat();
            using var canvas=new Mat();
            var border=padding?turn/4+1:0;
            var left=border==0?0:(int)(source.Width*0.15);
            var top=border==0?0:(int)(source.Height*0.15);
            if(border==3) { left=(Math.Max(source.Width,source.Height)-source.Width)/2; top=(Math.Max(source.Width,source.Height)-source.Height)/2; }
            Cv2.CopyMakeBorder(source,canvas,top,top,left,left,border==2?BorderTypes.Replicate:BorderTypes.Constant,new Scalar(30,30,30));
            var rotation=turn%4;
            if(rotation==0) canvas.CopyTo(rotated);
            else Cv2.Rotate(canvas,rotated,rotation switch {1=>RotateFlags.Rotate90Clockwise,2=>RotateFlags.Rotate180,_=>RotateFlags.Rotate90Counterclockwise});
            using var value=OrtValue.CreateTensorValueFromMemory(DocAlignerDecoder.Preprocess(rotated),[1,3,256,256]);
            using var run=new RunOptions();
            using var results=session.Run(run,new[]{"img"},new[]{value},new[]{"heatmap"});
            var shape=results[0].GetTensorTypeAndShape().Shape;
            var decoded=DocAlignerDecoder.Decode(results[0].GetTensorDataAsSpan<float>().ToArray(),(int)shape[3],(int)shape[2],rotated.Size());
            var corners=decoded.Corners.Select(p=>rotation switch
            {
                1=>new Point2f(p.Y,canvas.Height-1-p.X),
                2=>new Point2f(canvas.Width-1-p.X,canvas.Height-1-p.Y),
                3=>new Point2f(canvas.Width-1-p.Y,p.X),
                _=>p
            }).Select(p=>new Point2f(p.X-left,p.Y-top)).ToArray();
            if(corners.Length==4)
            {
                var center=new Point2f(corners.Average(p=>p.X),corners.Average(p=>p.Y));
                corners=corners.OrderBy(p=>Math.Atan2(p.Y-center.Y,p.X-center.X)).ToArray();
                var start=Array.FindIndex(corners,p=>p==corners.MinBy(v=>v.X+v.Y));
                corners=Enumerable.Range(0,4).Select(i=>corners[(start+i)%4]).ToArray();
            }
            var valid=corners.Length==4&&corners.All(p=>p.X>=0&&p.Y>=0&&p.X<source.Width&&p.Y<source.Height)&&Cv2.IsContourConvex(corners)&&Math.Abs(Cv2.ContourArea(corners))>source.Total()*0.05;
            reports.Add(new {turn,valid,decoded.Peaks,corners=corners.Select(p=>new[]{p.X,p.Y})});
            using var overlay=source.Clone();
            if(valid)
            {
                Cv2.Polylines(overlay,new[]{corners.Select(p=>new Point((int)p.X,(int)p.Y)).ToArray()},true,new Scalar(0,0,255),5);
                using var corrected=ScanExperiment.Correct(source,corners,ScanPreset.OriginalColor);
                ReviewImages.Save(corrected,Path.Combine(output,$"turn-{turn}-original.jpg"));
            }
            ReviewImages.Preview(overlay,Path.Combine(output,$"turn-{turn}-overlay.jpg"));
        }
        File.WriteAllText(Path.Combine(output,"orientations.json"),JsonSerializer.Serialize(reports,new JsonSerializerOptions {WriteIndented=true}));
        Console.WriteLine(JsonSerializer.Serialize(reports));
    }
}
