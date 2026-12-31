using System.Runtime.InteropServices;
using OpenCvSharp;

namespace Exhibit.Scanning.Experimental;

public sealed record EdgeEvidence(int Edge, int Stations, int StrongSamples, int Inliers,
    double Coverage, double MedianContrast, string Reason, double[]? InwardLine);
public sealed record RefinementResult(Point2f[] Corners, bool Applied, string Reason,
    EdgeEvidence[] Edges, double SafetyMarginPixels);

/// <summary>Experimental, model-guided refinement for light paper on a darker support.
/// Does not infer hidden text or guarantee content preservation on arbitrary material.</summary>
public static class PaperEdgeRefiner
{
    private sealed record Sample(Point2f Point, double Along, double Contrast);
    private readonly record struct Line(double Nx, double Ny, double C)
    {
        public double At(Point2f p) => Nx * p.X + Ny * p.Y + C;
    }

    public static RefinementResult Refine(Mat source, Point2f[] coarse, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (source.Empty() || source.Type() != MatType.CV_8UC3 || source.Total() > 40_000_000)
            throw new ArgumentException("Expected BGR8 image within 40MP budget.", nameof(source));
        if (coarse.Length != 4 || coarse.Any(p => !float.IsFinite(p.X) || !float.IsFinite(p.Y) ||
            p.X < 0 || p.Y < 0 || p.X > source.Width - 1 || p.Y > source.Height - 1) || !Cv2.IsContourConvex(coarse))
            throw new ArgumentException("Four finite, convex, in-image clockwise points required.", nameof(coarse));
        for (var i = 0; i < 4; i++)
        {
            var a = coarse[i]; var b = coarse[(i + 1) % 4]; var c = coarse[(i + 2) % 4];
            if ((b.X-a.X)*(c.Y-b.Y)-(b.Y-a.Y)*(c.X-b.X) <= 1 || Distance(a,b) < 8)
                throw new ArgumentException("Clockwise non-degenerate corners required.", nameof(coarse));
        }
        var evidence = new List<EdgeEvidence>();
        RefinementResult Keep(string why) => new(coarse.ToArray(), false, why, evidence.ToArray(), 0);
        var scale = Math.Min(1.0, 1600.0 / Math.Max(source.Width, source.Height));
        using var resized = new Mat(); using var gray = new Mat(); using var floating = new Mat();
        Cv2.Resize(source, resized, new Size(Math.Max(2,(int)Math.Round(source.Width*scale)), Math.Max(2,(int)Math.Round(source.Height*scale))),0,0,InterpolationFlags.Area);
        Cv2.CvtColor(resized,gray,ColorConversionCodes.BGR2GRAY);
        Cv2.GaussianBlur(gray,gray,new Size(5,5),1.0);
        gray.ConvertTo(floating,MatType.CV_32FC1);
        var width=floating.Width; var height=floating.Height;
        var pixels=new float[width*height]; Marshal.Copy(floating.Data,pixels,0,pixels.Length);
        var sx=width/(double)source.Width; var sy=height/(double)source.Height;
        var q=coarse.Select(p => new Point2f((float)((p.X+0.5)*sx-0.5),(float)((p.Y+0.5)*sy-0.5))).ToArray();
        var shortest=Enumerable.Range(0,4).Min(i=>Distance(q[i],q[(i+1)%4]));
        var radius=Math.Clamp(shortest*0.18,12,180);
        var plateau=Math.Clamp(shortest*0.009,3,10);
        var tolerance=Math.Clamp(shortest*0.006,2,5);
        var lines=new List<Line>();
        const int stations=80;
        for(var edge=0;edge<4;edge++)
        {
            ct.ThrowIfCancellationRequested();
            var a=q[edge]; var b=q[(edge+1)%4]; var length=Distance(a,b);
            var nx=-(b.Y-a.Y)/length; var ny=(b.X-a.X)/length;
            var samples=new List<Sample>();
            for(var station=0;station<stations;station++)
            {
                var t=0.06+0.88*station/(stations-1);
                var px=a.X+t*(b.X-a.X); var py=a.Y+t*(b.Y-a.Y);
                var best=double.NegativeInfinity; Sample? selected=null;
                for(var offset=-(int)radius;offset<=radius;offset++)
                {
                    var x=px+nx*offset; var y=py+ny*offset;
                    var inside=Plateau(pixels,width,height,x,y,nx,ny,plateau);
                    var outside=Plateau(pixels,width,height,x,y,-nx,-ny,plateau);
                    if(!double.IsFinite(inside) || !double.IsFinite(outside) || inside<65 || outside>inside*0.83) continue;
                    var contrast=inside-outside;
                    if(contrast<16) continue;
                    // Sustained bright-to-dark boundary, rather than a single ink stroke.
                    var score=contrast-Math.Abs(offset)*0.025;
                    if(score>best)
                    { best=score; selected=new(new Point2f((float)x,(float)y),t,contrast); }
                }
                if(selected is not null) samples.Add(selected);
            }
            var fit=Fit(samples,nx,ny,tolerance,ct);
            if(fit is null)
            {
                evidence.Add(new(edge,stations,samples.Count,0,0,0,"NoConsistentLine",null));
                // Continue collecting evidence for all sides before deciding.
                lines.Add(new(double.NaN,double.NaN,double.NaN)); continue;
            }
            var line=fit.Value;
            var inliers=samples.Where(s=>Math.Abs(line.At(s.Point))<=tolerance).ToArray();
            var coverage=inliers.Length==0?0:inliers.Max(s=>s.Along)-inliers.Min(s=>s.Along);
            var contrastMedian=inliers.Length==0?0:inliers.Select(s=>s.Contrast).Order().ElementAt(inliers.Length/2);
            var reliable=inliers.Length>=stations*0.55 && coverage>=0.65 && contrastMedian>=20;
            evidence.Add(new(edge,stations,samples.Count,inliers.Length,coverage,contrastMedian,
                reliable?"Supported":"InsufficientSupport",[line.Nx,line.Ny,line.C]));
            lines.Add(reliable?line:new(double.NaN,double.NaN,double.NaN));
        }
        if(lines.Any(l=>!double.IsFinite(l.C))) return Keep("SomeEdgesUncertain: preserve model quad");

        var raw=Intersect(lines);
        if(raw is null || !Cv2.IsContourConvex(raw)) return Keep("InvalidIntersections");
        if(raw.Zip(q).Any(p=>Distance(p.First,p.Second)>shortest*0.25)) return Keep("CorrectionTooLarge");
        var ratio=Math.Abs(Cv2.ContourArea(raw))/Math.Abs(Cv2.ContourArea(q));
        if(ratio is <0.65 or >1.5) return Keep("AreaChangeTooLarge");

        // Inward line values are positive; increasing C moves the border OUTWARD.
        // Leave ~0.8% of the short edge outside the fitted paper, never erode it.
        var margin=Math.Max(2,shortest*0.008);
        var expanded=Intersect(lines.Select(l=>l with { C=l.C+margin }).ToArray());
        if(expanded is null) return Keep("InvalidSafetyMargin");
        var output=expanded.Select(p=>new Point2f((float)((p.X+0.5)/sx-0.5),(float)((p.Y+0.5)/sy-0.5))).ToArray();
        if(output.Any(p=>p.X<0||p.Y<0||p.X>source.Width-1||p.Y>source.Height-1)) return Keep("SafetyMarginOutsideImage");
        // Numeric protection: the padded quad must contain all fitted paper corners.
        if(raw.Any(p=>Cv2.PointPolygonTest(expanded,p,false)<0)) return Keep("SafetyContainmentFailed");
        ct.ThrowIfCancellationRequested();
        return new(output,true,"FourSupportedPaperEdgesWithOutwardMargin",evidence.ToArray(),margin/Math.Min(sx,sy));
    }

    private static Line? Fit(List<Sample> samples,double nx,double ny,double tolerance,CancellationToken ct)
    {
        if(samples.Count<20) return null;
        Line? best=null; var bestScore=0.0;
        for(var i=0;i<samples.Count;i++)
        {
            if(i%8==0) ct.ThrowIfCancellationRequested();
            for(var j=i+1;j<samples.Count;j++)
            {
                if(samples[j].Along-samples[i].Along<0.25) continue;
                var a=samples[i].Point; var b=samples[j].Point; var length=Distance(a,b);
                if(length<1) continue;
                var lx=-(b.Y-a.Y)/length; var ly=(b.X-a.X)/length;
                var agreement=lx*nx+ly*ny;
                if(agreement<Math.Cos(18*Math.PI/180)) continue;
                var candidate=new Line(lx,ly,-lx*a.X-ly*a.Y);
                var count=0; var contrast=0.0;
                foreach(var sample in samples) if(Math.Abs(candidate.At(sample.Point))<=tolerance) { count++; contrast+=sample.Contrast; }
                var score=count+contrast*0.0001;
                if(score>bestScore) { bestScore=score; best=candidate; }
            }
        }
        if(best is null) return null;
        var inliers=samples.Where(s=>Math.Abs(best.Value.At(s.Point))<=tolerance).Select(s=>s.Point).ToArray();
        if(inliers.Length<10) return null;
        var robust=Cv2.FitLine(inliers,DistanceTypes.Huber,0,0.01,0.01);
        var rx=-robust.Vy; var ry=robust.Vx;
        if(rx*nx+ry*ny<0) { rx=-rx; ry=-ry; }
        if(rx*nx+ry*ny<Math.Cos(18*Math.PI/180)) return null;
        return new(rx,ry,-rx*robust.X1-ry*robust.Y1);
    }

    private static Point2f[]? Intersect(IReadOnlyList<Line> lines)
    {
        var points=new Point2f[4];
        for(var i=0;i<4;i++)
        {
            var a=lines[(i+3)%4]; var b=lines[i]; var det=a.Nx*b.Ny-b.Nx*a.Ny;
            if(!double.IsFinite(det)||Math.Abs(det)<0.2) return null;
            points[i]=new((float)((a.Ny*b.C-b.Ny*a.C)/det),(float)((b.Nx*a.C-a.Nx*b.C)/det));
        }
        return points;
    }

    private static double Plateau(float[] pixels,int width,int height,double x,double y,double nx,double ny,double distance)
    {
        var sum=0.0;
        for(var sample=0;sample<3;sample++)
        {
            var multiplier=0.65+0.35*sample;
            var px=x+nx*distance*multiplier; var py=y+ny*distance*multiplier;
            if(px<0||py<0||px>=width-1||py>=height-1) return double.NaN;
            var ix=(int)px; var iy=(int)py; var fx=px-ix; var fy=py-iy;
            sum+=(1-fy)*((1-fx)*pixels[iy*width+ix]+fx*pixels[iy*width+ix+1])+
                fy*((1-fx)*pixels[(iy+1)*width+ix]+fx*pixels[(iy+1)*width+ix+1]);
        }
        return sum/3;
    }
    private static double Distance(Point2f a,Point2f b)=>Math.Sqrt((double)(a.X-b.X)*(a.X-b.X)+(double)(a.Y-b.Y)*(a.Y-b.Y));
}
