using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using MaimaiTimingAlign.Core;

namespace MaimaiTimingAlign.WPF;

public partial class RangeEditor : UserControl
{
    private long duration;
    private Selection selection = new();
    private bool updating;

    internal Func<long>? GetPlayhead { get; set; }
    internal event Action<Selection>? Changed;

    public RangeEditor() => InitializeComponent();

    internal void Open(long durationUs, Selection? initial = null)
    {
        duration = durationUs;
        selection = initial ?? new();
        Error.Text = "";
        Refresh();
    }

    private void Refresh()
    {
        var start = selection.StartUs ?? 0;
        var end = selection.EndUs ?? duration;
        updating = true;
        Start.Text = Timing.Format(start);
        End.Text = Timing.Format(end);
        StartSlider.Maximum = EndSlider.Maximum = duration;
        StartSlider.Value = start;
        EndSlider.Value = end;
        Length.Text = $"选区时长 {Timing.Format(end - start)}";
        updating = false;
    }

    private void Apply(Selection value)
    {
        Error.Text = "";
        var changed = value != selection;
        selection = value;
        Refresh();
        if (changed) Changed?.Invoke(value);
    }

    private void SetBoundary(bool start, long value, long gap)
    {
        if (duration <= 0) return;
        if (start)
            Apply(selection with { StartUs = Math.Clamp(value, 0, Math.Max(0, (selection.EndUs ?? duration) - gap)) });
        else
        {
            var end = Math.Clamp(value, Math.Min(duration, (selection.StartUs ?? 0) + gap), duration);
            Apply(selection with { EndUs = end == duration ? null : end });
        }
    }

    private void Reset(object sender, RoutedEventArgs e) => Apply(new());

    private void FromPlayhead(object sender, RoutedEventArgs e) =>
        SetBoundary((string)((Button)sender).Tag == "start", GetPlayhead?.Invoke() ?? 0, 1_000);

    private void Slide(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (updating || duration <= 0) return;
        var value = e.NewValue >= duration ? duration : (long)Math.Round(e.NewValue / 100_000) * 100_000;
        SetBoundary((string)((Slider)sender).Tag == "start", value, 100_000);
    }

    private void CommitOnBlur(object sender, KeyboardFocusChangedEventArgs e) => Commit((TextBox)sender);

    private void CommitOnEnter(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        Commit((TextBox)sender);
        e.Handled = true;
    }

    private void Commit(TextBox box)
    {
        var start = (string)box.Tag == "start";
        if (box.Text == Timing.Format(start ? selection.StartUs ?? 0 : selection.EndUs ?? duration)) return;
        if (Timing.Parse(box.Text, out var time)) SetBoundary(start, time, 1_000);
        else
        {
            Refresh();
            Error.Text = "时间格式无效：请输入 MM:SS.mmm 或秒数。";
        }
    }
}
