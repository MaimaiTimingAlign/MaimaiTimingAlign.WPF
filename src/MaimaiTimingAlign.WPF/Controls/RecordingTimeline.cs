using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using MaimaiTimingAlign.Core;

namespace MaimaiTimingAlign.WPF;

public sealed class RecordingTimeline : FrameworkElement
{
    private const double Padding = 36;
    private static readonly Brush Track = BrushFor(0xE2E9ED);
    private static readonly Brush Search = BrushFor(0x7FCCDC);
    private static readonly Brush Insert = BrushFor(0x83CDAA);
    private static readonly Brush Outside = BrushFor(0xEA9BA9);
    private static readonly Brush Preview = BrushFor(0xDA931F);
    private static readonly Brush Marker = BrushFor(0x775583);
    private WorkspaceViewModel? workspace;
    private long position;
    private double zoom;
    internal long PlayheadUs => position;

    internal event Action<long>? Seek;
    internal event Action<Candidate>? Select;

    internal void Update(WorkspaceViewModel model, long playhead, double scale)
    {
        workspace = model;
        position = playhead;
        zoom = scale;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (workspace?.Video is not { } video || ActualWidth <= Padding * 2) return;
        var duration = video.Info.DurationUs;
        var ink = (Brush)GetValue(System.Windows.Documents.TextElement.ForegroundProperty);
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        var full = new Interval(0, duration);
        Band(Track, full, 26, 22);
        Band(Track, full, 53, 22);
        Band(Search, Interval.Resolve(workspace.VideoRange, duration), 26, 22);
        if (workspace.Insertion is { } insertion) Band(workspace.Fits ? Insert : Outside, insertion, 53, 22);
        if (workspace.PreviewWindow is { } preview) Band(Preview, preview, 43, 5);

        var candidates = workspace.Analysis?.Candidates ?? [];
        for (var index = 0; index < candidates.Length; index++)
        {
            var candidate = candidates[index];
            var x = X(candidate.VideoStartUs, duration);
            var chosen = !workspace.Manual && workspace.Candidate == candidate;
            dc.DrawRoundedRectangle(chosen ? Brushes.DarkSlateBlue : Marker, null, new Rect(x - 9, 3, 18, 19), 4, 4);
            Label((index + 1).ToString(CultureInfo.InvariantCulture), x, 5, Brushes.White);
            dc.DrawLine(new Pen(chosen ? ink : Marker, 1), new Point(x, 22), new Point(x, 75));
        }

        var cursor = X(position, duration);
        dc.DrawLine(new Pen(ink, 2), new Point(cursor, 24), new Point(cursor, 76));
        var ticks = Math.Min(Math.Clamp((int)(5 * zoom), 5, 40), Math.Max(2, (int)((ActualWidth - 2 * Padding) / 81)));
        for (var index = 0; index <= ticks; index++)
        {
            var stamp = (long)(duration * (index / (double)ticks));
            Label(Timing.Format(stamp, zoom >= 4), X(stamp, duration), 81, ink);
        }
        return;

        void Band(Brush brush, Interval range, double top, double height)
        {
            var start = X(range.StartUs, duration);
            var end = X(range.EndUs, duration);
            if (end > start) dc.DrawRoundedRectangle(brush, null, new Rect(start, top, end - start, height), 3, 3);
        }

        void Label(string value, double center, double top, Brush brush)
        {
            var text = new FormattedText(value, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                new Typeface("Segoe UI"), 11, brush, VisualTreeHelper.GetDpi(this).PixelsPerDip);
            dc.DrawText(text, new Point(center - text.Width / 2, top));
        }
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (workspace?.Video is not { } video || ActualWidth <= Padding * 2) return;
        var point = e.GetPosition(this);
        var duration = video.Info.DurationUs;
        var hit = point.Y <= 24 ? workspace.Analysis?.Candidates.MinBy(candidate => Math.Abs(X(candidate.VideoStartUs, duration) - point.X)) : null;
        if (hit is not null && Math.Abs(X(hit.VideoStartUs, duration) - point.X) <= 10) Select?.Invoke(hit);
        else Seek?.Invoke((long)Math.Round(Math.Clamp((point.X - Padding) / (ActualWidth - 2 * Padding), 0, 1) * duration));
        e.Handled = true;
    }

    private double X(long us, long duration) => Padding + Math.Clamp(us / (double)duration, 0, 1) * (ActualWidth - 2 * Padding);

    private static Brush BrushFor(int rgb)
    {
        var brush = new SolidColorBrush(Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
        brush.Freeze();
        return brush;
    }
}

internal sealed class CoverageStrip : FrameworkElement
{
    public required Interval Range { get; init; }
    public required Interval[] Segments { get; init; }

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.Gainsboro, null, new Rect(RenderSize));
        if (Range.DurationUs <= 0) return;
        foreach (var segment in Segments)
        {
            var start = Math.Clamp((segment.StartUs - Range.StartUs) / (double)Range.DurationUs, 0, 1) * ActualWidth;
            var end = Math.Clamp((segment.EndUs - Range.StartUs) / (double)Range.DurationUs, 0, 1) * ActualWidth;
            if (end > start) dc.DrawRectangle(Brushes.MediumSeaGreen, null, new Rect(start, 0, end - start, ActualHeight));
        }
    }
}
