using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
namespace Exhibit.App.Capture;

/// <summary>One pending frame. Presentation yields to input, is paced at at most
/// 30fps and never waits for WPF's render thread to release the bitmap.</summary>
public sealed class CameraPresenter : IDisposable
{
    private readonly CameraService _camera;
    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _timer;
    private readonly object _sync = new();
    private CameraFrame? _pending;
    private int _scheduled;
    private bool _disposed, _enabled = true;
    public WriteableBitmap? Bitmap { get; private set; }
    public long BitmapSession { get; private set; }
    public long Presented { get; private set; }
    public long BusySkipped { get; private set; }
    public double UploadMilliseconds { get; private set; }
    public event Action<WriteableBitmap, bool>? Updated;
    public bool Enabled
    {
        get { lock(_sync)return _enabled; }
        set
        {
            _dispatcher.VerifyAccess();
            lock(_sync) { _enabled=value;if(!value){_pending?.Dispose();_pending=null;} }
            if(!value){_timer.Stop();Interlocked.Exchange(ref _scheduled,0);}
        }
    }
    public CameraPresenter(CameraService camera, Dispatcher dispatcher)
    {
        _camera=camera;_dispatcher=dispatcher;
        _timer=new DispatcherTimer(DispatcherPriority.Background,dispatcher){Interval=TimeSpan.FromSeconds(1.0/30)};
        _timer.Tick+=Tick;camera.FrameReady+=OnFrame;camera.ShouldCopyFrame=WantsFrame;
    }
    private bool WantsFrame(){lock(_sync)return !_disposed&&_enabled&&_pending is null;}
    private void OnFrame(CameraFrame frame)
    {
        lock(_sync)
        {
            if(!_enabled||_disposed)return;
            var old=_pending;_pending=frame.Retain();old?.Dispose();
        }
        if(_dispatcher.HasShutdownStarted||Interlocked.CompareExchange(ref _scheduled,1,0)!=0)return;
        _dispatcher.BeginInvoke(DispatcherPriority.Background,()=>
        {
            lock(_sync) { if(_disposed||!_enabled){Interlocked.Exchange(ref _scheduled,0);return;} }
            _timer.Start();
        });
    }
    private void Tick(object? sender,EventArgs e)
    {
        CameraFrame? frame;
        lock(_sync) { frame=_pending;_pending=null; }
        try
        {
            if(frame is null||frame.Session!=_camera.Session||!Enabled||_disposed)return;
            if(System.Diagnostics.Stopwatch.GetElapsedTime(frame.Timestamp).TotalMilliseconds>500){BusySkipped++;return;}
            var changed=Bitmap is null||Bitmap.PixelWidth!=frame.Width||Bitmap.PixelHeight!=frame.Height;
            // Camera frames are opaque; the fourth byte is ignored by WinRT too.
            // Bgr32 avoids interpreting an undefined alpha byte as transparency.
            if(changed)Bitmap=new WriteableBitmap(frame.Width,frame.Height,96,96,PixelFormats.Bgr32,null);
            var start=System.Diagnostics.Stopwatch.GetTimestamp();
            if(!Bitmap!.TryLock(new Duration(TimeSpan.Zero))){BusySkipped++;return;}
            try
            {
                if(Bitmap.BackBufferStride==frame.Stride)Marshal.Copy(frame.Data,0,Bitmap.BackBuffer,frame.Length);
                else for(var row=0;row<frame.Height;row++)Marshal.Copy(frame.Data,row*frame.Stride,Bitmap.BackBuffer+row*Bitmap.BackBufferStride,frame.Stride);
                Bitmap.AddDirtyRect(new Int32Rect(0,0,frame.Width,frame.Height));
            }
            finally{Bitmap.Unlock();}
            UploadMilliseconds+=System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            BitmapSession=frame.Session;Presented++;Updated?.Invoke(Bitmap,changed);
        }
        finally{frame?.Dispose();}
    }
    public void Dispose()
    {
        _dispatcher.VerifyAccess();
        lock(_sync){_disposed=true;_pending?.Dispose();_pending=null;}
        _timer.Stop();_timer.Tick-=Tick;_camera.FrameReady-=OnFrame;_camera.ShouldCopyFrame=null;Bitmap=null;
    }
    public void Clear()
    {
        Enabled=false;Bitmap=null;BitmapSession=0;
    }
}
