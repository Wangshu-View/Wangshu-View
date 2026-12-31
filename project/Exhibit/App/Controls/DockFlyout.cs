using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using OverlayCanvas = System.Windows.Controls.Canvas;

namespace Exhibit.App.Controls;

/// <summary>An in-window, independently toggleable overlay. All dock surfaces share
/// the same Canvas, so albums, menus and capture tools can cover one another.</summary>
public sealed class DockFlyout : Decorator
{
    private static int _front;
    private OverlayCanvas? _host;
    public static readonly DependencyProperty IsOpenProperty=DependencyProperty.Register(nameof(IsOpen),typeof(bool),typeof(DockFlyout),new PropertyMetadata(false,OpenChanged));
    public bool IsOpen { get=>(bool)GetValue(IsOpenProperty);set=>SetValue(IsOpenProperty,value); }
    public static readonly DependencyProperty PlacementTargetProperty=DependencyProperty.Register(nameof(PlacementTarget),typeof(FrameworkElement),typeof(DockFlyout),new PropertyMetadata(null,(sender,_)=>((DockFlyout)sender).Reposition()));
    public FrameworkElement? PlacementTarget { get=>(FrameworkElement?)GetValue(PlacementTargetProperty);set=>SetValue(PlacementTargetProperty,value); }
    public PlacementMode Placement { get;set; }=PlacementMode.Top;
    public double VerticalOffset { get;set; }=-6;
    public bool CenterVertically { get;set; }
    public double BottomClearance { get;set; }
    public bool FallbackToRight { get;set; }
    public event EventHandler? Opened;
    public event EventHandler? Closed;
    public DockFlyout()
    {
        Visibility=Visibility.Collapsed;
        Loaded+=(_,_)=>{_host=VisualTreeHelper.GetParent(this) as OverlayCanvas;if(_host is not null)_host.SizeChanged+=HostResized;Reposition();};
        Unloaded+=(_,_)=>{if(_host is not null)_host.SizeChanged-=HostResized;_host=null;};
        SizeChanged+=(_,_)=>Reposition();
        PreviewMouseDown+=(_,_)=>BringForward();PreviewTouchDown+=(_,_)=>BringForward();
    }
    private static void OpenChanged(DependencyObject sender,DependencyPropertyChangedEventArgs args)
    {
        var flyout=(DockFlyout)sender;flyout.Visibility=(bool)args.NewValue?Visibility.Visible:Visibility.Collapsed;
        if((bool)args.NewValue){flyout.BringForward();flyout.Reposition();flyout.Opened?.Invoke(flyout,EventArgs.Empty);}
        else flyout.Closed?.Invoke(flyout,EventArgs.Empty);
    }
    public void BringForward()=>Panel.SetZIndex(this,Interlocked.Increment(ref _front));
    private void HostResized(object sender,SizeChangedEventArgs args)=>Reposition();
    public void Reposition()
    {
        var host=VisualTreeHelper.GetParent(this) as OverlayCanvas;
        if(!IsOpen||host is null||PlacementTarget is null||host.ActualWidth<=0||host.ActualHeight<=0)return;
        var origin=PlacementTarget.TranslatePoint(new Point(),host);
        var height=ActualHeight>0?ActualHeight:DesiredSize.Height;
        var width=ActualWidth>0?ActualWidth:Width;
        if(!double.IsFinite(width)||!double.IsFinite(height))return;
        var maxX=Math.Max(8,host.ActualWidth-width-8);
        var placement=Placement;
        var bottomLimit=host.ActualHeight-8-BottomClearance;
        if(FallbackToRight && placement==PlacementMode.Bottom &&
           origin.Y+PlacementTarget.ActualHeight+VerticalOffset+height>bottomLimit)
            placement=PlacementMode.Right;
        var x=Math.Clamp(placement==PlacementMode.Right?origin.X+PlacementTarget.ActualWidth+8:origin.X,8,maxX);
        var desiredY=CenterVertically?(host.ActualHeight-height)/2:placement switch
        {
            PlacementMode.Bottom => origin.Y+PlacementTarget.ActualHeight+VerticalOffset,
            PlacementMode.Right => origin.Y+PlacementTarget.ActualHeight-height,
            _ => origin.Y-height+VerticalOffset
        };
        var y=Math.Clamp(desiredY,8,Math.Max(8,bottomLimit-height));
        if(OverlayCanvas.GetLeft(this)!=x)OverlayCanvas.SetLeft(this,x);
        if(OverlayCanvas.GetTop(this)!=y)OverlayCanvas.SetTop(this,y);
    }
}
