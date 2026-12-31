using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Exhibit.App.Controls;

/// <summary>The entire selector is a touch target. The marker follows the pointer
/// continuously; the release mode changes only after lifting the finger.</summary>
public sealed class CaptureModeSelector : RangeBase
{
    private TranslateTransform? _marker;
    private TouchDevice? _touch;
    private bool _dragging;
    private double _position, _grabOffset;
    static CaptureModeSelector() => ValueProperty.OverrideMetadata(typeof(CaptureModeSelector),new FrameworkPropertyMetadata(0d,null,(_,value)=>Math.Clamp(Math.Round((double)value,MidpointRounding.AwayFromZero),0,2)));
    public CaptureModeSelector()
    {
        Minimum=0;Maximum=2;SmallChange=1;LargeChange=1;Focusable=true;
        Stylus.SetIsPressAndHoldEnabled(this,false);Stylus.SetIsFlicksEnabled(this,false);
        SizeChanged+=(_,_)=>MoveMarker(Value,false);
        IsVisibleChanged+=(_,e)=>{if(!(bool)e.NewValue)CancelDrag();};
        IsEnabledChanged+=(_,_)=>{if(!IsEnabled)CancelDrag();};
        Unloaded+=(_,_)=>CancelDrag();
    }
    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        if(GetTemplateChild("PART_Marker") is FrameworkElement marker)
        { _marker=new TranslateTransform();marker.RenderTransform=_marker; }
        MoveMarker(Value,false);
    }
    protected override void OnValueChanged(double oldValue,double newValue)
    { base.OnValueChanged(oldValue,newValue);if(!_dragging)MoveMarker(newValue,true); }
    private void MoveMarker(double position,bool animate)
    {
        if(_marker is null)return;
        var target=ActualWidth/6+Math.Clamp(position,0,2)*ActualWidth/3-10;
        var previous=_marker.X;_marker.BeginAnimation(TranslateTransform.XProperty,null);_marker.X=target;
        if(animate&&SystemParameters.ClientAreaAnimation&&Preferences.PresentationSettings.Current.InterfaceTransitions)
            _marker.BeginAnimation(TranslateTransform.XProperty,new DoubleAnimation(previous,target,TimeSpan.FromMilliseconds(100))
            {EasingFunction=new QuadraticEase{EasingMode=EasingMode.EaseOut},FillBehavior=FillBehavior.Stop});
    }
    private void BeginDrag(Point point)
    {
        var center=ActualWidth/6+Value*ActualWidth/3;
        // Grabbing near the marker preserves the contact offset, so a fingertip
        // does not make it jump. A tap elsewhere still selects that position.
        _grabOffset=Math.Abs(point.X-center)<=18?point.X-center:0;
        Follow(point);
    }
    private void Follow(Point point)
    { _position=Math.Clamp((point.X-_grabOffset-ActualWidth/6)/Math.Max(1,ActualWidth/3),0,2);MoveMarker(WithDetent(_position),false); }
    // Moderate, smooth resistance close to each stop; the slope stays positive
    // and returns to one at the edge, so the marker always follows the hand.
    private static double WithDetent(double position)
    {
        var stop=Math.Round(position,MidpointRounding.AwayFromZero);var delta=position-stop;
        const double radius=.42, strength=.70;
        var distance=Math.Abs(delta)/radius;
        if(distance>=1)return position;
        var influence=1-distance*distance;
        return stop+delta*(1-strength*influence*influence);
    }
    private void Commit()
    {
        _dragging=false;
        SetCurrentValue(ValueProperty,Math.Round(_position,MidpointRounding.AwayFromZero));
        MoveMarker(Value,true);
    }
    private void CancelDrag()
    {
        _dragging=false;
        var touch=_touch;_touch=null;
        if(touch is not null)ReleaseTouchCapture(touch);
        if(IsMouseCaptured)ReleaseMouseCapture();
        MoveMarker(Value,false);
    }
    protected override void OnTouchDown(TouchEventArgs e)
    {
        if(_touch is null&&!_dragging)
        { Focus();_dragging=CaptureTouch(e.TouchDevice);if(_dragging){_touch=e.TouchDevice;BeginDrag(e.GetTouchPoint(this).Position);} }
        e.Handled=true;
    }
    protected override void OnTouchMove(TouchEventArgs e)
    { if(_dragging&&e.TouchDevice==_touch)Follow(e.GetTouchPoint(this).Position);e.Handled=true; }
    protected override void OnTouchUp(TouchEventArgs e)
    {
        if(e.TouchDevice==_touch)
        { Follow(e.GetTouchPoint(this).Position);Commit();_touch=null;ReleaseTouchCapture(e.TouchDevice); }
        e.Handled=true;
    }
    protected override void OnLostTouchCapture(TouchEventArgs e)
    { if(e.TouchDevice==_touch)CancelDrag();base.OnLostTouchCapture(e); }
    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        if(_touch is null){Focus();_dragging=CaptureMouse();if(_dragging)BeginDrag(e.GetPosition(this));}
        e.Handled=true;
    }
    protected override void OnMouseMove(MouseEventArgs e)
    { if(_dragging&&_touch is null&&e.LeftButton==MouseButtonState.Pressed)Follow(e.GetPosition(this)); }
    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if(_dragging&&_touch is null){Follow(e.GetPosition(this));Commit();ReleaseMouseCapture();}
        e.Handled=true;
    }
    protected override void OnLostMouseCapture(MouseEventArgs e)
    { if(_touch is null&&_dragging)CancelDrag();base.OnLostMouseCapture(e); }
    protected override void OnKeyDown(KeyEventArgs e)
    {
        var value=e.Key switch {Key.Left=>Value-1,Key.Right=>Value+1,Key.Home=>0,Key.End=>2,_=>double.NaN};
        if(double.IsNaN(value)){base.OnKeyDown(e);return;}
        SetCurrentValue(ValueProperty,Math.Clamp(value,0,2));e.Handled=true;
    }
    protected override AutomationPeer OnCreateAutomationPeer()=>new SelectorPeer(this);
    private sealed class SelectorPeer(CaptureModeSelector owner) : RangeBaseAutomationPeer(owner)
    {
        protected override string GetClassNameCore()=>nameof(CaptureModeSelector);
        protected override AutomationControlType GetAutomationControlTypeCore()=>AutomationControlType.Slider;
    }
}
