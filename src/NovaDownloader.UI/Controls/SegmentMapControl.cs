using System.Windows;
using System.Windows.Media;
using NovaDownloader.Core.Models;

namespace NovaDownloader.UI.Controls;

/// <summary>
/// Renders a live visual segment map bar showing each parallel worker's progress
/// and dynamic work-stealing splits across the target file.
/// </summary>
public sealed class SegmentMapControl : FrameworkElement
{
    public static readonly DependencyProperty TaskProperty =
        DependencyProperty.Register(nameof(Task), typeof(DownloadTask), typeof(SegmentMapControl),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public DownloadTask? Task
    {
        get => (DownloadTask?)GetValue(TaskProperty);
        set => SetValue(TaskProperty, value);
    }

    private static readonly Brush TrackBrush = new SolidColorBrush(Color.FromRgb(0x13, 0x16, 0x1E));
    private static readonly Brush CompletedBrush = new SolidColorBrush(Color.FromRgb(0x10, 0xB9, 0x81));
    private static readonly Brush ActiveBrush = new SolidColorBrush(Color.FromRgb(0x22, 0xD3, 0xEE));
    private static readonly Brush PausedBrush = new SolidColorBrush(Color.FromRgb(0xF5, 0x9E, 0x0B));
    private static readonly Brush FailedBrush = new SolidColorBrush(Color.FromRgb(0xEF, 0x44, 0x44));
    private static readonly Pen DividerPen = new(new SolidColorBrush(Color.FromRgb(0x0B, 0x0D, 0x13)), 1.0);
    private static readonly Pen BorderPen = new(new SolidColorBrush(Color.FromRgb(0x26, 0x2B, 0x38)), 1.0);

    public void Refresh() => InvalidateVisual();

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth;
        double h = ActualHeight;
        if (w <= 2 || h <= 2) return;

        var rect = new Rect(0, 0, w, h);
        dc.DrawRoundedRectangle(TrackBrush, BorderPen, rect, 3, 3);

        var task = Task;
        if (task == null || task.TotalBytes <= 0 || task.Segments.Count == 0)
            return;

        double total = task.TotalBytes;
        List<DownloadSegment> snapshot;
        try
        {
            snapshot = task.Segments.OrderBy(s => s.StartOffset).ToList();
        }
        catch
        {
            return;
        }

        foreach (var seg in snapshot)
        {
            double x0 = Math.Clamp(seg.StartOffset / total * w, 0, w);
            double x1 = Math.Clamp(seg.CurrentOffset / total * w, x0, w);
            if (x1 > x0)
            {
                var brush = seg.Status switch
                {
                    SegmentStatus.Completed => CompletedBrush,
                    SegmentStatus.Downloading => ActiveBrush,
                    SegmentStatus.Failed => FailedBrush,
                    SegmentStatus.Paused => PausedBrush,
                    _ => ActiveBrush
                };
                dc.DrawRectangle(brush, null, new Rect(x0, 1, Math.Max(1.0, x1 - x0), Math.Max(1.0, h - 2)));
            }

            if (x0 > 1.0 && x0 < w - 1.0)
            {
                dc.DrawLine(DividerPen, new Point(x0, 1), new Point(x0, h - 1));
            }
        }
    }
}
