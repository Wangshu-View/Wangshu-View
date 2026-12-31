using System.Windows;
using System.Windows.Media;
namespace Exhibit.App.Preferences;

public sealed record ThemeChoice(string Id, string Name, string Accent, string Violet, string Pink, string Canvas, string Tint);
public static class ThemeManager
{
    private static string? _applied;
    public static IReadOnlyList<ThemeChoice> Choices { get; } = [
        new("qinghui", "清晖 · 蓝紫粉（默认）", "#5296F6", "#9974F1", "#F392C7", "#29344B", "#F4EFFF"),
        new("sky", "晴空 · 天空蓝", "#2686E8", "#568FE0", "#A5D9FF", "#29333E", "#EDF7FF"),
        new("sage", "青竹 · 鼠尾草绿", "#49AC89", "#73B69C", "#E6C382", "#2C3532", "#EFF9F3"),
        new("sand", "暖砂 · 奶油米色", "#D5A163", "#C88D88", "#E8C88C", "#35312F", "#FCF5EB"),
        new("slate", "石墨 · 中性灰", "#8493AA", "#A0A9BA", "#BAC3D1", "#2C2F33", "#F1F2F4")
    ];
    public static event Action? Changed;
    public static void Apply(string id)
    {
        var theme = Choices.FirstOrDefault(t => t.Id == id) ?? Choices[0];
        if(_applied == theme.Id)return;
        _applied=theme.Id;
        foreach (var (key, value) in BuildPalette(theme)) Application.Current.Resources[key] = value;
        Changed?.Invoke();
    }
    internal static IReadOnlyDictionary<string, Brush> StartupBrushes(string id)
    {
        var theme = Choices.FirstOrDefault(t => t.Id == id) ?? Choices[0];
        return BuildPalette(theme).Where(pair => pair.Value is Brush)
            .ToDictionary(pair => pair.Key, pair => (Brush)pair.Value);
    }
    private static Dictionary<string, object> BuildPalette(ThemeChoice theme)
    {
        var resources = new Dictionary<string, object>();
        void Solid(string key, string color) { var brush = new SolidColorBrush(Color(color)); brush.Freeze(); resources[key] = brush; }
        void Gradient(string key, params string[] colors)
        {
            var brush = new LinearGradientBrush { StartPoint = new(0, 0), EndPoint = new(1, 1) };
            for (var i = 0; i < colors.Length; i++) brush.GradientStops.Add(new(Color(colors[i]), (double)i / (colors.Length - 1)));
            brush.Freeze(); resources[key] = brush;
        }
        void IconColors(string role,string color)
        {
            Solid("Icon"+role+"Base",Mix("#FFFFFF",color,.66));
            Solid("Icon"+role+"Back",Mix("#FFFFFF",color,.40));
            Solid("Icon"+role+"Edge",Mix(color,"#526078",.26));
            Solid("Icon"+role+"Light",Mix("#FFFFFF",color,.16));
            var edge=color;for(var i=0;i<=40;i++){edge=Mix(color,"#26354E",i*.025);if(Contrast(Color(edge),Color(theme.Tint))>=4.5)break;}
            Solid("Icon"+role+"SelectedEdge",edge);
            Solid("Icon"+role+"SelectedFill",Mix("#FFFFFF",color,.80));
            Solid("Icon"+role+"SelectedDetail",Mix(color,"#253449",.65));
        }
        Solid("Accent", theme.Accent); Solid("AccentViolet", theme.Violet); Solid("AccentPink", theme.Pink);
        IconColors("Blue",theme.Accent);IconColors("Violet",theme.Violet);IconColors("Pink",theme.Pink);
        Solid("AccentVioletText", Mix(theme.Violet,"#201D36",.45));
        Solid("CanvasBackground", theme.Canvas); Solid("CanvasSurface", theme.Canvas); Solid("CanvasEdge", theme.Canvas);
        // Keep hues separate. Large surfaces use white/light tints, not mixed-color gradients.
        Solid("SelectionBackground", theme.Tint); Solid("HoverBackground", Mix("#FFFFFF",theme.Accent,.10));
        Solid("SurfaceBackground", "#FCFDFF"); Solid("PhotoBackground", "#FFFFFF");
        Solid("SurfaceBorder", Mix("#FFFFFF",theme.Accent,.18));
        Solid("TextPrimary", "#303C54"); Solid("TextSecondary", "#516079");
        Solid("ToolbarInk", "#243149");
        Solid("DisabledInk", "#758097");
        Solid("PaperEdge", Mix("#BAC6D8",theme.Accent,.16));
        Solid("StatusBackground", "#D4262A34"); Solid("OnCanvasText", "#D8DDE8");
        // A translucent paper surface. Limit transmission to 3% so camera text
        // stays indistinct without sampling or blurring a live video frame.
        Gradient("PanelBackground", "#FDFFFFFF", "#FB" + Mix("#FFFFFF", theme.Accent, .035)[1..],
            "#F8" + Mix("#F5F7FC", theme.Accent, .045)[1..]);
        resources["CapturePanelBackground"] = resources["PanelBackground"];
        // Only the dock paper transmits light. Keep the glyphs and captions opaque.
        Gradient("ToolbarBackground", "#EFFAFBFF", "#EA" + Mix("#FFFFFF", theme.Accent, .05)[1..],
            "#E4" + Mix("#F5F7FC", theme.Accent, .055)[1..]);
        Solid("ActiveBackground", Mix("#FFFFFF",theme.Accent,.13));
        Solid("ActiveForeground", Mix(theme.Accent,"#142C55",.55));
        Solid("AccentLine", theme.Violet);
        resources["ShutterRingFirst"] = Color(theme.Accent);
        resources["ShutterRingSecond"] = Color(theme.Violet);
        resources["ShutterRingThird"] = Color(theme.Pink);
        Gradient("ShutterBackground", "#FFFFFF", Mix("#FFFFFF",theme.Accent,.08), Mix("#FFFFFF",theme.Accent,.26));
        return resources;
    }
    private static Color Color(string value) => (Color)ColorConverter.ConvertFromString(value);
    private static double Contrast(Color a,Color b)
    {
        static double L(Color c){static double C(byte v){var x=v/255d;return x<=.04045?x/12.92:Math.Pow((x+.055)/1.055,2.4);}return .2126*C(c.R)+.7152*C(c.G)+.0722*C(c.B);}
        var x=L(a);var y=L(b);return (Math.Max(x,y)+.05)/(Math.Min(x,y)+.05);
    }
    private static string Mix(string a, string b, double ratio)
    { var x = Color(a); var y = Color(b); return $"#{(byte)(x.R+(y.R-x.R)*ratio):X2}{(byte)(x.G+(y.G-x.G)*ratio):X2}{(byte)(x.B+(y.B-x.B)*ratio):X2}"; }
}
