using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace ChatAvi;

public sealed partial class RelayWindow
{
    private PreviewSize _previewSize;
    private bool _previewSizeChanged;

    private void BindPreviewDivider()
    {
        Workspace.SizeChanged += (_, e) => ArrangePreview(e.NewSize.Width, e.NewSize.Height);
        PreviewHandle.ResizeRequested += ResizePreview;
        PreviewHandle.ResizeCompleted += () =>
        {
            if (!_closing && _previewSizeChanged) SaveSettings();
        };
    }

    private void ResizePreview(double? requested)
    {
        double width = Workspace.ActualWidth, height = Workspace.ActualHeight;
        if (_closing || width <= 0 || height <= 0) return;
        bool stacked = PreviewSize.IsStacked(width);
        var next = _previewSize.WithSize(stacked, requested);
        if (requested != null)
            next = next.WithSize(stacked, Math.Round(next.Resolve(width, height)));
        if (next == _previewSize) return;
        _previewSize = next;
        _previewSizeChanged = true;
        ArrangePreview(width, height);
    }

    private void ArrangePreview(double width, double height)
    {
        if (width <= 0 || height <= 0) return;
        bool stacked = PreviewSize.IsStacked(width);
        double extent = _previewSize.Resolve(width, height);
        ClearLabel.Visibility = VisibleIf(stacked || extent >= 290);
        Grid.SetColumn(PreviewPane, stacked ? 0 : 1);
        Grid.SetRow(PreviewPane, stacked ? 1 : 0);
        Grid.SetColumn(PreviewHandle, stacked ? 0 : 1);
        Grid.SetRow(PreviewHandle, stacked ? 1 : 0);
        PreviewPane.BorderThickness = stacked ? new Thickness(0, 1, 0, 0) : new Thickness(1, 0, 0, 0);
        Workspace.ColumnDefinitions[1].Width = new GridLength(stacked ? 0 : extent);
        Workspace.RowDefinitions[1].Height = new GridLength(stacked ? extent : 0);
        PreviewHandle.ArrangeEdge(stacked, extent);
    }
}
