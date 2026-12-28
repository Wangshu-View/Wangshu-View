using System.ComponentModel;
using System.Windows;
using Exhibit.App.Preferences;

namespace Exhibit.App.Controls;

public sealed class DockAppearance : INotifyPropertyChanged
{
	public static DockAppearance Instance { get; } = new DockAppearance();

	public Visibility BackgroundVisibility
	{
		get
		{
			if (PresentationSettings.Current.SelectionBackground)
			{
				return (Visibility)0;
			}
			return (Visibility)2;
		}
	}

	public event PropertyChangedEventHandler? PropertyChanged;

	private DockAppearance()
	{
		PresentationSettings.Changed += () =>
		{
			PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("BackgroundVisibility"));
		};
	}
}
