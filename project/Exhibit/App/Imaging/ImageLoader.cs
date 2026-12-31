using System.IO;
using System.Windows.Media.Imaging;
using System.Windows;
using System.Windows.Media;

namespace Exhibit.App.Imaging;

public static class ImageLoader
{
    internal static int ActiveLoads, PeakLoads, CompletedLoads;
    private sealed class LoadActivity : IDisposable
    {
        public LoadActivity() { var active=Interlocked.Increment(ref ActiveLoads);int old;do{old=PeakLoads;if(active<=old)break;}while(Interlocked.CompareExchange(ref PeakLoads,active,old)!=old); }
        public void Dispose(){Interlocked.Decrement(ref ActiveLoads);Interlocked.Increment(ref CompletedLoads);}
    }
    public static (int Width, int Height, BitmapSource Thumbnail) LoadThumbnail(string path, int maxEdge = 192)
    {
        using var stream = File.OpenRead(path);
        var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
        var width = decoder.Frames[0].PixelWidth; var height = decoder.Frames[0].PixelHeight;
        if((long)width*height>40_000_000)throw new NotSupportedException("图片超过4000万像素预算，未自动降低画质。");
        stream.Position = 0;
        var bitmap = new BitmapImage(); bitmap.BeginInit(); bitmap.CacheOption = BitmapCacheOption.OnLoad;
        if(width>=height)bitmap.DecodePixelWidth=Math.Min(width,maxEdge);else bitmap.DecodePixelHeight=Math.Min(height,maxEdge); bitmap.StreamSource = stream; bitmap.EndInit(); bitmap.Freeze();
        return (width, height, bitmap);
    }
    public static BitmapSource CreateThumbnail(BitmapSource image)
    {
        var ratio = Math.Min(192.0 / image.PixelWidth, 192.0 / image.PixelHeight);
        var width = Math.Max(1, (int)(image.PixelWidth * ratio));
        var height = Math.Max(1, (int)(image.PixelHeight * ratio));
        var drawing = new DrawingVisual();
        using (var dc = drawing.RenderOpen()) dc.DrawImage(image, new Rect(0, 0, width, height));
        var thumbnail = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        thumbnail.Render(drawing);
        thumbnail.Freeze();
        return thumbnail;
    }
    // Bound peak decode memory; never silently downsample a document.
    public static BitmapSource Load(string path)
    {
        using var activity=new LoadActivity();
        using var stream = File.OpenRead(path);
        var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.None);
        var frame = decoder.Frames[0];
        if ((long)frame.PixelWidth * frame.PixelHeight > 40_000_000)
            throw new NotSupportedException("当前原型支持不超过4000万像素的图片，未自动降低画质。");
        stream.Position = 0;
        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.CreateOptions = BitmapCreateOptions.PreservePixelFormat;
        bitmap.StreamSource = stream;
        bitmap.EndInit();
        bitmap.Freeze();
        return bitmap;
    }
}
