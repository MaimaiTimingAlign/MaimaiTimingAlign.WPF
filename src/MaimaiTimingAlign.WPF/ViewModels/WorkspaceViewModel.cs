using System.ComponentModel;
using MaimaiTimingAlign.Core;

namespace MaimaiTimingAlign.WPF;

internal sealed class WorkspaceViewModel : INotifyPropertyChanged
{
    public LocalMedia? Video { get; set; }
    public LocalMedia? Source { get; set; }
    public Selection VideoRange { get; set; } = new();
    public Selection SourceRange { get; set; } = new();
    public string Algorithm { get; set; } = "combined";
    public AnalysisResult? Analysis { get; set; }
    public Candidate? Candidate { get; set; }
    public bool Manual { get; set; }
    public long ManualStartUs { get; set; }
    public long OffsetUs { get; set; }
    public double LiveGain { get; set; } = 1;
    public double SourceGain { get; set; } = 1;
    public bool LiveMuted { get; set; }
    public bool SourceMuted { get; set; }
    public bool Confirmed { get; set; }
    public double AnalysisProgress { get; set; }
    public double ExportProgress { get; set; }
    public string AnalysisStatus { get; set; } = "";
    public string ExportStatus { get; set; } = "";
    public string PreviewStatus { get; set; } = "";
    public Interval? PreviewWindow { get; set; }

    public bool HasMedia => Video is not null && Source is not null;
    public long? BaseStartUs => Manual ? ManualStartUs : Candidate?.VideoStartUs;
    public Interval? ResolvedSource => Source is null ? null : Interval.Resolve(SourceRange, Source.Info.DurationUs);
    private long? AlignedStartUs => BaseStartUs + OffsetUs;
    private Interval? AudibleSource => AlignedStartUs is long start ? ResolvedSource?.TrimBeforeRecording(start) : null;
    public Interval? Insertion => AlignedStartUs is long start && AudibleSource is { } audible
        ? new(Math.Max(0, start), Math.Max(0, start) + audible.DurationUs) : null;
    public bool Fits => Video is not null && AlignedStartUs is long start && ResolvedSource?.CanPlaceAt(start, Video.Info.DurationUs) == true;
    public MixSettings? Mix => Fits && Video is not null && Source is not null && AlignedStartUs is long start
        ? new(Video, Source, start, SourceRange, EffectiveLiveGain, EffectiveSourceGain) : null;
    public double EffectiveLiveGain => LiveMuted ? 0 : LiveGain;
    public double EffectiveSourceGain => SourceMuted ? 0 : SourceGain;
    public string PlacementText => Insertion is { } insertion && AudibleSource is { } source
        ? $"录像混音区间：{Describe(insertion)}\n实际使用的音源：{Describe(source)}"
        : "请选择候选，或用手动模式指定插入点。";
    public string FitWarning => Insertion is not null && !Fits ? "音源选区无法完整放入录像。请调整落点或缩短音源选区。" : "";
    public string ExportSummary => $"录像：{Video?.Info.Name} · {Timing.Format(Video?.Info.DurationUs ?? 0)}\n音源：{Source?.Info.Name}\n{PlacementText}\n现场原声：{GainLabel(EffectiveLiveGain)}　 音源：{GainLabel(EffectiveSourceGain)}";

    public event PropertyChangedEventHandler? PropertyChanged;
    public void Refresh() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));

    public static string Describe(Interval range) => $"{Timing.Format(range.StartUs)} – {Timing.Format(range.EndUs)}";
    public static string GainLabel(double gain) => gain == 0 ? "静音" : $"{gain:0.##}× ({20 * Math.Log10(gain):+0.0;-0.0;0.0} dB)";

    public void InvalidateAnalysis()
    {
        Analysis = null;
        Candidate = null;
        OffsetUs = 0;
        AnalysisStatus = "";
        AnalysisProgress = 0;
    }

    // The Web client uses two seconds of original footage around boundary checkpoints.
    public (long Start, long Duration) GetPreviewWindow(string checkpoint, long playhead, long duration)
    {
        var insertion = Insertion!;
        var videoDuration = Video!.Info.DurationUs;
        var mixed = Math.Min(duration, insertion.DurationUs);
        if (checkpoint == "current") return (Math.Min(playhead, videoDuration - 1), duration);
        if (checkpoint == "late")
        {
            var end = Math.Min(videoDuration, insertion.EndUs + 2_000_000);
            var start = Math.Max(insertion.EndUs - mixed, end - 30_000_000);
            return (start, end - start);
        }
        var early = Math.Max(0, insertion.StartUs - 2_000_000);
        return (early, Math.Min(30_000_000, insertion.StartUs - early + mixed));
    }
}
