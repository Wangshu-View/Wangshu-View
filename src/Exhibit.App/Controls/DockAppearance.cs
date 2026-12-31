using System.ComponentModel;
using System.Windows;
using Exhibit.App.Preferences;
namespace Exhibit.App.Controls;
public sealed class DockAppearance : INotifyPropertyChanged
{
    public static DockAppearance Instance { get; }=new();
    private DockAppearance()=>PresentationSettings.Changed+=()=>PropertyChanged?.Invoke(this,new PropertyChangedEventArgs(nameof(BackgroundVisibility)));
    public Visibility BackgroundVisibility=>PresentationSettings.Current.SelectionBackground?Visibility.Visible:Visibility.Collapsed;
    public event PropertyChangedEventHandler? PropertyChanged;
}
