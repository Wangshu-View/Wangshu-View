using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.ML.OnnxRuntime;
using OpenCvSharp;

namespace Exhibit.Scanning.Experimental;

public sealed record PaperLightReport(bool Applied,string Status,string? Reason,double PrepareMs=0,double ModelLoadMs=0,double InferenceMs=0,double TransferMs=0,double TotalMs=0)
{
    public string Method => "docres-128-paper-light-v1";
}

/// <summary>Only transfers a smooth, bounded illumination field. Model RGB pixels
/// are never substituted for full-resolution writing or annotations.</summary>
public sealed class DocResPaperLight : IDisposable
{
    public const string ModelSha256="3550A6CB9AB5ABF1C96A41C245A7D5C64EF3D683934C289EAF054B8114CD1861";
    public static DocResPaperLight Shared {get;}=new(Path.Combine(AppContext.BaseDirectory,"Models","docres-128-fp32.onnx"));
    private const int Side=128,Plane=Side*Side;
    private readonly string _modelPath;
    private readonly SemaphoreSlim _gate=new(1,1);
    private readonly Timer _idleTimer;
    private readonly TimeSpan _idleTimeout;
    private InferenceSession? _session;
    private string? _failure;
    private volatile bool _disposed;

    public DocResPaperLight(string modelPath,TimeSpan? idleTimeout=null)
    {
        _modelPath=Path.GetFullPath(modelPath);_idleTimeout=idleTimeout??TimeSpan.FromSeconds(20);
        if(_idleTimeout<=TimeSpan.Zero)throw new ArgumentOutOfRangeException(nameof(idleTimeout));
        _idleTimer=new Timer(_=>EvictIdle(),null,Timeout.InfiniteTimeSpan,Timeout.InfiniteTimeSpan);
    }
    private void ArmIdle()
    {try{if(!_disposed)_idleTimer.Change(_idleTimeout,Timeout.InfiniteTimeSpan);}catch(ObjectDisposedException){} }
    private void EvictIdle()
    {
        if(_disposed)return;
        if(!_gate.Wait(0)){ArmIdle();return;}
        try{_session?.Dispose();_session=null;}finally{_gate.Release();}
    }
    private InferenceSession? Session(CancellationToken ct)
    {
        if(_session is not null||_failure is not null)return _session;
        ct.ThrowIfCancellationRequested();
        if(!File.Exists(_modelPath)){_failure="model-missing";return null;}
        using(var file=File.OpenRead(_modelPath))
            if(Convert.ToHexString(SHA256.HashData(file))!=ModelSha256){_failure="model-hash-mismatch";return null;}
        ct.ThrowIfCancellationRequested();
        using var options=new SessionOptions{IntraOpNumThreads=4,InterOpNumThreads=1,ExecutionMode=ExecutionMode.ORT_SEQUENTIAL,GraphOptimizationLevel=GraphOptimizationLevel.ORT_ENABLE_ALL,EnableCpuMemArena=false,EnableMemoryPattern=false};
        options.AddSessionConfigEntry("session.intra_op.allow_spinning","0");
        options.AddSessionConfigEntry("session.inter_op.allow_spinning","0");
        _session=new InferenceSession(_modelPath,options);
        if(!_session.InputMetadata.TryGetValue("image_and_prompt",out var input)||!input.Dimensions.SequenceEqual(new[]{1,6,Side,Side})||
           !_session.OutputMetadata.TryGetValue("restored",out var output)||!output.Dimensions.SequenceEqual(new[]{1,3,Side,Side}))
        { _session.Dispose();_session=null;_failure="model-shape-mismatch"; }
        return _session;
    }
    public PaperLightReport TryApply(Mat image,CancellationToken ct=default)
    {
        if(image.Empty()||image.Type()!=MatType.CV_8UC3)throw new ArgumentException("Oriented BGR8 image required.",nameof(image));
        var total=Stopwatch.StartNew();double prepareMs=0,loadMs=0,inferMs=0,transferMs=0;
        PaperLightReport Report(bool applied,string status,string? reason=null)=>new(applied,status,reason,prepareMs,loadMs,inferMs,transferMs,total.Elapsed.TotalMilliseconds);
        if(Math.Min(image.Width,image.Height)<32)return Report(false,"unreliable","input-too-small");
        _gate.Wait(ct);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed,this);
            _idleTimer.Change(Timeout.InfiniteTimeSpan,Timeout.InfiniteTimeSpan);
            var clock=Stopwatch.StartNew();var session=Session(ct);loadMs=clock.Elapsed.TotalMilliseconds;
            if(session is null)return Report(false,"fallback",_failure??"model-unavailable");
            ct.ThrowIfCancellationRequested();clock.Restart();
            var (tensor,modelImage)=Prepare(image,ct);prepareMs=clock.Elapsed.TotalMilliseconds;
            using var input=OrtValue.CreateTensorValueFromMemory(tensor,new long[]{1,6,Side,Side});
            using var run=new RunOptions();
            using var cancellation=ct.Register(()=>run.Terminate=true);
            clock.Restart();float[] prediction;
            try
            {
                using var results=session.Run(run,new[]{"image_and_prompt"},new[]{input},new[]{"restored"});
                if(!results[0].GetTensorTypeAndShape().Shape.SequenceEqual(new long[]{1,3,Side,Side}))return Report(false,"unreliable","output-shape-mismatch");
                prediction=results[0].GetTensorDataAsSpan<float>().ToArray();
            }
            catch(OnnxRuntimeException)when(ct.IsCancellationRequested){throw new OperationCanceledException(ct);}
            inferMs=clock.Elapsed.TotalMilliseconds;ct.ThrowIfCancellationRequested();
            if(!ValidPrediction(prediction))return Report(false,"unreliable","invalid-model-output");
            clock.Restart();var gain=BuildGain(image,modelImage,prediction,ct);
            if(gain is null)return Report(false,"unreliable","invalid-paper-surface");
            ApplyGain(image,gain.Value.Values,gain.Value.Size,ct);transferMs=clock.Elapsed.TotalMilliseconds;
            return Report(true,"applied");
        }
        catch(OperationCanceledException){throw;}
        catch(Exception error)when(error is IOException or UnauthorizedAccessException or OnnxRuntimeException or OpenCVException or DllNotFoundException or BadImageFormatException or TypeInitializationException or InvalidDataException)
        {
            _session?.Dispose();_session=null;_failure="model-unavailable";
            return Report(false,"fallback",error.GetType().Name+": "+error.Message);
        }
        finally{if(_session is not null)ArmIdle();_gate.Release();}
    }
    internal bool HasCachedSession=>Volatile.Read(ref _session) is not null;
    internal static (float[] Tensor,byte[] ModelImage) Prepare(Mat image,CancellationToken ct)
    {
        using var square=new Mat();Cv2.Resize(image,square,new Size(1024,1024),0,0,InterpolationFlags.Linear);
        var planes=Cv2.Split(square);var prompts=new Mat[3];
        try
        {
            using var kernel=Cv2.GetStructuringElement(MorphShapes.Rect,new Size(7,7));
            for(var channel=0;channel<3;channel++)
            {
                ct.ThrowIfCancellationRequested();using var dilated=new Mat();using var background=new Mat();using var difference=new Mat();
                Cv2.Dilate(planes[channel],dilated,kernel);Cv2.MedianBlur(dilated,background,21);Cv2.Absdiff(planes[channel],background,difference);Cv2.BitwiseNot(difference,difference);
                prompts[channel]=new Mat();Cv2.Normalize(difference,prompts[channel],0,255,NormTypes.MinMax,MatType.CV_8U);
            }
            using var merged=new Mat();using var promptFull=new Mat();using var promptSmall=new Mat();using var modelSmall=new Mat();
            Cv2.Merge(prompts,merged);
            // Preserve the two resize/8-bit rounding steps of the checked offline input.
            Cv2.Resize(merged,promptFull,image.Size(),0,0,InterpolationFlags.Linear);ct.ThrowIfCancellationRequested();
            Cv2.Resize(promptFull,promptSmall,new Size(Side,Side),0,0,InterpolationFlags.Linear);
            Cv2.Resize(image,modelSmall,new Size(Side,Side),0,0,InterpolationFlags.Linear);
            var original=new byte[Plane*3];var prompt=new byte[Plane*3];
            Marshal.Copy(modelSmall.Data,original,0,original.Length);Marshal.Copy(promptSmall.Data,prompt,0,prompt.Length);
            var tensor=new float[Plane*6];
            for(var i=0;i<Plane;i++)for(var c=0;c<3;c++){tensor[c*Plane+i]=original[i*3+c]/255f;tensor[(c+3)*Plane+i]=prompt[i*3+c]/255f;}
            return(tensor,original);
        }
        finally{foreach(var plane in planes)plane.Dispose();foreach(var prompt in prompts)prompt?.Dispose();}
    }
    internal static bool ValidPrediction(float[] prediction)
    {
        if(prediction.Length!=Plane*3)return false;
        var extreme=0;foreach(var value in prediction){if(!float.IsFinite(value))return false;if(value<-.25f||value>1.25f)extreme++;}
        return extreme<=prediction.Length/100;
    }
    internal static (float[] Values,Size Size)? BuildGain(Mat source,byte[] modelImage,float[] prediction,CancellationToken ct)
    {
        var ratio=new float[Plane*3];
        for(var i=0;i<Plane;i++)for(var c=0;c<3;c++)
        {var restored=Math.Clamp((int)(Math.Clamp(prediction[c*Plane+i],0,1)*255),0,255);ratio[i*3+c]=modelImage[i*3+c]/(float)Math.Max(restored,1);}
        using var appearance=new Mat(source.Size(),MatType.CV_8UC3);
        Reconstruct(source,appearance,ratio,ct);
        var scale=Math.Min(1,256d/Math.Max(source.Width,source.Height));
        var size=new Size(Math.Max(1,(int)Math.Round(source.Width*scale)),Math.Max(1,(int)Math.Round(source.Height*scale)));
        using var before=PaperLevel(source,size);using var after=PaperLevel(appearance,size);appearance.Dispose();
        var input=new float[size.Width*size.Height];var output=new float[input.Length];
        Marshal.Copy(before.Data,input,0,input.Length);Marshal.Copy(after.Data,output,0,output.Length);
        if(input.Average()<40||output.Average()<80)return null;
        for(var i=0;i<input.Length;i++)output[i]=(float)Math.Clamp(Math.Min(output[i],244)/Math.Max(input[i],80),.9,1.6);
        return(output,size);
    }
    private static Mat PaperLevel(Mat image,Size size)
    {
        using var small=new Mat();using var gray=new Mat();using var closed=new Mat();using var kernel=Cv2.GetStructuringElement(MorphShapes.Ellipse,new Size(9,9));
        var result=new Mat();
        try{Cv2.Resize(image,small,size,0,0,InterpolationFlags.Area);Cv2.CvtColor(small,gray,ColorConversionCodes.BGR2GRAY);Cv2.MorphologyEx(gray,closed,MorphTypes.Close,kernel);closed.ConvertTo(result,MatType.CV_32FC1);Cv2.GaussianBlur(result,result,new Size(0,0),2.5);return result;}
        catch{result.Dispose();throw;}
    }
    private static (int[] Low,int[] High,float[] Weight) Axis(int destination,int source)
    {
        var low=new int[destination];var high=new int[destination];var weight=new float[destination];
        for(var i=0;i<destination;i++){var coordinate=Math.Clamp((i+.5)*source/destination-.5,0,source-1);low[i]=(int)coordinate;high[i]=Math.Min(source-1,low[i]+1);weight[i]=(float)(coordinate-low[i]);}
        return(low,high,weight);
    }
    private static float Sample(float[] data,int width,int channels,int channel,int x0,int x1,float wx,int y0,int y1,float wy)
    {
        var a=data[(y0*width+x0)*channels+channel];var b=data[(y0*width+x1)*channels+channel];
        var c=data[(y1*width+x0)*channels+channel];var d=data[(y1*width+x1)*channels+channel];
        return(a+(b-a)*wx)*(1-wy)+(c+(d-c)*wx)*wy;
    }
    private static void Reconstruct(Mat source,Mat appearance,float[] ratio,CancellationToken ct)
    {
        var width=source.Width;var height=source.Height;
        var horizontal=Axis(width,Side);var vertical=Axis(height,Side);var row=new byte[width*3];
        for(var y=0;y<height;y++)
        {
            if(y%32==0)ct.ThrowIfCancellationRequested();Marshal.Copy(source.Ptr(y),row,0,row.Length);
            for(var x=0;x<width;x++)for(var c=0;c<3;c++)
            {var r=Sample(ratio,Side,3,c,horizontal.Low[x],horizontal.High[x],horizontal.Weight[x],vertical.Low[y],vertical.High[y],vertical.Weight[y]);row[x*3+c]=(byte)Math.Clamp((int)(row[x*3+c]/Math.Max(r,.00001f)),0,255);}
            Marshal.Copy(row,0,appearance.Ptr(y),row.Length);
        }
    }
    private static void ApplyGain(Mat source,float[] gain,Size size,CancellationToken ct)
    {
        var width=source.Width;var height=source.Height;
        var horizontal=Axis(width,size.Width);var vertical=Axis(height,size.Height);var row=new byte[width*3];
        for(var y=0;y<height;y++)
        {
            if(y%32==0)ct.ThrowIfCancellationRequested();Marshal.Copy(source.Ptr(y),row,0,row.Length);
            for(var x=0;x<width;x++)
            {
                var g=Sample(gain,size.Width,1,0,horizontal.Low[x],horizontal.High[x],horizontal.Weight[x],vertical.Low[y],vertical.High[y],vertical.Weight[y]);
                var offset=x*3;var maximum=Math.Max(row[offset],Math.Max(row[offset+1],row[offset+2]));g=Math.Min(g,250f/Math.Max((int)maximum,1));
                for(var c=0;c<3;c++)row[offset+c]=(byte)Math.Clamp((int)Math.Round(row[offset+c]*g),0,255);
            }
            Marshal.Copy(row,0,source.Ptr(y),row.Length);
        }
    }
    public void Dispose()
    {
        _disposed=true;_idleTimer.Dispose();_gate.Wait();
        try{_session?.Dispose();_session=null;}finally{_gate.Release();}
    }
}
