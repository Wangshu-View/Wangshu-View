using OpenCvSharp;

namespace Exhibit.Scanning.Experimental;

public sealed record ExtentEvidence(int Edge,int ValidStations,int ContinuingStations,int TextRows);
public sealed record ExtentCheck(bool ContinuesOutside,ExtentEvidence[] Edges);

/// <summary>Rejects a crop when similarly lit material continues well past one side.
/// A conservative safeguard, not page segmentation or a content-completeness proof.</summary>
public static class DocumentExtentGuard
{
    public static ExtentCheck Evaluate(Mat source,Point2f[] corners,CancellationToken ct=default)
    {
        ct.ThrowIfCancellationRequested();
        if(source.Empty()||source.Type()!=MatType.CV_8UC3||source.Total()>40_000_000||
            corners.Length!=4||corners.Any(p=>!float.IsFinite(p.X)||!float.IsFinite(p.Y)||
            p.X<0||p.Y<0||p.X>source.Width-1||p.Y>source.Height-1)||!Cv2.IsContourConvex(corners))
            throw new ArgumentException("Expected BGR8 and four finite convex in-image corners.");
        for(var i=0;i<4;i++)
        {
            var a=corners[i];var b=corners[(i+1)%4];var c=corners[(i+2)%4];
            if((double)(b.X-a.X)*(c.Y-b.Y)-(double)(b.Y-a.Y)*(c.X-b.X)<=1)
                throw new ArgumentException("Clockwise non-degenerate corners required.");
        }
        var scale=Math.Min(1,1000.0/Math.Max(source.Width,source.Height));
        using var small=new Mat(); using var smooth=new Mat();
        using var gray=new Mat();
        Cv2.Resize(source,small,new Size(Math.Max(2,(int)Math.Round(source.Width*scale)),Math.Max(2,(int)Math.Round(source.Height*scale))),0,0,InterpolationFlags.Area);
        Cv2.GaussianBlur(small,smooth,new Size(9,9),2);
        Cv2.CvtColor(small,gray,ColorConversionCodes.BGR2GRAY);
        var sx=smooth.Width/(double)source.Width; var sy=smooth.Height/(double)source.Height;
        var q=corners.Select(p=>new Point2f((float)((p.X+0.5)*sx-0.5),(float)((p.Y+0.5)*sy-0.5))).ToArray();
        var shortest=Enumerable.Range(0,4).Min(i=>q[i].DistanceTo(q[(i+1)%4]));
        if(shortest<64) return new(false,[]); // Insufficient resolution to resolve rows of text.
        var rows=TextRowsOutside(gray,q);
        var evidence=new List<ExtentEvidence>();
        for(var edge=0;edge<4;edge++)
        {
            ct.ThrowIfCancellationRequested();
            var a=q[edge]; var b=q[(edge+1)%4];var length=a.DistanceTo(b);
            var nx=-(b.Y-a.Y)/length;var ny=(b.X-a.X)/length;
            var valid=0;var continuing=0;
            for(var station=0;station<48;station++)
            {
                var t=0.10+0.80*station/47;
                var x=a.X+t*(b.X-a.X);var y=a.Y+t*(b.Y-a.Y);
                var inside=Sample(smooth,x+nx*shortest*0.04,y+ny*shortest*0.04);
                if(inside is null) continue;
                var luma=(inside.Value.Item0+inside.Value.Item1+inside.Value.Item2)/3.0;
                if(luma<100) continue;
                var allSimilar=true;var allInImage=true;
                foreach(var distance in new[]{0.03,0.07,0.12})
                {
                    var outside=Sample(smooth,x-nx*shortest*distance,y-ny*shortest*distance);
                    if(outside is null) {allInImage=false;break;}
                    var tolerance=Math.Max(12,luma*0.10);
                    if(Math.Abs(outside.Value.Item0-inside.Value.Item0)>tolerance||
                        Math.Abs(outside.Value.Item1-inside.Value.Item1)>tolerance||
                        Math.Abs(outside.Value.Item2-inside.Value.Item2)>tolerance) allSimilar=false;
                }
                if(!allInImage) continue;
                valid++;
                if(allSimilar) continuing++;
            }
            evidence.Add(new(edge,valid,continuing,rows[edge]));
        }
        return new(evidence.Any(e=>e.ContinuingStations>=16&&e.TextRows>=8),evidence.ToArray());
    }

    // Used when the retry found a document but four straight edges could not be
    // verified. Keep the enclosing rectangle and 1% margin, sacrificing desk
    // removal/straightening rather than shaving off a curved page or cover.
    public static Point2f[] ConservativeBounds(Point2f[] corners,Size sourceSize)
    {
        if(sourceSize.Width<2||sourceSize.Height<2||(long)sourceSize.Width*sourceSize.Height>40_000_000||corners.Length!=4||
            corners.Any(p=>!float.IsFinite(p.X)||!float.IsFinite(p.Y)||p.X<0||p.Y<0||p.X>sourceSize.Width-1||p.Y>sourceSize.Height-1))
            throw new ArgumentException("An already valid in-frame candidate is required; predictions are never clamped.");
        var margin=Math.Max(2,Enumerable.Range(0,4).Min(i=>corners[i].DistanceTo(corners[(i+1)%4]))*0.01);
        // These bounds are an explicit intersection of an expanded ROI with the
        // available source raster, not a repair of an out-of-frame prediction.
        var left=(float)Math.Max(0,Math.Floor(corners.Min(p=>p.X)-margin));
        var top=(float)Math.Max(0,Math.Floor(corners.Min(p=>p.Y)-margin));
        var right=(float)Math.Min(sourceSize.Width-1,Math.Ceiling(corners.Max(p=>p.X)+margin));
        var bottom=(float)Math.Min(sourceSize.Height-1,Math.Ceiling(corners.Max(p=>p.Y)+margin));
        return [new(left,top),new(right,top),new(right,bottom),new(left,bottom)];
    }

    private static int[] TextRowsOutside(Mat gray,Point2f[] q)
    {
        var width=(int)Math.Round((q[0].DistanceTo(q[1])+q[2].DistanceTo(q[3]))/2);
        var height=(int)Math.Round((q[0].DistanceTo(q[3])+q[1].DistanceTo(q[2]))/2);
        var shortest=Math.Min(width,height); var padding=(int)Math.Ceiling(shortest*0.3);
        using var map=Cv2.GetPerspectiveTransform(q,new[]{new Point2f(padding,padding),new Point2f(padding+width,padding),new Point2f(padding+width,padding+height),new Point2f(padding,padding+height)});
        using var rectified=new Mat();using var hat=new Mat();using var mask=new Mat();using var joined=new Mat();
        Cv2.WarpPerspective(gray,rectified,map,new Size(width+padding*2+1,height+padding*2+1),InterpolationFlags.Linear,BorderTypes.Constant,Scalar.White);
        using var backgroundKernel=Cv2.GetStructuringElement(MorphShapes.Rect,new Size(15,15));
        using var rowKernel=Cv2.GetStructuringElement(MorphShapes.Rect,new Size(Math.Max(3,(int)(shortest*0.04)),1));
        Cv2.MorphologyEx(rectified,hat,MorphTypes.BlackHat,backgroundKernel);
        Cv2.Threshold(hat,mask,25,255,ThresholdTypes.Binary);
        Cv2.MorphologyEx(mask,joined,MorphTypes.Close,rowKernel);
        var gap=Math.Max(2,(int)(shortest*0.03));var band=Math.Max(3,(int)(shortest*0.24));
        var areas=new[]{new Rect(padding,padding-gap-band,width,band),new Rect(padding+width+gap,padding,band,height),
            new Rect(padding,padding+height+gap,width,band),new Rect(padding-gap-band,padding,band,height)};
        return areas.Select(area=>
        {
            using var roi=new Mat(joined,area);
            Cv2.FindContours(roi,out Point[][] contours,out _,RetrievalModes.External,ContourApproximationModes.ApproxSimple);
            var boxes=contours.Select(Cv2.BoundingRect).Where(r=>r.Width>=shortest*0.06&&r.Height>=2&&r.Height<=shortest*0.035&&r.Width>=r.Height*2.3).OrderBy(r=>r.Y).ToArray();
            var count=0;var previous=-1000;
            foreach(var box in boxes) if(box.Y-previous>=shortest*0.02) {count++;previous=box.Y;}
            return count;
        }).ToArray();
    }

    private static Vec3b? Sample(Mat image,double x,double y)
    {
        if(x<0||y<0||x>image.Width-1||y>image.Height-1) return null;
        return image.At<Vec3b>((int)Math.Round(y),(int)Math.Round(x));
    }
}
