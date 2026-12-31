using Exhibit.Core;

static void Near(double actual, double expected)
{ if (Math.Abs(actual - expected) > 0.000001) throw new Exception($"Expected {expected}, got {actual}"); }
var view = new Viewport();
view.Fit(1000, 1600, 1200, 800);
var anchor = new PointD(310, 275);
var document = view.ToCanvas(anchor);
view.ZoomAt(anchor, 2.3);
Near(view.ToScreen(document).X, anchor.X); Near(view.ToScreen(document).Y, anchor.Y);
view.Pan(new(40, -70));
Near(view.ToCanvas(view.ToScreen(document)).X, document.X);
Near(view.ToCanvas(view.ToScreen(document)).Y, document.Y);
view.ZoomAt(anchor, double.NaN); view.Pan(new(double.NaN, 0));
if (!double.IsFinite(view.Offset.X)) throw new Exception("Invalid input poisoned state");
view.SetScaleAt(anchor, 1e9); Near(view.Scale, Viewport.MaxScale);
view.Pan(new(1e8, -1e8)); view.Constrain(1000, 1600, 1200, 800);
Near(view.Offset.X, 0); Near(view.Offset.Y, 800 - 1600 * view.Scale);
view.SetScaleAt(anchor, 0.1); view.Constrain(1000, 1600, 1200, 800);
Near(view.Offset.X, 550); Near(view.Offset.Y, 320);
view.Fit(1000, 1600, 1200, 800);
if (!view.IsFitted) throw new Exception("Fit mode lost");
Console.WriteLine("PASS: anchor invariance, inverse coordinates, pan, invalid input, scale limits, finite bounds, centering, fit mode.");

var page = new CanvasPage(1240, 1754);
var highResolution = new CanvasPage(2480, 3508);
Near(page.Width, highResolution.Width); Near(page.Height, highResolution.Height);
Near(page.ImageBounds.Width, highResolution.ImageBounds.Width);
Near(page.ImageBounds.Height, highResolution.ImageBounds.Height);
var outsideImage = new PointD(-200, 800);
var canvasPoint = page.PixelToCanvas(outsideImage);
if (canvasPoint.X >= page.ImageBounds.X) throw new Exception("Image-exterior coordinates were clipped");
var restored = page.CanvasToPixel(canvasPoint);
Near(restored.X, outsideImage.X); Near(restored.Y, outsideImage.Y);
page.ResizeView(1000, 700);
page.View.ZoomAt(new(500, 350), 3);
page.View.Pan(new(60, -30)); page.ConstrainView();
var savedScale = page.View.Scale; var savedOffset = page.View.Offset;
highResolution.ResizeView(1000, 700); highResolution.FitView();
page.ResizeView(1000, 700); // Returning to the page at the same window size must not re-fit it.
Near(page.View.Scale, savedScale); Near(page.View.Offset.X, savedOffset.X); Near(page.View.Offset.Y, savedOffset.Y);
page.View.Pan(new(-1e6, 1e6)); page.ConstrainView();
Near(page.View.Offset.X, 1000 - page.Width * page.View.Scale); Near(page.View.Offset.Y, 0);
page.FitView();
Near(page.View.Scale, Math.Min((1000 - 144) / page.ImageBounds.Width, (700 - 144) / page.ImageBounds.Height));
var landscape = new CanvasPage(4000, 2000, 1600, 1200);
Near(landscape.Width, 1600); Near(landscape.Height, 1200);
try { _ = new CanvasPage(0, 100); throw new Exception("Invalid page accepted"); }
catch (ArgumentOutOfRangeException) { }
Console.WriteLine("PASS: independent canvas size, resolution-independent placement, image/canvas mapping, per-page view restoration, page bounds, explicit page preset.");

Near(page.Width / page.Height, 3.0 / 4);
foreach (var dpi in new[] { 1.0, 1.5, 2.0 })
{
    var viewportWidth = 3660 / dpi;
    var viewportHeight = 2160 / dpi;
    page.ResizeView(viewportWidth, viewportHeight);
    page.View.SetScaleAt(new(viewportWidth / 2, viewportHeight / 2),
        0.53 / (page.ImageBounds.Width / page.PixelWidth * dpi));
    page.ConstrainView();
    var topLeft = page.View.ToScreen(new(0, 0));
    var bottomRight = page.View.ToScreen(new(page.Width, page.Height));
    if (topLeft.X > 0 || topLeft.Y > 0 || bottomRight.X < viewportWidth || bottomRight.Y < viewportHeight)
        throw new Exception($"Canvas does not cover 4K viewport at 53%, DPI {dpi}");
}
var largerCanvas = new CanvasPage(1240, 1754, 9000, 12000);
Near(largerCanvas.ImageBounds.Width, page.ImageBounds.Width);
Near(largerCanvas.ImageBounds.Height, page.ImageBounds.Height);
Console.WriteLine("PASS: portrait 3:4 canvas, 53% coverage through 4K at 100/150/200% DPI, image size independent of canvas expansion.");

page.ResizeView(1740, 1080);
page.View.ZoomAt(new(870, 540), 0.000001);
page.ConstrainView();
Near(page.View.Scale, Math.Max(1740 / page.Width, 1080 / page.Height));
foreach (var delta in new[] { new PointD(1e6, 1e6), new PointD(-1e6, -1e6) })
{
    page.View.Pan(delta); page.ConstrainView();
    var start = page.View.ToScreen(new(0, 0));
    var end = page.View.ToScreen(new(page.Width, page.Height));
    if (start.X > 1e-6 || start.Y > 1e-6 || end.X < 1740 - 1e-6 || end.Y < 1080 - 1e-6)
        throw new Exception("Dragging or zooming exposed the area outside the canvas");
}
page.ResizeView(2200, 900); page.ConstrainView();
if (page.Width * page.View.Scale < 2200 - 1e-6) throw new Exception("Resize exposed canvas exterior");
Console.WriteLine("PASS: cover-based minimum zoom, hard pan limits on both axes, no exterior after resizing.");

var rankedModes = CapturePolicy.Rank(new[] {
    new CaptureMode("1080p",1920,1080,"MJPG",30), new CaptureMode("4k10",3840,2160,"MJPG",10),
    new CaptureMode("raw4k",3840,2160,"YUY2",30), new CaptureMode("4k30",3840,2160,"MJPG",30),
    new CaptureMode("4k60",3840,2160,"MJPG",60), new CaptureMode("invalid",1,1,"MJPG",double.NaN) }).ToArray();
if (rankedModes.Length != 5 || rankedModes[0].Id != "4k30" || rankedModes[^1].Id != "1080p")
    throw new Exception("Capture policy degraded resolution or selected avoidable 60fps bandwidth");
Console.WriteLine("PASS: native resolution takes priority, MJPEG preference, useful frame rate and invalid format rejection.");

var exportRoot = Path.Combine(Path.GetTempPath(), "exhibit-export-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(exportRoot);
var outputFolder = Path.Combine(exportRoot, "out"); Directory.CreateDirectory(outputFolder);
var original = Path.Combine(exportRoot, "original.png"); File.WriteAllBytes(original, new byte[] { 1, 2, 3 });
var occupied = Path.Combine(outputFolder, "original.png"); File.WriteAllText(occupied, "keep");
try
{
    var result = BatchExporter.Export(new[] {
        new BatchExportItem("source", original),
        new BatchExportItem("missing", Path.Combine(exportRoot, "missing.png")),
        new BatchExportItem("demo", null, new byte[] { 4, 5, 6 }) }, outputFolder);
    if (result.Exported != 2 || result.Failed.Count != 1) throw new Exception("Partial export reporting failed");
    if (File.ReadAllText(occupied) != "keep" || !File.ReadAllBytes(original).SequenceEqual(new byte[] { 1, 2, 3 }))
        throw new Exception("Export modified existing files");
    if (!File.ReadAllBytes(Path.Combine(outputFolder, "original (2).png")).SequenceEqual(File.ReadAllBytes(original)))
        throw new Exception("Original was not copied exactly");
    var sameFolder = BatchExporter.Export(new[] { new BatchExportItem("source", original) }, exportRoot);
    if (sameFolder.Exported != 1 || !File.Exists(Path.Combine(exportRoot, "original (2).png")))
        throw new Exception("Same-folder export did not avoid overwriting source");
    Console.WriteLine("PASS: original export, duplicate names, partial failure, generated data and source preservation.");
}
finally
{
    foreach (var file in Directory.EnumerateFiles(outputFolder)) File.Delete(file);
    Directory.Delete(outputFolder);
    foreach (var file in Directory.EnumerateFiles(exportRoot)) File.Delete(file);
    Directory.Delete(exportRoot);
}
