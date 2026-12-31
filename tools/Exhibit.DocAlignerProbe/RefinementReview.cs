using System.Diagnostics;
using System.Text.Json;
using Exhibit.Scanning.Experimental;
using OpenCvSharp;

namespace Exhibit.DocAlignerProbe;

public static class RefinementReview
{
    public static void Run(Mat source,Point2f[] coarse,string outputDirectory)
    {
        Directory.CreateDirectory(outputDirectory);
        var watch=Stopwatch.StartNew();
        var refined=PaperEdgeRefiner.Refine(source,coarse);
        var refinementMs=watch.Elapsed.TotalMilliseconds;
        using var overlay=source.Clone();
        Cv2.Polylines(overlay,new[] {coarse.Select(p=>new Point((int)p.X,(int)p.Y)).ToArray()},true,new Scalar(0,0,255),3);
        Cv2.Polylines(overlay,new[] {refined.Corners.Select(p=>new Point((int)p.X,(int)p.Y)).ToArray()},true,new Scalar(0,220,0),3);
        Save(overlay,Path.Combine(outputDirectory,"overlay.jpg"));
        using var before=ScanExperiment.Correct(source,coarse,ScanOptions.For(ScanPreset.Comfortable) with {Warmth=0.3});
        using var corrected=ScanExperiment.Correct(source,refined.Corners,ScanPreset.OriginalColor);
        using var comfort=corrected.Clone();
        ScanExperiment.ApplyPreset(comfort,ScanOptions.For(ScanPreset.Comfortable) with {Warmth=0.3});
        Save(corrected,Path.Combine(outputDirectory,"OriginalColor.png"));
        Save(comfort,Path.Combine(outputDirectory,"Comfortable.png"));
        using var preview=new Mat();
        Cv2.Resize(comfort,preview,new Size(800,(int)(800.0*comfort.Height/comfort.Width)),0,0,InterpolationFlags.Area);
        Save(preview,Path.Combine(outputDirectory,"preview.jpg"));
        using var pair=new Mat(1200,1640,MatType.CV_8UC3,new Scalar(235,235,235));
        Place(before,pair,0,"MODEL ONLY"); Place(comfort,pair,820,refined.Applied?"PAPER EDGES + SAFETY MARGIN":"UNCERTAIN: MODEL PRESERVED");
        Save(pair,Path.Combine(outputDirectory,"before-after.jpg"));
        var report=new {status=refined.Applied?"RefinedNeedsReview":"ModelPreservedNeedsReview",refined.Applied,refined.Reason,
            refinementMs,refined.SafetyMarginPixels,modelCorners=coarse.Select(p=>new[]{p.X,p.Y}),
            finalCorners=refined.Corners.Select(p=>new[]{p.X,p.Y}),refined.Edges,
            outputWidth=comfort.Width,outputHeight=comfort.Height,
            effects=ScanOptions.For(ScanPreset.Comfortable) with {Warmth=0.3},
            warning="Experimental light-paper refinement; content completeness requires review. No manual corners used."};
        File.WriteAllText(Path.Combine(outputDirectory,"refinement.json"),JsonSerializer.Serialize(report,new JsonSerializerOptions {WriteIndented=true}));
        Console.WriteLine(JsonSerializer.Serialize(report));
    }
    private static void Place(Mat page,Mat canvas,int x,string label)
    {
        var scale=Math.Min(780.0/page.Width,1120.0/page.Height);
        using var small=new Mat(); Cv2.Resize(page,small,new Size((int)(page.Width*scale),(int)(page.Height*scale)),0,0,InterpolationFlags.Area);
        using var region=new Mat(canvas,new Rect(x+(820-small.Width)/2,65,small.Width,small.Height));small.CopyTo(region);
        Cv2.PutText(canvas,label,new Point(x+15,35),HersheyFonts.HersheySimplex,0.5,Scalar.Black,1);
    }
    private static void Save(Mat image,string path)
    {
        if(!Cv2.ImEncode(Path.GetExtension(path),image,out var encoded)) throw new IOException("Encoding failed");
        File.WriteAllBytes(path,encoded);
    }
}
