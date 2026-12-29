using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using Exhibit.App.Preferences;

namespace Exhibit.App.Controls;

public sealed class LineIcon : FrameworkElement
{
	public static readonly DependencyProperty KindProperty = DependencyProperty.Register("Kind", typeof(string), typeof(LineIcon), (PropertyMetadata)new FrameworkPropertyMetadata((object)"", (FrameworkPropertyMetadataOptions)16));

	public static readonly DependencyProperty ForegroundProperty = DependencyProperty.Register("Foreground", typeof(Brush), typeof(LineIcon), (PropertyMetadata)new FrameworkPropertyMetadata((object)Brushes.Black, (FrameworkPropertyMetadataOptions)16));

	public static readonly DependencyProperty VariantProperty = DependencyProperty.Register("Variant", typeof(string), typeof(LineIcon), (PropertyMetadata)new FrameworkPropertyMetadata((object)"", (FrameworkPropertyMetadataOptions)16));

	public static readonly DependencyProperty IsActiveProperty = DependencyProperty.Register("IsActive", typeof(bool), typeof(LineIcon), (PropertyMetadata)new FrameworkPropertyMetadata((object)false, (FrameworkPropertyMetadataOptions)16));

	private string _renderedVariant = "";

	private Brush? _renderedTheme;

	private static readonly TranslateTransform PaperOffset = CreatePaperOffset();

	private static readonly IReadOnlyDictionary<string, Geometry> Shapes = new Dictionary<string, string>
	{
		["Menu"] = "M4,6 L20,6 M4,12 L16,12 M4,18 L20,18",
		["Pages"] = "M8,3 L19,3 Q20,3 20,4 L20,17 Q20,18 19,18 L8,18 Q7,18 7,17 L7,4 Q7,3 8,3 M4,7 L4,20 Q4,21 5,21 L16,21 M10,7 L17,7 M10,10 L15,10",
		["Next"] = "M4,12 L20,12 M14,6 L20,12 L14,18",
		["Previous"] = "M20,12 L4,12 M10,6 L4,12 L10,18",
		["Move"] = "M5,3 L19,13 L12,14 L9,21 Z M12,14 L16,21",
		["Pen"] = "M4,20 L5,14 L16,3 Q17,2 18,3 L21,6 Q22,7 21,8 L10,19 Z M14,5 L19,10 M5,14 L10,19",
		["Eraser"] = "M3,14 L13,4 Q14,3 15,4 L21,10 Q22,11 21,12 L13,20 L8,20 Z M8,9 L17,17 M13,20 L21,20",
		["Undo"] = "M8,5 L3,10 L8,15 M3,10 L14,10 Q21,10 21,17 L21,19",
		["Center"] = "M12,3 L12,8 M12,16 L12,21 M3,12 L8,12 M16,12 L21,12 M15,12 A3,3 0 1 1 9,12 A3,3 0 1 1 15,12",
		["Redo"] = "M16,5 L21,10 L16,15 M21,10 L10,10 Q3,10 3,17 L3,19",
		["Timer"] = "M9,2 L15,2 M12,2 L12,5 M18,5 L20,7 M20,13 A8,8 0 1 1 4,13 A8,8 0 1 1 20,13 M12,8 L12,13 L15,15",
		["Image"] = "M5,4 L19,4 Q21,4 21,6 L21,18 Q21,20 19,20 L5,20 Q3,20 3,18 L3,6 Q3,4 5,4 Z M3,16 L9,10 L14,15 L17,12 L21,16 M16,8 L16,8.2",
		["Camera"] = "M8,6 L10,3 L15,3 L17,6 L20,6 Q22,6 22,8 L22,19 Q22,21 20,21 L4,21 Q2,21 2,19 L2,8 Q2,6 4,6 Z M16,13.5 A4,4 0 1 1 8,13.5 A4,4 0 1 1 16,13.5 M18.5,9 L19,9",
		["Video"] = "M4,5 L14,5 Q16,5 16,7 L16,17 Q16,19 14,19 L4,19 Q2,19 2,17 L2,7 Q2,5 4,5 Z M16,9 L22,6 L22,18 L16,15",
		["Adjust"] = "M6,3 L6,8 M6,13 L6,21 M12,3 L12,13 M12,18 L12,21 M18,3 L18,6 M18,11 L18,21 M3,8 L9,8 L9,13 L3,13 Z M9,13 L15,13 L15,18 L9,18 Z M15,6 L21,6 L21,11 L15,11 Z",
		["Settings"] = "M9,3 L15,3 L16,6 L19,6 L22,11 L20,14 L21,17 L16,21 L13,19 L10,21 L5,18 L5,15 L2,13 L4,7 L7,7 Z M16,12 A4,4 0 1 1 8,12 A4,4 0 1 1 16,12",
		["Info"] = "M22,12 A10,10 0 1 1 2,12 A10,10 0 1 1 22,12 M12,11 L12,17 M12,7 L12,7.2",
		["Minimize"] = "M5,17 L19,17 M8,7 L8,12 L16,12 L16,7",
		["Present"] = "M4,4 L20,4 Q21,4 21,5 L21,16 Q21,17 20,17 L4,17 Q3,17 3,16 L3,5 Q3,4 4,4 M12,17 L12,21 M8,21 L16,21 M10,8 L15,10.5 L10,13 Z",
		["Exit"] = "M10,4 L5,4 Q3,4 3,6 L3,18 Q3,20 5,20 L10,20 M10,12 L22,12 M17,7 L22,12 L17,17",
		["Collapse"] = "M5,9 L12,16 L19,9",
		["Expand"] = "M5,15 L12,8 L19,15",
		["Album"] = "M5,4 L19,4 Q21,4 21,6 L21,19 Q21,21 19,21 L5,21 Q3,21 3,19 L3,6 Q3,4 5,4 Z M3,16 L9,10 L15,16 L18,13 L21,16 M16,8 L16,8.2",
		["Grip"] = "M8,8 L8,16 M12,8 L12,16 M16,8 L16,16",
		["Folder"] = "M3,6 L3,20 L21,20 L21,7 L11,7 L9,4 L3,4 Z",
		["OpenFolder"] = "M3,11 L3,5 L9,5 L12,8 L20,8 L20,11 M3,20 L6,11 L23,11 L20,20 Z",
		["Import"] = "M12,3 L12,15 M7,10 L12,15 L17,10 M4,15 L4,21 L20,21 L20,15",
		["Export"] = "M12,16 L12,3 M7,8 L12,3 L17,8 M4,14 L4,21 L20,21 L20,14",
		["Remove"] = "M4,6 L20,6 M9,3 L15,3 M6,6 L7,21 L17,21 L18,6 M10,10 L10,17 M14,10 L14,17",
		["Select"] = "M3,3 L8,3 M3,3 L3,8 M16,3 L21,3 L21,8 M3,16 L3,21 L8,21 M16,21 L21,21 L21,16 M8,12 L11,15 L17,9",
		["Fullscreen"] = "M3,9 L3,3 L9,3 M15,3 L21,3 L21,9 M21,15 L21,21 L15,21 M9,21 L3,21 L3,15",
		["Window"] = "M3,4 L21,4 L21,20 L3,20 Z M3,9 L21,9",
		["Rotate"] = "M20,10 A8,8 0 1 0 19,18 M20,3 L20,10 L13,10",
		["Lock"] = "M7,10 L7,7 A5,5 0 0 1 17,7 L17,10 M5,10 L19,10 L19,21 L5,21 Z M12,14 L12,17",
		["Focus"] = "M3,8 L3,3 L8,3 M16,3 L21,3 L21,8 M3,16 L3,21 L8,21 M16,21 L21,21 L21,16 M16,12 A4,4 0 1 1 8,12 A4,4 0 1 1 16,12",
		["Scan"] = "M3,8 L3,3 L8,3 M16,3 L21,3 L21,8 M3,16 L3,21 L8,21 M16,21 L21,21 L21,16 M7,9 L17,9 M7,12 L17,12 M7,15 L14,15",
		["Palette"] = "M13,3 C4,2 0,11 5,18 C8,22 14,22 13,18 C12,15 16,14 19,14 C24,13 23,5 13,3 M8,8 L8,8.2 M13,6 L13,6.2 M18,9 L18,9.2",
		["Sound"] = "M3,9 L7,9 L12,4 L12,20 L7,15 L3,15 Z M16,8 Q21,12 16,16 M19,4 Q27,12 19,20",
		["Check"] = "M5,12 L10,17 L20,7"
	}.ToDictionary((KeyValuePair<string, string> pair) => pair.Key, (KeyValuePair<string, string> pair) =>
	{
		Geometry val = Geometry.Parse(pair.Value);
		((Freezable)val).Freeze();
		return val;
	});

	private static readonly IReadOnlyDictionary<string, Geometry> Interiors = BuildGeometry(new Dictionary<string, string>
	{
		["Pages"] = "M8,3 L19,3 Q20,3 20,4 L20,17 Q20,18 19,18 L8,18 Q7,18 7,17 L7,4 Q7,3 8,3 Z",
		["Move"] = "M5,3 L19,13 L12,14 L9,21 Z",
		["Pen"] = "M4,20 L5,14 L16,3 Q17,2 18,3 L21,6 Q22,7 21,8 L10,19 Z",
		["Eraser"] = "M3,14 L13,4 Q14,3 15,4 L21,10 Q22,11 21,12 L13,20 L8,20 Z",
		["Timer"] = "M20,13 A8,8 0 1 1 4,13 A8,8 0 1 1 20,13 Z",
		["Image"] = "M5,4 L19,4 Q21,4 21,6 L21,18 Q21,20 19,20 L5,20 Q3,20 3,18 L3,6 Q3,4 5,4 Z",
		["Camera"] = "M8,6 L10,3 L15,3 L17,6 L20,6 Q22,6 22,8 L22,19 Q22,21 20,21 L4,21 Q2,21 2,19 L2,8 Q2,6 4,6 Z",
		["Video"] = "M4,5 L14,5 Q16,5 16,7 L16,17 Q16,19 14,19 L4,19 Q2,19 2,17 L2,7 Q2,5 4,5 Z M16,9 L22,6 L22,18 L16,15 Z",
		["Adjust"] = "M3,8 L9,8 L9,13 L3,13 Z M9,13 L15,13 L15,18 L9,18 Z M15,6 L21,6 L21,11 L15,11 Z",
		["Settings"] = "M9,3 L15,3 L16,6 L19,6 L22,11 L20,14 L21,17 L16,21 L13,19 L10,21 L5,18 L5,15 L2,13 L4,7 L7,7 Z",
		["Info"] = "M22,12 A10,10 0 1 1 2,12 A10,10 0 1 1 22,12 Z",
		["Present"] = "M4,4 L20,4 Q21,4 21,5 L21,16 Q21,17 20,17 L4,17 Q3,17 3,16 L3,5 Q3,4 4,4 Z",
		["Album"] = "M5,4 L19,4 Q21,4 21,6 L21,19 Q21,21 19,21 L5,21 Q3,21 3,19 L3,6 Q3,4 5,4 Z",
		["Folder"] = "M3,6 L3,20 L21,20 L21,7 L11,7 L9,4 L3,4 Z",
		["OpenFolder"] = "M3,20 L6,11 L23,11 L20,20 Z",
		["Import"] = "M4,15 L4,21 L20,21 L20,15 Z",
		["Export"] = "M4,14 L4,21 L20,21 L20,14 Z",
		["Remove"] = "M6,6 L7,21 L17,21 L18,6 Z",
		["Select"] = "M7,7 L17,7 L17,17 L7,17 Z",
		["Window"] = "M3,4 L21,4 L21,20 L3,20 Z",
		["Lock"] = "M5,10 L19,10 L19,21 L5,21 Z",
		["Focus"] = "M16,12 A4,4 0 1 1 8,12 A4,4 0 1 1 16,12 Z",
		["Scan"] = "M6,7 L18,7 L18,17 L6,17 Z",
		["Palette"] = "M13,3 C4,2 0,11 5,18 C8,22 14,22 13,18 C12,15 16,14 19,14 C24,13 23,5 13,3 Z",
		["Sound"] = "M3,9 L7,9 L12,4 L12,20 L7,15 L3,15 Z"
	});

	private static readonly IReadOnlyDictionary<string, Geometry> Details = BuildGeometry(new Dictionary<string, string>
	{
		["Pages"] = "M10,13 L16,13",
		["Camera"] = "M13.5,13.5 A1.5,1.5 0 1 1 10.5,13.5 A1.5,1.5 0 1 1 13.5,13.5",
		["Video"] = "M5,8 L12,8",
		["Present"] = "M6,7 L8,7",
		["Album"] = "M6,2 L18,2",
		["Folder"] = "M5,9 L19,9",
		["Remove"] = "M8,8 L16,8",
		["Window"] = "M5,6.5 L5.1,6.5 M7.5,6.5 L7.6,6.5",
		["Palette"] = "M7,15 Q8,17 10,17"
	});

	public string Kind
	{
		get
		{
			return (string)GetValue(KindProperty);
		}
		set
		{
			SetValue(KindProperty, (object)value);
		}
	}

	public Brush Foreground
	{
		get
		{
			return (Brush)GetValue(ForegroundProperty);
		}
		set
		{
			SetValue(ForegroundProperty, (object)value);
		}
	}

	public string Variant
	{
		get
		{
			return (string)GetValue(VariantProperty);
		}
		set
		{
			SetValue(VariantProperty, (object)value);
		}
	}

	public bool IsActive
	{
		get
		{
			return (bool)GetValue(IsActiveProperty);
		}
		set
		{
			SetValue(IsActiveProperty, (object)value);
		}
	}

	private string EffectiveVariant
	{
		get
		{
			string variant = Variant;
			if ((!(variant == "solid") && !(variant == "layered")) || 1 == 0)
			{
				if (!(PresentationSettings.Current.IconStyle == "layered"))
				{
					return "solid";
				}
				return "layered";
			}
			return Variant;
		}
	}

	private static TranslateTransform CreatePaperOffset()
	{
		TranslateTransform val = new TranslateTransform(0.75, 1.0);
		((Freezable)val).Freeze();
		return val;
	}

	public LineIcon()
	{
		Loaded += (object _, RoutedEventArgs _) =>
		{
			PresentationSettings.Changed -= AppearanceChanged;
			PresentationSettings.Changed += AppearanceChanged;
			ThemeManager.Changed -= AppearanceChanged;
			ThemeManager.Changed += AppearanceChanged;
			AppearanceChanged();
		};
		Unloaded += (object _, RoutedEventArgs _) =>
		{
			PresentationSettings.Changed -= AppearanceChanged;
			ThemeManager.Changed -= AppearanceChanged;
		};
	}

	private void AppearanceChanged()
	{
		object obj = TryFindResource((object)"IconBlueBase");
		Brush val = (Brush)((obj is Brush) ? obj : null);
		if (_renderedVariant != EffectiveVariant || _renderedTheme != val || IsActive)
		{
			InvalidateVisual();
		}
	}

	private Brush IconColor(string role, string level, Brush fallback)
	{
		object obj = TryFindResource((object)("Icon" + role + level));
		return (Brush)(((obj is Brush) ? obj : null) ?? fallback);
	}

	private static IReadOnlyDictionary<string, Geometry> BuildGeometry(Dictionary<string, string> paths)
	{
		return paths.ToDictionary((KeyValuePair<string, string> pair) => pair.Key, (KeyValuePair<string, string> pair) =>
		{
			Geometry val = Geometry.Parse(pair.Value);
			((Freezable)val).Freeze();
			return val;
		});
	}

	protected override void OnRender(DrawingContext dc)
	{
		if (ActualWidth <= 0.0 || ActualHeight <= 0.0)
		{
			return;
		}
		double num = Math.Min(ActualWidth, ActualHeight) / 24.0;
		_renderedVariant = EffectiveVariant;
		object obj = TryFindResource((object)"IconBlueBase");
		_renderedTheme = (Brush?)((obj is Brush) ? obj : null);
		bool flag = ReviewedIconArtwork.TryGet(Kind, out IconGlyph glyph);
		Geometry value;
		if (flag || IconArtwork.TryGet(Kind, out glyph))
		{
			dc.PushTransform((Transform)new MatrixTransform(num, 0.0, 0.0, num, (ActualWidth - 24.0 * num) / 2.0, (ActualHeight - 24.0 * num) / 2.0));
			bool flag2 = _renderedVariant == "layered" && Kind != "Check";
			Brush val = (flag2 ? IconColor(glyph.Role, "Base", Foreground) : Foreground);
			Brush val2 = IconColor(glyph.Role, flag2 ? "Back" : "Base", Foreground);
			Brush val3 = IconColor(glyph.Role, flag ? "Back" : "Light", (Brush)(object)Brushes.White);
			Brush val4 = (flag ? Foreground : IconColor(glyph.Role, "Edge", Foreground));
			string text = (IsActive ? PresentationSettings.Current.SelectionIconEffect : "none");
			if (text == "layered")
			{
				Brush val5 = (flag2 ? IconColor(glyph.Role, "Edge", Foreground) : Foreground);
				dc.PushTransform((Transform)(object)PaperOffset);
				dc.DrawGeometry(val5, (Pen)null, glyph.Body);
				dc.Pop();
				if (glyph.Back != null)
				{
					dc.DrawGeometry(val5, (Pen)null, glyph.Back);
				}
				Pen val6 = ((glyph.Cutout != null) ? ((Pen)null) : new Pen(val5, 1.1)
				{
					LineJoin = (PenLineJoin)2
				});
				dc.DrawGeometry((Brush)(object)Brushes.White, val6, glyph.Body);
				if (glyph.Cutout != null)
				{
					dc.DrawGeometry(val5, (Pen)null, glyph.Cutout);
				}
				if (glyph.Detail != null)
				{
					dc.DrawGeometry((Brush)(object)Brushes.White, (Pen)null, glyph.Detail);
				}
				dc.Pop();
				return;
			}
			if (text == "theme")
			{
				if (glyph.Back != null)
				{
					dc.DrawGeometry(val2, (Pen)null, glyph.Back);
				}
				dc.DrawGeometry(IconColor(glyph.Role, "SelectedEdge", Foreground), (Pen)null, glyph.Body);
				if (glyph.Cutout != null)
				{
					dc.DrawGeometry(IconColor(glyph.Role, "SelectedFill", val3), (Pen)null, glyph.Cutout);
				}
				if (glyph.Detail != null)
				{
					dc.DrawGeometry(IconColor(glyph.Role, "SelectedDetail", Foreground), (Pen)null, glyph.Detail);
				}
				dc.Pop();
				return;
			}
			if (flag2)
			{
				dc.PushTransform((Transform)(object)PaperOffset);
				dc.DrawGeometry(val2, (Pen)null, glyph.Body);
				dc.Pop();
			}
			if (glyph.Back != null)
			{
				dc.DrawGeometry(val2, (Pen)null, glyph.Back);
			}
			Pen val7 = ((!flag2) ? ((Pen)null) : new Pen(IconColor(glyph.Role, "Edge", Foreground), 0.55)
			{
				LineJoin = (PenLineJoin)2
			});
			dc.DrawGeometry(val, val7, glyph.Body);
			if (glyph.Cutout != null)
			{
				dc.DrawGeometry(val3, (Pen)null, glyph.Cutout);
			}
			if (glyph.Detail != null)
			{
				dc.DrawGeometry(val4, (Pen)null, glyph.Detail);
			}
			dc.Pop();
		}
		else if (Shapes.TryGetValue(Kind, out value))
		{
			Pen val8 = new Pen(Foreground, 1.65)
			{
				StartLineCap = (PenLineCap)2,
				EndLineCap = (PenLineCap)2,
				LineJoin = (PenLineJoin)2
			};
			dc.PushTransform((Transform)new MatrixTransform(num, 0.0, 0.0, num, (ActualWidth - 24.0 * num) / 2.0, (ActualHeight - 24.0 * num) / 2.0));
			if (Interiors.TryGetValue(Kind, out Geometry value2))
			{
				dc.PushOpacity(0.16);
				dc.DrawGeometry(Foreground, (Pen)null, value2);
				dc.Pop();
			}
			dc.DrawGeometry((Brush)null, val8, value);
			if (Details.TryGetValue(Kind, out Geometry value3))
			{
				dc.PushOpacity(0.72);
				dc.DrawGeometry((Brush)null, new Pen(Foreground, 0.95)
				{
					StartLineCap = (PenLineCap)2,
					EndLineCap = (PenLineCap)2,
					LineJoin = (PenLineJoin)2
				}, value3);
				dc.Pop();
			}
			dc.Pop();
		}
	}

	static LineIcon()
	{
	}
}
