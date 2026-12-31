using OpenCvSharp;
namespace Exhibit.Scanning.Experimental;

public sealed record DecodedHeatmaps(Point2f[] Corners,float[] Peaks);
public static class DocAlignerDecoder
{
    public static float[] Preprocess(Mat source)
    {
        if(source.Empty()||source.Type()!=MatType.CV_8UC3||source.Total()>40_000_000) throw new ArgumentException("Expected BGR8 within 40MP");
        using var resized=new Mat();Cv2.Resize(source,resized,new Size(256,256),0,0,InterpolationFlags.Linear);
        return Channels(resized);
    }
    // Bounded retry input: shrink within the 256px inference image, adding context.
    // No full-resolution padding allocation, even for a 40MP source.
    public static float[] PreprocessInset(Mat source)
    {
        if(source.Empty()||source.Type()!=MatType.CV_8UC3||source.Total()>40_000_000) throw new ArgumentException("Expected BGR8 within 40MP");
        using var padded=new Mat();using var mapX=new Mat(256,256,MatType.CV_32FC1);using var mapY=new Mat(256,256,MatType.CV_32FC1);
        var left=(int)(source.Width*0.15);var top=(int)(source.Height*0.15);
        for(var y=0;y<256;y++) for(var x=0;x<256;x++)
        {
            mapX.Set(y,x,(float)((x+0.5)*(source.Width+2.0*left)/256-0.5-left));
            mapY.Set(y,x,(float)((y+0.5)*(source.Height+2.0*top)/256-0.5-top));
        }
        Cv2.Remap(source,padded,mapX,mapY,InterpolationFlags.Linear,BorderTypes.Constant,new Scalar(30,30,30));
        return Channels(padded);
    }
    public static Point2f FromInset(Point2f p,Size sourceSize)
    {
        if(sourceSize.Width<2||sourceSize.Height<2||(long)sourceSize.Width*sourceSize.Height>40_000_000||!float.IsFinite(p.X)||!float.IsFinite(p.Y))
            throw new ArgumentException("Finite point and source size within 40MP required.");
        return new(
        (float)((p.X+0.5)*(sourceSize.Width+2.0*(int)(sourceSize.Width*0.15))/sourceSize.Width-(int)(sourceSize.Width*0.15)-0.5),
        (float)((p.Y+0.5)*(sourceSize.Height+2.0*(int)(sourceSize.Height*0.15))/sourceSize.Height-(int)(sourceSize.Height*0.15)-0.5));
    }
    private static float[] Channels(Mat resized)
    {
        var values=new float[3*256*256];
        for(var y=0;y<256;y++) for(var x=0;x<256;x++)
        {
            var p=resized.At<Vec3b>(y,x);var i=y*256+x;
            values[i]=p.Item0/255f; values[65536+i]=p.Item1/255f; values[131072+i]=p.Item2/255f;
        }
        return values;
    }
    // Pinned upstream: resize, suppress <0.3, uint8 truncation, Otsu, largest contour centroid.
    public static DecodedHeatmaps Decode(float[] values,int heatmapWidth,int heatmapHeight,Size originalSize)
    {
        if(heatmapWidth<1||heatmapHeight<1||values.Length!=4L*heatmapWidth*heatmapHeight||originalSize.Width<2||originalSize.Height<2||(long)originalSize.Width*originalSize.Height>40_000_000)
            throw new ArgumentException("Invalid heatmap dimensions");
        var corners=new List<Point2f>();var peaks=new float[4];
        for(var channel=0;channel<4;channel++)
        {
            using var map=new Mat(heatmapHeight,heatmapWidth,MatType.CV_32FC1);
            var peak=0f;
            for(var y=0;y<heatmapHeight;y++) for(var x=0;x<heatmapWidth;x++)
            {
                var v=values[channel*heatmapWidth*heatmapHeight+y*heatmapWidth+x];
                if(!float.IsFinite(v)||v<0||v>1) return new([],peaks);
                map.Set(y,x,v);peak=Math.Max(peak,v);
            }
            peaks[channel]=peak;
            using var full=new Mat();using var quantized=new Mat(originalSize,MatType.CV_8UC1);using var mask=new Mat();
            Cv2.Resize(map,full,originalSize,0,0,InterpolationFlags.Linear);
            var width=originalSize.Width;var height=originalSize.Height;
            var inputRow=new float[width];var outputRow=new byte[width];
            for(var y=0;y<height;y++)
            {
                System.Runtime.InteropServices.Marshal.Copy(full.Ptr(y),inputRow,0,width);
                for(var x=0;x<width;x++) outputRow[x]=inputRow[x]<0.3f?(byte)0:(byte)(inputRow[x]*255f);
                System.Runtime.InteropServices.Marshal.Copy(outputRow,0,quantized.Ptr(y),width);
            }
            Cv2.Threshold(quantized,mask,0,255,ThresholdTypes.Otsu|ThresholdTypes.Binary);
            Cv2.FindContours(mask,out Point[][] contours,out _,RetrievalModes.External,ContourApproximationModes.ApproxSimple);
            var valid=contours.Where(c=>c.Length>=3&&Math.Abs(Cv2.ContourArea(c))>0).ToArray();
            if(valid.Length==0) continue;
            var max=valid.Max(c=>Math.Abs(Cv2.ContourArea(c)));
            var best=valid.Where(c=>Math.Abs(Cv2.ContourArea(c))==max).ToArray();
            if(best.Length!=1) continue;
            var m=Cv2.Moments(best[0]);corners.Add(new((float)(m.M10/(m.M00+1e-5)),(float)(m.M01/(m.M00+1e-5))));
        }
        return new(corners.Count==4?corners.ToArray():[],peaks);
    }
}
