using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Exhibit.App.Controls;

namespace Exhibit.App.Compare;

/// <summary>
/// 对比模式 DX 接管期间的 WPF 浮层（承载在透明分层浮层窗口里，与 PaneGrid 重叠）：
/// 窗格隔框（激活窗格紫色描边）、序号角标、标题、顶部标题条（含「退出对比」按钮）。
/// 其余像素完全透明 → Windows 分层窗口命中测试把点击放行给下方 DX 子窗口。
/// 仅在 DX 接管时挂到浮层窗口；接管前/回退后不参与界面。
/// </summary>
internal sealed class CompareChromeLayer : Grid
{
	private readonly CompareView _view;

	private readonly System.Windows.Controls.Canvas _canvas = new System.Windows.Controls.Canvas();

	private readonly List<Border> _frames = new List<Border>();

	private Border? _header;

	private TextBlock? _headerText;

	private string _sig = "";

	private bool _attached;

	public CompareChromeLayer(CompareView view)
	{
		_view = view;
		Background = Brushes.Transparent;
		IsHitTestVisible = true;
		_canvas.Background = Brushes.Transparent;
		Children.Add(_canvas);
	}

	/// <summary>接管时挂接事件并构建；回退时解挂。</summary>
	public void SetActive(bool on)
	{
		if (on == _attached)
		{
			if (on)
			{
				Update();
			}
			return;
		}
		_attached = on;
		if (on)
		{
			_view.LayoutUpdated += OnLayoutUpdated;
			_view.PanesChanged += OnViewChanged;
			_view.ActivePaneChanged += OnActiveChanged;
			_sig = "";
			Update();
		}
		else
		{
			_view.LayoutUpdated -= OnLayoutUpdated;
			_view.PanesChanged -= OnViewChanged;
			_view.ActivePaneChanged -= OnActiveChanged;
			_canvas.Children.Clear();
			_frames.Clear();
			_header = null;
			_headerText = null;
			_sig = "";
		}
	}

	private void OnLayoutUpdated(object? sender, EventArgs e)
	{
		Update();
	}

	private void OnViewChanged()
	{
		Update();
	}

	private void OnActiveChanged()
	{
		Update();
	}

	/// <summary>按当前窗格几何/标题/激活态刷新浮层（几何未变时只更新描边颜色与标题条位置）。</summary>
	public void Update()
	{
		if (!_attached)
		{
			return;
		}
		int count = _view.Count;
		if (count < 2)
		{
			return;
		}
		string sig = BuildSig(count);
		if (sig != _sig)
		{
			_sig = sig;
			Rebuild(count);
		}
		else
		{
			int act = _view.ActiveIndex;
			Brush accent = AccentBrush();
			for (int i = 0; i < _frames.Count; i++)
			{
				_frames[i].BorderBrush = i == act ? accent : Brushes.Transparent;
			}
		}
		if (_header != null)
		{
			_header.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
			double total = ActualWidth > 0.0 ? ActualWidth : _view.PaneGridElement.ActualWidth;
			System.Windows.Controls.Canvas.SetLeft(_header, Math.Max(0.0, Math.Round((total - _header.DesiredSize.Width) / 2.0)));
			System.Windows.Controls.Canvas.SetTop(_header, 12.0);
		}
	}

	private Brush AccentBrush()
	{
		return _view.TryFindResource("AccentViolet") as Brush ?? Brushes.MediumPurple;
	}

	private string BuildSig(int count)
	{
		System.Text.StringBuilder sb = new System.Text.StringBuilder();
		sb.Append(count).Append('|').Append(_view.ActiveIndex).Append('|');
		for (int i = 0; i < count; i++)
		{
			Rect f = _view.PaneFrameBounds(i);
			if (IsBad(f))
			{
				sb.Append("e:");
			}
			else
			{
				sb.Append((int)Math.Round(f.X)).Append(',').Append((int)Math.Round(f.Y)).Append(',')
					.Append((int)Math.Round(f.Width)).Append(',').Append((int)Math.Round(f.Height)).Append(':');
			}
			sb.Append(StripHash(_view.PaneTitleAt(i))).Append(';');
		}
		return sb.ToString();
	}

	private static bool IsBad(Rect f)
	{
		return f.IsEmpty || f.Width <= 0.0 || f.Height <= 0.0
			|| double.IsNaN(f.X) || double.IsInfinity(f.X) || double.IsNaN(f.Y) || double.IsInfinity(f.Y)
			|| double.IsNaN(f.Width) || double.IsInfinity(f.Width) || double.IsNaN(f.Height) || double.IsInfinity(f.Height);
	}

	private static string StripHash(string s)
	{
		return s.Replace('|', '_').Replace(';', '_').Replace(':', '_');
	}

	private void Rebuild(int count)
	{
		_canvas.Children.Clear();
		_frames.Clear();
		Brush accent = AccentBrush();
		int act = _view.ActiveIndex;
		for (int i = 0; i < count; i++)
		{
			Rect f = _view.PaneFrameBounds(i);
			bool bad = IsBad(f);
			if (bad)
			{
				f = new Rect(0.0, 0.0, 0.0, 0.0);
			}
			Border frame = new Border
			{
				Width = Math.Max(0.0, f.Width),
				Height = Math.Max(0.0, f.Height),
				BorderThickness = new Thickness(2.0),
				BorderBrush = i == act ? accent : Brushes.Transparent,
				Background = null,
				IsHitTestVisible = false
			};
			System.Windows.Controls.Canvas.SetLeft(frame, f.X);
			System.Windows.Controls.Canvas.SetTop(frame, f.Y);
			_canvas.Children.Add(frame);
			_frames.Add(frame);
			if (bad)
			{
				continue;
			}

			double inset = 3.0 + 8.0;
			// 序号角标
			Border badge = new Border
			{
				Background = new SolidColorBrush(Color.FromArgb(176, 22, 29, 40)),
				CornerRadius = new CornerRadius(10.0),
				Padding = new Thickness(8.0, 3.0, 8.0, 3.0),
				IsHitTestVisible = false,
				Child = new TextBlock
				{
					Text = (i + 1).ToString(),
					Foreground = Brushes.White,
					FontSize = 11.0,
					FontWeight = FontWeights.SemiBold
				}
			};
			badge.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
			System.Windows.Controls.Canvas.SetLeft(badge, f.X + inset);
			System.Windows.Controls.Canvas.SetTop(badge, f.Y + inset);
			_canvas.Children.Add(badge);

			// 标题
			Border title = new Border
			{
				Background = new SolidColorBrush(Color.FromArgb(150, 22, 29, 40)),
				CornerRadius = new CornerRadius(9.0),
				Padding = new Thickness(8.0, 3.0, 8.0, 3.0),
				IsHitTestVisible = false,
				Child = new TextBlock
				{
					Text = _view.PaneTitleAt(i),
					Foreground = Brushes.White,
					FontSize = 11.0,
					TextTrimming = TextTrimming.CharacterEllipsis,
					MaxWidth = 180.0
				}
			};
			title.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
			System.Windows.Controls.Canvas.SetLeft(title, f.X + inset);
			System.Windows.Controls.Canvas.SetTop(title, Math.Max(f.Y + inset, f.Y + f.Height - inset - title.DesiredSize.Height));
			_canvas.Children.Add(title);
		}
		BuildHeader(count);
	}

	private void BuildHeader(int count)
	{
		StackPanel row = new StackPanel
		{
			Orientation = Orientation.Horizontal
		};
		row.Children.Add(new LineIcon
		{
			Kind = "Album",
			Width = 15.0,
			Height = 15.0,
			Foreground = Brushes.White,
			Margin = new Thickness(0.0, 0.0, 7.0, 0.0),
			VerticalAlignment = VerticalAlignment.Center
		});
		_headerText = new TextBlock
		{
			Text = $"对比 · {count} / 9 张",
			Foreground = Brushes.White,
			FontSize = 12.5,
			FontWeight = FontWeights.SemiBold,
			VerticalAlignment = VerticalAlignment.Center
		};
		row.Children.Add(_headerText);
		row.Children.Add(new TextBlock
		{
			Text = "可单独缩放、移动、批注与擦除",
			Foreground = new SolidColorBrush(Color.FromArgb(184, 255, 255, 255)),
			FontSize = 11.0,
			Margin = new Thickness(12.0, 0.0, 12.0, 0.0),
			VerticalAlignment = VerticalAlignment.Center
		});
		Button exit = new Button
		{
			Content = "退出对比",
			Foreground = Brushes.White,
			Background = new SolidColorBrush(Color.FromArgb(38, 255, 255, 255)),
			MinHeight = 32.0,
			Padding = new Thickness(10.0, 3.0, 10.0, 3.0)
		};
		Style? small = _view.TryFindResource("SmallButton") as Style;
		if (small != null)
		{
			exit.Style = small;
		}
		AutomationProperties.SetName(exit, "退出对比");
		exit.Click += delegate
		{
			_view.RequestExit();
		};
		row.Children.Add(exit);
		_header = new Border
		{
			Background = new SolidColorBrush(Color.FromArgb(230, 22, 29, 40)),
			CornerRadius = new CornerRadius(18.0),
			Padding = new Thickness(14.0, 6.0, 8.0, 6.0),
			Child = row
		};
		System.Windows.Controls.Canvas.SetTop(_header, 12.0);
		_canvas.Children.Add(_header);
	}
}
