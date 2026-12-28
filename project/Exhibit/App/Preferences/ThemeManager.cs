using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media;

namespace Exhibit.App.Preferences;

public static class ThemeManager
{
	private static string? _applied;

	public static IReadOnlyList<ThemeChoice> Choices { get; } = new _003C_003Ez__ReadOnlyArray<ThemeChoice>(new ThemeChoice[5]
	{
		new ThemeChoice("qinghui", "清晖 · 蓝紫粉（默认）", "#5296F6", "#9974F1", "#F392C7", "#29344B", "#F4EFFF"),
		new ThemeChoice("sky", "晴空 · 天空蓝", "#2686E8", "#568FE0", "#A5D9FF", "#29333E", "#EDF7FF"),
		new ThemeChoice("sage", "青竹 · 鼠尾草绿", "#49AC89", "#73B69C", "#E6C382", "#2C3532", "#EFF9F3"),
		new ThemeChoice("sand", "暖砂 · 奶油米色", "#D5A163", "#C88D88", "#E8C88C", "#35312F", "#FCF5EB"),
		new ThemeChoice("slate", "石墨 · 中性灰", "#8493AA", "#A0A9BA", "#BAC3D1", "#2C2F33", "#F1F2F4")
	});

	public static event Action? Changed;

	public static void Apply(string id)
	{
		ThemeChoice themeChoice = Choices.FirstOrDefault((ThemeChoice t) => t.Id == id) ?? Choices[0];
		if (_applied == themeChoice.Id)
		{
			return;
		}
		_applied = themeChoice.Id;
		foreach (var (text2, obj2) in BuildPalette(themeChoice))
		{
			Application.Current.Resources[(object)text2] = obj2;
		}
		Changed?.Invoke();
	}

	internal static IReadOnlyDictionary<string, Brush> StartupBrushes(string id)
	{
		return (from pair in BuildPalette(Choices.FirstOrDefault((ThemeChoice t) => t.Id == id) ?? Choices[0])
			where pair.Value is Brush
			select pair).ToDictionary((Func<KeyValuePair<string, object>, string>)((KeyValuePair<string, object> pair) => pair.Key), (Func<KeyValuePair<string, object>, Brush>)((KeyValuePair<string, object> pair) =>
		{
			return (Brush)pair.Value;
		}));
	}

	private static Dictionary<string, object> BuildPalette(ThemeChoice theme)
	{
		Dictionary<string, object> resources = new Dictionary<string, object>();
		Solid("Accent", theme.Accent);
		Solid("AccentViolet", theme.Violet);
		Solid("AccentPink", theme.Pink);
		IconColors("Blue", theme.Accent);
		IconColors("Violet", theme.Violet);
		IconColors("Pink", theme.Pink);
		Solid("AccentVioletText", Mix(theme.Violet, "#201D36", 0.45));
		Solid("CanvasBackground", theme.Canvas);
		Solid("CanvasSurface", theme.Canvas);
		Solid("CanvasEdge", theme.Canvas);
		Solid("SelectionBackground", theme.Tint);
		Solid("HoverBackground", Mix("#FFFFFF", theme.Accent, 0.1));
		Solid("SurfaceBackground", "#FCFDFF");
		Solid("PhotoBackground", "#FFFFFF");
		Solid("SurfaceBorder", Mix("#FFFFFF", theme.Accent, 0.18));
		Solid("TextPrimary", "#303C54");
		Solid("TextSecondary", "#516079");
		Solid("ToolbarInk", "#243149");
		Solid("DisabledInk", "#758097");
		Solid("PaperEdge", Mix("#BAC6D8", theme.Accent, 0.16));
		Solid("StatusBackground", "#D4262A34");
		Solid("OnCanvasText", "#D8DDE8");
		Gradient("PanelBackground", new string[3]
		{
			"#FDFFFFFF",
			"#FB" + Mix("#FFFFFF", theme.Accent, 0.035).Substring(1),
			"#F8" + Mix("#F5F7FC", theme.Accent, 0.045).Substring(1)
		});
		resources["CapturePanelBackground"] = resources["PanelBackground"];
		Gradient("ToolbarBackground", new string[3]
		{
			"#EFFAFBFF",
			"#EA" + Mix("#FFFFFF", theme.Accent, 0.05).Substring(1),
			"#E4" + Mix("#F5F7FC", theme.Accent, 0.055).Substring(1)
		});
		Solid("ActiveBackground", Mix("#FFFFFF", theme.Accent, 0.13));
		Solid("ActiveForeground", Mix(theme.Accent, "#142C55", 0.55));
		Solid("AccentLine", theme.Violet);
		resources["ShutterRingFirst"] = Color(theme.Accent);
		resources["ShutterRingSecond"] = Color(theme.Violet);
		resources["ShutterRingThird"] = Color(theme.Pink);
		Gradient("ShutterBackground", new string[3]
		{
			"#FFFFFF",
			Mix("#FFFFFF", theme.Accent, 0.08),
			Mix("#FFFFFF", theme.Accent, 0.26)
		});
		return resources;
		void Gradient(string key, params string[] colors)
		{
			LinearGradientBrush val = new LinearGradientBrush
			{
				StartPoint = new Point(0.0, 0.0),
				EndPoint = new Point(1.0, 1.0)
			};
			for (int i = 0; i < colors.Length; i++)
			{
				((GradientBrush)val).GradientStops.Add(new GradientStop(Color(colors[i]), (double)i / (double)(colors.Length - 1)));
			}
			((Freezable)val).Freeze();
			resources[key] = val;
		}
		void IconColors(string role, string color)
		{
			Solid("Icon" + role + "Base", Mix("#FFFFFF", color, 0.66));
			Solid("Icon" + role + "Back", Mix("#FFFFFF", color, 0.4));
			Solid("Icon" + role + "Edge", Mix(color, "#526078", 0.26));
			Solid("Icon" + role + "Light", Mix("#FFFFFF", color, 0.16));
			string text = color;
			for (int i = 0; i <= 40; i++)
			{
				text = Mix(color, "#26354E", (double)i * 0.025);
				if (Contrast(Color(text), Color(theme.Tint)) >= 4.5)
				{
					break;
				}
			}
			Solid("Icon" + role + "SelectedEdge", text);
			Solid("Icon" + role + "SelectedFill", Mix("#FFFFFF", color, 0.8));
			Solid("Icon" + role + "SelectedDetail", Mix(color, "#253449", 0.65));
		}
		void Solid(string key, string color)
		{
			SolidColorBrush val = new SolidColorBrush(Color(color));
			((Freezable)val).Freeze();
			resources[key] = val;
		}
	}

	private static Color Color(string value)
	{
		return (Color)ColorConverter.ConvertFromString(value);
	}

	private static double Contrast(Color a, Color b)
	{
		double val = L(a);
		double val2 = L(b);
		return (Math.Max(val, val2) + 0.05) / (Math.Min(val, val2) + 0.05);
		static double C(byte v)
		{
			double num = (double)(int)v / 255.0;
			if (!(num <= 0.04045))
			{
				return Math.Pow((num + 0.055) / 1.055, 2.4);
			}
			return num / 12.92;
		}
		static double L(Color c)
		{
			return 0.2126 * C(c.R) + 0.7152 * C(c.G) + 0.0722 * C(c.B);
		}
	}

	private static string Mix(string a, string b, double ratio)
	{
		Color val = Color(a);
		Color val2 = Color(b);
		return $"#{(byte)((double)(int)val.R + (double)(val2.R - val.R) * ratio):X2}{(byte)((double)(int)val.G + (double)(val2.G - val.G) * ratio):X2}{(byte)((double)(int)val.B + (double)(val2.B - val.B) * ratio):X2}";
	}
}
