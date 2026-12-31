using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Exhibit.App.Startup;

internal static class StartupCardReview
{
    internal static void Show()
    {
        var card = new StartupCard { Margin = new Thickness(16), Cursor = Cursors.Hand };
        var window = new Window
        {
            Title = "望舒展台 · 启动动画预览（点击重播）",
            Content = card,
            Background = (Brush)Application.Current.FindResource("CanvasBackground"),
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            SizeToContent = SizeToContent.WidthAndHeight,
            ResizeMode = ResizeMode.NoResize
        };
        card.MouseLeftButtonUp += (_, _) => card.Play(keepLightTurning: true);
        window.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) window.Close();
            else if (e.Key == Key.Space) card.Play(keepLightTurning: true);
        };
        card.SetFrame(0);
        window.Show();
        card.Play(keepLightTurning: true);
    }

    internal static void Export(string directory)
    {
        Directory.CreateDirectory(directory);
        var card = new StartupCard();
        card.Measure(new Size(card.Width, card.Height));
        card.Arrange(new Rect(0, 0, card.Width, card.Height));
        card.UpdateLayout();

        card.SetFrame(StartupCard.AnimationMilliseconds);
        var final = new RenderTargetBitmap((int)card.Width * 2, (int)card.Height * 2, 192, 192, PixelFormats.Pbgra32);
        final.Render(card);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(final));
        using (var output = File.Create(Path.Combine(directory, "启动卡片.png"))) png.Save(output);

        var gif = new GifBitmapEncoder();
        var frameCount = (int)Math.Ceiling(StartupCard.AnimationMilliseconds / 33.333);
        for (var index = 0; index <= frameCount; index++)
        {
            card.SetFrame(index * 33.333);
            card.UpdateLayout();
            var frame = new RenderTargetBitmap((int)card.Width, (int)card.Height, 96, 96, PixelFormats.Pbgra32);
            var background = new DrawingVisual();
            using (var drawing = background.RenderOpen())
                drawing.DrawRectangle((Brush)Application.Current.FindResource("CanvasBackground"), null, new Rect(0, 0, card.Width, card.Height));
            frame.Render(background);
            frame.Render(card);
            gif.Frames.Add(BitmapFrame.Create(frame));
        }
        using var animation = new MemoryStream();
        gif.Save(animation);
        File.WriteAllBytes(Path.Combine(directory, "启动动画.gif"), ApplyGifTiming(animation.ToArray(), frameCount));
    }

    // WPF's GIF encoder emits a graphic-control block but drops the requested
    // frame delay. Set the delay in those blocks and add looping for the review file.
    private static byte[] ApplyGifTiming(byte[] bytes, int finalFrame)
    {
        var offset = 13;
        if ((bytes[10] & 128) != 0) offset += 3 * (1 << ((bytes[10] & 7) + 1));
        var insertion = offset;
        var frameIndex = 0;
        while (offset < bytes.Length)
        {
            var block = bytes[offset++];
            if (block == 0x3B) break;
            if (block == 0x21)
            {
                var label = bytes[offset++];
                if (label == 0xF9)
                {
                    var delay = frameIndex == finalFrame ? 75 : frameIndex % 3 == 2 ? 4 : 3;
                    bytes[offset + 2] = (byte)delay;
                    bytes[offset + 3] = 0;
                    frameIndex++;
                }
            }
            else if (block == 0x2C)
            {
                var flags = bytes[offset + 8];
                offset += 9;
                if ((flags & 128) != 0) offset += 3 * (1 << ((flags & 7) + 1));
                offset++; // LZW minimum code size.
            }
            else throw new InvalidDataException("Unexpected GIF block.");
            while (bytes[offset] != 0) offset += 1 + bytes[offset];
            offset++;
        }
        if (frameIndex != finalFrame + 1) throw new InvalidDataException("Unexpected GIF frame count.");

        byte[] loop = [0x21, 0xFF, 0x0B, 0x4E, 0x45, 0x54, 0x53, 0x43, 0x41, 0x50, 0x45, 0x32, 0x2E,
            0x30, 0x03, 0x01, 0x00, 0x00, 0x00];
        using var result = new MemoryStream(bytes.Length + loop.Length);
        result.Write(bytes, 0, insertion);
        result.Write(loop);
        result.Write(bytes, insertion, bytes.Length - insertion);
        return result.ToArray();
    }
}
