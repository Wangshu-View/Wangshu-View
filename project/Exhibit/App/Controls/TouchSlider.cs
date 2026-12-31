using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace Exhibit.App.Controls;

// Own the contact before the enclosing ScrollViewer starts a pan.
public sealed class TouchSlider : Slider
{
    private TouchDevice? _contact;
    private double _grabOffset;

    protected override void OnPreviewTouchDown(TouchEventArgs e)
    {
        base.OnPreviewTouchDown(e);
        if (e.Handled || Template.FindName("PART_Track", this) is not Track track) return;
        e.Handled = true;
        if (_contact is not null || !e.TouchDevice.Capture(this)) return;

        _contact = e.TouchDevice;
        var point = e.GetTouchPoint(track).Position;
        var thumb = track.Thumb;
        var center = thumb.TranslatePoint(new Point(thumb.ActualWidth / 2, thumb.ActualHeight / 2), track);
        _grabOffset = Math.Abs(point.X - center.X) <= thumb.ActualWidth / 2 ? point.X - center.X : 0;
        thumb.RaiseEvent(new DragStartedEventArgs(_grabOffset, 0) { RoutedEvent = Thumb.DragStartedEvent });
        UpdateValue(track, point);
    }

    protected override void OnPreviewTouchMove(TouchEventArgs e)
    {
        base.OnPreviewTouchMove(e);
        if (e.TouchDevice != _contact) return;
        e.Handled = true;
        if (Template.FindName("PART_Track", this) is Track track)
            UpdateValue(track, e.GetTouchPoint(track).Position);
    }

    private void UpdateValue(Track track, Point point)
    {
        var travel = track.ActualWidth - track.Thumb.ActualWidth;
        if (travel <= 0) return;
        // Layout may not have repositioned the thumb since the last touch packet.
        var fraction = Math.Clamp((point.X - _grabOffset - track.Thumb.ActualWidth / 2) / travel, 0, 1);
        if (IsDirectionReversed) fraction = 1 - fraction;
        var value = Minimum + fraction * (Maximum - Minimum);
        if (IsSnapToTickEnabled && TickFrequency > 0)
            value = Minimum + Math.Round((value - Minimum) / TickFrequency) * TickFrequency;
        SetCurrentValue(ValueProperty, Math.Clamp(value, Minimum, Maximum));
    }

    protected override void OnPreviewTouchUp(TouchEventArgs e)
    {
        base.OnPreviewTouchUp(e);
        if (e.TouchDevice != _contact) return;
        e.Handled = true;
        e.TouchDevice.Capture(null);
    }

    protected override void OnLostTouchCapture(TouchEventArgs e)
    {
        base.OnLostTouchCapture(e);
        if (e.TouchDevice != _contact) return;
        _contact = null;
        if (Template.FindName("PART_Track", this) is Track track)
            track.Thumb.RaiseEvent(new DragCompletedEventArgs(0, 0, false) { RoutedEvent = Thumb.DragCompletedEvent });
    }
}
