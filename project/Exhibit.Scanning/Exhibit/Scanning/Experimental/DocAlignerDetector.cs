using Microsoft.ML.OnnxRuntime;
using OpenCvSharp;
using System.Security.Cryptography;

namespace Exhibit.Scanning.Experimental;

/// <summary>Local CPU inference. Missing/unloadable backend falls back to traditional detection.
/// Uncertain model results are explicit; the caller may try the traditional detector.</summary>
internal static class DocAlignerDetector
{
    private static readonly object Gate = new();
    private static InferenceSession? _session;
    private static bool _attempted;
    private static InferenceSession? Session()
    {
        if(_attempted) return _session;
        _attempted=true;
        var path=Path.Combine(AppContext.BaseDirectory,"Models","lcnet100_h_e_bifpn_256_fp32.onnx");
        try
        {
            if(!File.Exists(path)) return null;
            if(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)))!="F4117B786E3A18470F3865C93F3C2BD69D9B998EDD60F385574A5C665E79594E") return null;
            using var options=new SessionOptions {IntraOpNumThreads=1,InterOpNumThreads=1};
            _session=new InferenceSession(path,options);
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or OnnxRuntimeException or DllNotFoundException or TypeInitializationException or BadImageFormatException) { _session=null; }
        return _session;
    }

    internal static Analysis? TryAnalyze(Mat source,CancellationToken ct,Action<string>? progress=null)
    {
        lock(Gate)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Invoke("detect-model-load");
            var session=Session(); if(session is null) return null;
            progress?.Invoke("detect-model-preprocess");
            var decoded=Predict(session,DocAlignerDecoder.Preprocess(source),source.Size(),ct,progress);
            var quad=Quad(decoded.Corners,source);
            var inset=false;
            if(quad is null)
            {
                // One extra inference only when direct prediction fails. Retain the
                // fixed model and CPU session; never lower the heatmap threshold.
                progress?.Invoke("detect-model-preprocess-inset");
                decoded=Predict(session,DocAlignerDecoder.PreprocessInset(source),source.Size(),ct,progress);
                quad=Quad(decoded.Corners.Select(p=>DocAlignerDecoder.FromInset(p,source.Size())).ToArray(),source);
                inset=true;
            }
            if(quad is null) return new(null,[],"NoReliableModelCorners","docaligner-lcnet100-v2");
            progress?.Invoke("detect-refine");
            var refinement=PaperEdgeRefiner.Refine(source,quad,ct);
            var extent=DocumentExtentGuard.Evaluate(source,refinement.Corners,ct);
            if(extent.ContinuesOutside)
            {
                // Detected material/rows beyond the candidate may be the other
                // page of a book. Enhance the entire frame instead of losing it.
                var full=new[]{new Point2f(0,0),new Point2f(source.Width-1,0),new Point2f(source.Width-1,source.Height-1),new Point2f(0,source.Height-1)};
                var uncropped=new Candidate(full,decoded.Peaks.Min());
                return new(uncropped,[uncropped],"PossibleDocumentContinuation: full frame retained","docaligner-lcnet100-uncropped-v2");
            }
            if(inset&&!refinement.Applied)
            {
                var conservative=new Candidate(DocumentExtentGuard.ConservativeBounds(quad,source.Size()),decoded.Peaks.Min());
                return new(conservative,[conservative],"StraightEdgesUncertain: enclosing region retained","docaligner-lcnet100-inset-bounds-v2");
            }
            var candidate=new Candidate(refinement.Corners,decoded.Peaks.Min());
            var backend=$"docaligner-lcnet100-{(inset?"inset-":"")}{(refinement.Applied?"paperedges":"coarse")}-v2";
            return new(candidate,[candidate],refinement.Applied?null:refinement.Reason,backend);
        }
    }

    private static Point2f[]? Quad(Point2f[] corners,Mat source)
    {
        if(corners.Length!=4||corners.Any(p=>!float.IsFinite(p.X)||!float.IsFinite(p.Y)||p.X<0||p.Y<0||p.X>source.Width-1||p.Y>source.Height-1)) return null;
        var center=new Point2f(corners.Average(p=>p.X),corners.Average(p=>p.Y));
        var sorted=corners.OrderBy(p=>Math.Atan2(p.Y-center.Y,p.X-center.X)).ToArray();
        var start=Array.FindIndex(sorted,p=>p==sorted.MinBy(v=>v.X+v.Y));
        var quad=Enumerable.Range(0,4).Select(i=>sorted[(start+i)%4]).ToArray();
        if(!Cv2.IsContourConvex(quad)||Math.Abs(Cv2.ContourArea(quad))<source.Total()*0.05||
            Enumerable.Range(0,4).Any(i=>quad[i].DistanceTo(quad[(i+1)%4])<8)) return null;
        return quad;
    }

    private static DecodedHeatmaps Predict(InferenceSession session,float[] tensor,Size size,CancellationToken ct,Action<string>? progress)
    {
        ct.ThrowIfCancellationRequested();
        using var input=OrtValue.CreateTensorValueFromMemory(tensor,[1,3,256,256]);
        using var run=new RunOptions();
        using var cancel=ct.Register(()=>run.Terminate=true);
        IDisposableReadOnlyCollection<OrtValue> results;
        progress?.Invoke("detect-model-inference");
        try { results=session.Run(run,new[]{"img"},new[]{input},new[]{"heatmap"}); }
        catch(OnnxRuntimeException) when(ct.IsCancellationRequested) { throw new OperationCanceledException(ct); }
        using(results)
        {
            ct.ThrowIfCancellationRequested();
            var shape=results[0].GetTensorTypeAndShape().Shape;
            if(shape.Length!=4||shape[1]!=4) return new([],[]);
            progress?.Invoke("detect-heatmap");
            return DocAlignerDecoder.Decode(results[0].GetTensorDataAsSpan<float>().ToArray(),(int)shape[3],(int)shape[2],size);
        }
    }
}
