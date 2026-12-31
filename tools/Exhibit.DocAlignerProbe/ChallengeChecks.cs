using System.Text.Json;
using Exhibit.Scanning.Experimental;
using OpenCvSharp;

namespace Exhibit.DocAlignerProbe;

internal static class ChallengeChecks
{
    internal static List<string> Run(string outputRoot)
    {
        var checks=new List<string>();
        void Check(bool passed,string label)
        {
            if(!passed) throw new InvalidOperationException("Challenge check failed: "+label);
            checks.Add(label);
        }
        using(var swatch=new Mat(280,360,MatType.CV_8UC3,new Scalar(10,20,40)))
        {
            using var before=swatch.Clone();
            var input=DocAlignerDecoder.PreprocessInset(swatch);
            Check(input.Length==3*256*256&&Math.Abs(input[0]-30f/255)<1e-6&&
                Math.Abs(input[128*256+128]-10f/255)<1e-6&&Math.Abs(input[2*65536+128*256+128]-40f/255)<1e-6,
                "Inset inference retains BGR/CHW and adds a neutral context border");
            Check(Cv2.Norm(before,swatch,NormTypes.INF)==0,"Inset preprocessing leaves source pixels unchanged");
        }
        foreach(var size in new[]{new Size(320,480),new Size(1573,2321)})
        {
            var left=(int)(size.Width*0.15);var top=(int)(size.Height*0.15);
            var restored=new List<Point2f>();
            var corners=new[]{new Point2f(0,0),new Point2f(size.Width-1,0),new Point2f(size.Width-1,size.Height-1),new Point2f(0,size.Height-1)};
            foreach(var p in corners)
            {
                var decoded=new Point2f((float)((p.X+left+0.5)/(size.Width+2*left)*size.Width-0.5),
                    (float)((p.Y+top+0.5)/(size.Height+2*top)*size.Height-0.5));
                restored.Add(DocAlignerDecoder.FromInset(decoded,size));
            }
            Check(restored.Zip(corners).All(p=>p.First.DistanceTo(p.Second)<0.002),$"Inset coordinates preserve pixel centers for {size.Width}x{size.Height}");
        }
        using(var source=new Mat(1000,1200,MatType.CV_8UC3,new Scalar(28,28,28)))
        {
            Cv2.Rectangle(source,new Rect(130,100,960,800),new Scalar(190,190,190),-1);
            for(var y=160;y<860;y+=34)
            {
                Cv2.PutText(source,"READ THIS PAGE",new Point(630,y),HersheyFonts.HersheySimplex,0.52,Scalar.Black,1);
                Cv2.PutText(source,"KEEP BOTH PAGES",new Point(380,y),HersheyFonts.HersheySimplex,0.52,Scalar.Black,1);
            }
            Point2f[] left=[new(130,100),new(600,100),new(600,900),new(130,900)];
            Point2f[] right=[new(600,100),new(1090,100),new(1090,900),new(600,900)];
            Point2f[] whole=[new(130,100),new(1090,100),new(1090,900),new(130,900)];
            using var before=source.Clone();
            Check(DocumentExtentGuard.Evaluate(source,left).ContinuesOutside,"Guard detects printed continuation beyond a left-page-only crop");
            Check(DocumentExtentGuard.Evaluate(source,right).ContinuesOutside,"Guard also protects continuation on the opposite side");
            Check(!DocumentExtentGuard.Evaluate(source,whole).ContinuesOutside,"Whole visible document does not trigger the continuation fallback");
            Check(Cv2.Norm(before,source,NormTypes.INF)==0,"Extent guard leaves source pixels unchanged");
            using var rotation=Cv2.GetRotationMatrix2D(new Point2f(600,500),8,0.95);
            using var tilted=new Mat();
            Cv2.WarpAffine(source,tilted,rotation,source.Size(),InterpolationFlags.Linear,BorderTypes.Constant,new Scalar(28,28,28));
            var tiltedLeft=left.Select(p=>new Point2f((float)(rotation.At<double>(0,0)*p.X+rotation.At<double>(0,1)*p.Y+rotation.At<double>(0,2)),
                (float)(rotation.At<double>(1,0)*p.X+rotation.At<double>(1,1)*p.Y+rotation.At<double>(1,2)))).ToArray();
            Check(DocumentExtentGuard.Evaluate(tilted,tiltedLeft).ContinuesOutside,"Continuation safeguard also handles a tilted printed spread");
            try {DocumentExtentGuard.Evaluate(source,left,new CancellationToken(true));throw new InvalidOperationException("Cancellation ignored");}
            catch(OperationCanceledException) {checks.Add("Extent safeguard respects pre-cancellation");}
            try {DocumentExtentGuard.Evaluate(source,[left[0],left[3],left[2],left[1]]);throw new InvalidOperationException("Invalid winding accepted");}
            catch(ArgumentException) {checks.Add("Extent safeguard rejects reversed winding");}
        }
        using(var uniform=new Mat(1000,1200,MatType.CV_8UC3,new Scalar(180,180,180)))
        {
            Point2f[] q=[new(130,100),new(600,100),new(600,900),new(130,900)];
            Check(!DocumentExtentGuard.Evaluate(uniform,q).ContinuesOutside,"Similar blank background alone does not claim another printed page");
        }
        foreach(var tone in new[]{0,128,210})
        {
            using var uniform=new Mat(600,800,MatType.CV_8UC3,new Scalar(tone,tone,tone));
            Check(ScanExperiment.Analyze(uniform).Recommended is null,$"Inset retry does not invent a document in uniform tone {tone}");
        }
        Point2f[] curved=[new(3,40),new(530,30),new(550,760),new(40,780)];
        var bounds=DocumentExtentGuard.ConservativeBounds(curved,new Size(600,800));
        Check(bounds[0].X==0&&curved.All(p=>Cv2.PointPolygonTest(bounds,p,false)>=0)&&bounds.All(p=>p.X>=0&&p.Y>=0&&p.X<600&&p.Y<800),
            "Conservative retry bounds include every candidate corner plus available source margin");
        try {DocumentExtentGuard.ConservativeBounds([new(-1,40),curved[1],curved[2],curved[3]],new Size(600,800));throw new InvalidOperationException("Invalid candidate silently clamped");}
        catch(ArgumentException) {checks.Add("Conservative bounds reject out-of-frame predictions instead of repairing them");}
        using(var tiny=new Mat(50,60,MatType.CV_8UC3,new Scalar(180,180,180)))
        {
            Check(!DocumentExtentGuard.Evaluate(tiny,[new(10,10),new(25,10),new(25,40),new(10,40)]).ContinuesOutside,
                "Unresolvable tiny candidates skip row analysis without invalid image regions");
        }
        using(var source=new Mat(32,40,MatType.CV_8UC3))
        {
            Cv2.Randu(source,new Scalar(0,0,0),new Scalar(255,255,255));
            Point2f[] full=[new(0,0),new(39,0),new(39,31),new(0,31)];
            using var result=ScanExperiment.Correct(source,full,ScanPreset.OriginalColor);
            Check(result.Size()==source.Size()&&Cv2.Norm(source,result,NormTypes.INF)==0,"Full-frame fallback preserves every source pixel before enhancement");
        }
        Directory.CreateDirectory(outputRoot);
        File.WriteAllText(Path.Combine(outputRoot,"challenge-checks.json"),JsonSerializer.Serialize(new {status="Passed",checks},new JsonSerializerOptions {WriteIndented=true}));
        return checks;
    }
}
