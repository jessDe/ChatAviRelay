using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace ChatAvi;

/// <summary>Draggable leading edge of the preview, on the right or below the editor.</summary>
public sealed class PreviewDivider : UserControl
{
    private readonly Border _grip = new() { CornerRadius = new CornerRadius(2) };
    private uint? _pointer;
    private double _origin, _extent;
    private bool? _stacked;

    internal event Action<double?>? ResizeRequested;
    internal event Action? ResizeCompleted;

    public PreviewDivider()
    {
        // Keep the entire edge easy to grab without drawing a thick rule.
        var surface = new Grid { Background = new SolidColorBrush(Colors.Transparent) };
        surface.Children.Add(_grip);
        Content = surface;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;
        UseSystemFocusVisuals = true;
        _grip.Background = Foreground;
        _grip.Opacity = .4;
        PointerEntered += (_, _) => _grip.Opacity = .9;
        PointerExited += (_, _) => { if (_pointer == null) _grip.Opacity = .4; };
        PointerPressed += BeginDrag;
        PointerMoved += (_, args) =>
        {
            if (_pointer != args.Pointer.PointerId) return;
            ResizeRequested?.Invoke(_origin - Coordinate(args));
            args.Handled = true;
        };
        PointerReleased += (_, args) =>
        {
            if (_pointer != args.Pointer.PointerId) return;
            ReleasePointerCapture(args.Pointer);
            EndDrag();
            args.Handled = true;
        };
        PointerCaptureLost += (_, args) => { if (_pointer == args.Pointer.PointerId) EndDrag(); };
        PointerCanceled += (_, args) => { if (_pointer == args.Pointer.PointerId) EndDrag(); };
        DoubleTapped += (_, args) => { ResizeOnce(null); args.Handled = true; };
        KeyDown += ResizeWithKeyboard;
    }

    internal void ArrangeEdge(bool stacked, double extent)
    {
        _extent = extent;
        if (_stacked == stacked) return;
        if (_pointer != null)
        {
            ReleasePointerCaptures();
            EndDrag();
        }
        _stacked = stacked;
        ProtectedCursor = InputSystemCursor.Create(stacked ? InputSystemCursorShape.SizeNorthSouth : InputSystemCursorShape.SizeWestEast);
        HorizontalAlignment = stacked ? HorizontalAlignment.Stretch : HorizontalAlignment.Left;
        VerticalAlignment = stacked ? VerticalAlignment.Top : VerticalAlignment.Stretch;
        Width = stacked ? double.NaN : 12;
        Height = stacked ? 12 : double.NaN;
        _grip.Width = stacked ? 40 : 3;
        _grip.Height = stacked ? 3 : 40;
    }

    private double Coordinate(PointerRoutedEventArgs args)
    {
        // Use the window coordinate system. The divider itself moves during the drag.
        var point = args.GetCurrentPoint(null).Position;
        return _stacked == true ? point.Y : point.X;
    }

    private void BeginDrag(object sender, PointerRoutedEventArgs args)
    {
        if (_pointer != null || !args.GetCurrentPoint(this).Properties.IsLeftButtonPressed ||
            !CapturePointer(args.Pointer)) return;
        _pointer = args.Pointer.PointerId;
        _origin = _extent + Coordinate(args);
        _grip.Opacity = 1;
        args.Handled = true;
    }

    private void EndDrag()
    {
        if (_pointer == null) return;
        _pointer = null;
        _grip.Opacity = .4;
        ResizeCompleted?.Invoke();
    }

    private void ResizeWithKeyboard(object sender, KeyRoutedEventArgs args)
    {
        if (args.Key == VirtualKey.Home) ResizeOnce(null);
        else if (args.Key == (_stacked == true ? VirtualKey.Up : VirtualKey.Left)) ResizeOnce(_extent + 16);
        else if (args.Key == (_stacked == true ? VirtualKey.Down : VirtualKey.Right)) ResizeOnce(_extent - 16);
        else return;
        args.Handled = true;
    }

    private void ResizeOnce(double? extent)
    {
        ResizeRequested?.Invoke(extent);
        ResizeCompleted?.Invoke();
    }
}
