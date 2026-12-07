using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using MaimaiTimingAlign.Core;
using Microsoft.Win32;
using MediaPlayer = LibVLCSharp.Shared.MediaPlayer;

namespace MaimaiTimingAlign.WPF;

public partial class MainWindow : Window
{
    private static readonly double[] ZoomLevels = [1, 1.5, 2, 3, 4, 6, 8, 12, 16];
    private readonly WorkspaceViewModel model = new();
    private readonly HashSet<Task> pending = [];
    private readonly DispatcherTimer timer;
    private static App DesktopApp => (App)Application.Current;
    private static MediaProcessor Processor => DesktopApp.Processor;
    private CancellationTokenSource? videoLoad, sourceLoad, analysis, preview, export;
    private MediaPlayer? previewAudio;
    private PreviewFile? previewFile;
    private readonly Stopwatch previewSync = new();
    private (string Checkpoint, long Start, long Duration)? lastPreview;
    private string? exportedPath;
    private int zoom;
    private bool ready, updating, enteredAlignment, closing, canClose;

    public MainWindow()
    {
        InitializeComponent();
        DataContext = model;
        VideoRange.GetPlayhead = () => VideoDeck.PositionUs;
        SourceRange.GetPlayhead = () => SourceDeck.PositionUs;
        EditRange.GetPlayhead = () => EditDeck.PositionUs;
        EditRange.Changed += value => editSelection = value;
        VideoRange.Changed += value => { model.VideoRange = value; InvalidateAnalysis(); };
        SourceRange.Changed += value => { model.SourceRange = value; InvalidateAnalysis(); };
        VideoDeck.UserInteraction += () => StopPreview();
        VideoDeck.PlaybackFailed += () => StopPreview("录像播放器出错，试听已停止。");
        SourceDeck.UserInteraction += () => StopPreview();
        Timeline.Seek += SeekVideo;
        Timeline.Select += PickCandidate;
        Algorithm.SelectedIndex = 0;
        timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(33) };
        timer.Tick += Tick;
        timer.Start();
        ready = true;
        UpdateTuneInputs();
        RebuildCandidates();
        Refresh();
        Loaded += StartDraftSession;
    }

    private void MonitorChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!ready || e.OriginalSource != MonitorTabs) return;
        var showSource = SourceMonitor.IsSelected;
        if (showSource)
        {
            StopPreview();
            VideoDeck.Pause();
        }
        else SourceDeck.Pause();
        VideoMonitorPanel.Visibility = Visible(!showSource);
        SourceMonitorPanel.Visibility = Visible(showSource);
    }

    private void ChooseMedia(object sender, RoutedEventArgs e)
    {
        var isVideo = ReadTag(sender) == "video";
        var dialog = new OpenFileDialog
        {
            Title = isVideo ? "打开手元录像" : "打开音源视频或纯音频",
            Filter = isVideo ? "录像|*.mp4;*.mov;*.mkv;*.webm;*.avi;*.m4v;*.ts|所有文件|*.*"
                : "音视频|*.mp4;*.mov;*.mkv;*.webm;*.mp3;*.wav;*.flac;*.m4a;*.aac;*.ogg;*.opus;*.wma;*.aiff|所有文件|*.*"
        };
        if (dialog.ShowDialog(this) == true) Track(OpenMediaAsync(isVideo, dialog.FileName));
    }

    private void DragMedia(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetData(DataFormats.FileDrop) is string[] { Length: 1 } ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void DropMedia(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] { Length: 1 } files)
            Track(OpenMediaAsync(ReadTag(sender) == "video", files[0]));
        e.Handled = true;
    }

    private void ChooseChartAudio(object sender, RoutedEventArgs e)
    {
        var dialog = new ChartAudioWindow { Owner = this };
        if (dialog.ShowDialog() == true && dialog.DownloadedPath is { } path)
            Track(OpenMediaAsync(false, path, showSourceMonitor: true));
    }

    private async Task OpenMediaAsync(bool isVideo, string path, bool showSourceMonitor = false)
    {
        if (closing) return;
        var status = isVideo ? VideoImportStatus : SourceImportStatus;
        using var request = new CancellationTokenSource();
        if (isVideo) { videoLoad?.Cancel(); videoLoad = request; }
        else { sourceLoad?.Cancel(); sourceLoad = request; }
        status.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        status.Text = "正在探测素材…";
        Refresh();
        try
        {
            var media = await Processor.OpenMediaAsync(path, request.Token);
            request.Token.ThrowIfCancellationRequested();
            if (isVideo && media.Info.VideoIndex is null)
                throw new MediaException("该文件没有可播放的视频轨，封面图片不算视频轨。请选择手元录像。");
            if (showSourceMonitor && media.Info.VideoIndex is null)
                throw new MediaException("下载的音源没有可播放的视频轨。");
            await FinishPreviousEditAsync(request.Token);
            InvalidateAnalysis(refresh: false);
            ShowMedia(isVideo, media, new());
            ClearEditWorkspace();
            if (showSourceMonitor)
            {
                SourceMonitor.IsEnabled = true;
                MonitorTabs.SelectedItem = SourceMonitor;
            }
            if (draftTimer.IsEnabled) SaveDraft();
            status.Text = "";
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (!request.IsCancellationRequested)
            {
                status.SetResourceReference(TextBlock.ForegroundProperty, "SystemFillColorCriticalBrush");
                status.Text = $"打开失败：{Explain(ex)}";
            }
        }
        finally
        {
            if (videoLoad == request) videoLoad = null;
            if (sourceLoad == request) sourceLoad = null;
            if (!closing && model.HasMedia && videoLoad is null && sourceLoad is null && !enteredAlignment && MediaTab.IsSelected)
            {
                enteredAlignment = true;
                Refresh();
                Inspector.SelectedItem = RangeTab;
            }
            UpdateTuneInputs();
            Refresh();
        }
    }

    private void ShowMedia(bool isVideo, LocalMedia media, Selection range)
    {
        if (isVideo)
        {
            model.Video = media;
            model.VideoRange = range;
            model.ManualStartUs = 0;
            VideoRange.Open(media.Info.DurationUs, range);
            VideoDeck.Open(media);
            VideoTitle.Text = "手元录像 · " + media.Info.Name;
            VideoInfo.Text = MediaDescription(media.Info);
            zoom = 0;
            ResizeTimeline();
        }
        else
        {
            model.Source = media;
            model.SourceRange = range;
            SourceRange.Open(media.Info.DurationUs, range);
            SourceDeck.Open(media);
            SourceTitle.Text = "内录音源 · " + media.Info.Name;
            SourceInfo.Text = MediaDescription(media.Info);
        }
    }

    private static string MediaDescription(MediaInfo info)
    {
        var tracks = info.Streams.Where(track => track.Type == "audio" || track.Type == "video" && !track.AttachedPicture)
            .Select(track => track.Type == "audio"
                ? $"音轨 #{track.Index} · {track.Codec} · {track.Channels} 声道 · {track.SampleRate} Hz{(track.Index == info.AudioIndex ? "（使用）" : "") }"
                : $"视频轨 #{track.Index} · {track.Codec} · {track.Width}×{track.Height}{(track.Index == info.VideoIndex ? "（使用）" : "") }");
        return $"{info.Name} · {Timing.Format(info.DurationUs)}\n{string.Join("\n", tracks)}";
    }

    private void AlgorithmChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!ready || Algorithm.SelectedItem is not ComboBoxItem item) return;
        model.Algorithm = ReadTag(item);
        InvalidateAnalysis();
    }

    private void InvalidateAnalysis(bool refresh = true)
    {
        analysis?.Cancel();
        analysis = null;
        model.InvalidateAnalysis();
        RebuildCandidates();
        MixChanged(refresh);
    }

    private void Analyze(object sender, RoutedEventArgs e)
    {
        if (AnalyzeButton.IsEnabled) Track(AnalyzeAsync());
    }

    private async Task AnalyzeAsync()
    {
        var settings = new AnalysisSettings(model.Video!, model.Source!, model.VideoRange, model.SourceRange, model.Algorithm);
        InvalidateAnalysis();
        using var request = new CancellationTokenSource();
        analysis = request;
        model.AnalysisStatus = "正在分析…";
        Refresh();
        try
        {
            IProgress<int> progress = new Progress<int>(value =>
            {
                if (analysis != request || request.IsCancellationRequested) return;
                model.AnalysisProgress = value;
                model.AnalysisStatus = $"正在分析… {value}%";
                model.Refresh();
            });
            var processor = Processor;
            var result = await Task.Run(() => processor.AnalyzeAsync(settings, progress.Report, request.Token), request.Token);
            if (analysis != request || request.IsCancellationRequested) return;
            model.Analysis = result;
            model.Candidate = result.Candidates.FirstOrDefault(candidate => candidate.Id == result.SelectedCandidateId)
                ?? result.Candidates.FirstOrDefault();
            model.Manual = result.Candidates.Length == 0;
            model.OffsetUs = 0;
            MixChanged(refresh: false);
            model.AnalysisProgress = 100;
            model.AnalysisStatus = $"分析完成 · {result.Candidates.Length} 个候选";
            RebuildCandidates();
            Inspector.SelectedItem = TuneTab;
            if (model.Candidate is { } candidate) SeekVideo(candidate.VideoStartUs);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (analysis == request && !request.IsCancellationRequested) model.AnalysisStatus = $"分析失败：{Explain(ex)}";
        }
        finally
        {
            if (analysis == request)
            {
                if (request.IsCancellationRequested) model.AnalysisStatus = "分析已取消";
                analysis = null;
                Refresh();
            }
        }
    }

    private void CancelAnalysis(object sender, RoutedEventArgs e)
    {
        analysis?.Cancel();
        model.AnalysisStatus = "正在取消分析…";
        Refresh();
    }

    private void RebuildCandidates()
    {
        Candidates.Children.Clear();
        var result = model.Analysis;
        Diagnostic.Text = result?.Diagnostic ?? (result is null ? "尚无分析结果，可直接手动定位。" : result.Candidates.Length == 0
            ? "没有可信候选。请检查素材、调整搜索范围，或手动定位。" : "");
        if (result is null) return;
        for (var index = 0; index < result.Candidates.Length; index++)
        {
            var candidate = result.Candidates[index];
            var coverage = candidate.SourceDurationUs <= 0 ? 0 : Math.Min(1, candidate.MatchedUs / (double)candidate.SourceDurationUs);
            var status = (candidate.CoverageStatus ?? candidate.Status) switch
            {
                "complete" => "完整匹配", "partial" => "部分匹配", "needsReview" => "建议试听", _ => "匹配状态未知"
            };
            if (candidate.Status == "needsReview" && candidate.CoverageStatus is not null) status += " · 建议试听";
            var tail = candidate.TailMatched ? "结尾匹配" : "结尾未匹配";
            var algorithms = string.Join(" / ", candidate.Algorithms.Select(value => value switch
            {
                "fingerprint" => "峰值指纹", "bands" => "分频带", "rhythm" => "按键节奏",
                "spectralContrast" => "弱背景音乐", _ => value
            }));
            var difference = candidate.EarlyLateDifferenceUs is long us ? $"{us / 1000.0:+0.##;-0.##;0} ms" : "—";
            var body = new StackPanel();
            body.Children.Add(new TextBlock { Text = $"#{index + 1}  {Timing.Format(Math.Max(0, candidate.VideoStartUs))} · {status} · 匹配度 {candidate.Score:F2}", FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
            body.Children.Add(new TextBlock { Text = $"覆盖 {coverage:P0} ({Timing.Format(candidate.MatchedUs, false)} / {Timing.Format(candidate.SourceDurationUs, false)})\n{tail} · 前后差 {difference} · {algorithms}", TextWrapping = TextWrapping.Wrap });
            if (candidate.ReviewReasons is { Length: > 0 })
            {
                var reasons = candidate.ReviewReasons.Select(reason => reason switch
                {
                    "rhythm" => "依据按键节奏定位", "spectralContrast" => "依据微弱背景音乐定位",
                    "earlyLateDrift" => "前后段落点有偏差", "offsetSpread" => "各片段落点较分散", _ => reason
                });
                body.Children.Add(new TextBlock { Text = string.Join("；", reasons), TextWrapping = TextWrapping.Wrap });
            }
            body.Children.Add(new CoverageStrip { Height = 6, Margin = new Thickness(0, 5, 0, 3), Range = result.SourceRange, Segments = candidate.SourceCoverage });
            if (candidate.VideoStartUs < 0)
                body.Children.Add(new TextBlock { Text = $"录像比音源选区更早，音源选区延后 {Timing.Format(-candidate.VideoStartUs)}。", TextWrapping = TextWrapping.Wrap });
            if (model.Video is { } video && !result.SourceRange.CanPlaceAt(candidate.VideoStartUs, video.Info.DurationUs))
                body.Children.Add(new TextBlock { Text = "⚠ 音源超出录像范围，请调整落点或缩短选区。", TextWrapping = TextWrapping.Wrap });
            var button = new Button { Content = body, Tag = candidate, HorizontalContentAlignment = HorizontalAlignment.Stretch, ToolTip = "选择并跳转到此候选" };
            button.Click += (_, _) => PickCandidate(candidate);
            Candidates.Children.Add(button);
        }
        UpdateCandidateSelection();
    }

    private void UpdateCandidateSelection()
    {
        foreach (Button button in Candidates.Children)
            button.Style = !model.Manual && ReferenceEquals(button.Tag, model.Candidate)
                ? (Style)FindResource("Primary") : (Style)FindResource(typeof(Button));
    }

    private void PickCandidate(Candidate candidate)
    {
        model.Candidate = candidate;
        model.Manual = false;
        model.OffsetUs = 0;
        MixChanged();
        Inspector.SelectedItem = TuneTab;
        SeekVideo(candidate.VideoStartUs);
    }

    private void EnableManual(object sender, RoutedEventArgs e)
    {
        if (!model.Manual) SetManual(model.BaseStartUs is long start ? start + model.OffsetUs : model.ManualStartUs);
    }

    private void ManualFromPlayhead(object sender, RoutedEventArgs e)
    {
        MonitorTabs.SelectedIndex = 0;
        SetManual(VideoDeck.PositionUs);
    }

    private void SetManual(long us)
    {
        if (model.Video is null) return;
        model.Manual = true;
        model.ManualStartUs = Math.Clamp(us, 0, model.Video.Info.DurationUs);
        model.OffsetUs = Math.Min(0, us);
        MixChanged();
    }

    private void Nudge(object sender, RoutedEventArgs e)
    {
        var delta = int.Parse(ReadTag(sender), CultureInfo.InvariantCulture);
        model.OffsetUs = delta == 0 ? 0 : model.OffsetUs + delta * 1000;
        MixChanged();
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
        if (!ready || closing) return;
        var tag = ReadTag(box);
        InputError.Text = "";
        if (tag == "manual")
        {
            if (box.Text == Timing.Format(model.ManualStartUs)) return;
            if (Timing.Parse(box.Text, out var time)) SetManual(time);
            else InputError.Text = "请输入 MM:SS.mmm 或秒数。";
        }
        else if (!double.TryParse(box.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) || !double.IsFinite(number))
            InputError.Text = "请输入有效数字。";
        else if (tag == "offset")
        {
            if (Math.Abs(number) > TimeSpan.MaxValue.TotalMilliseconds / 2) InputError.Text = "偏移量超出可输入范围。";
            else
            {
                var us = (long)Math.Round(number * 1000, MidpointRounding.AwayFromZero);
                if (model.OffsetUs != us) { model.OffsetUs = us; MixChanged(); }
            }
        }
        else SetGain(tag == "live", number);
        UpdateTuneInputs();
    }

    private void SetGain(bool live, double value)
    {
        value = Math.Clamp(value, 0, 16);
        if (live)
        {
            if (model.LiveGain == value) return;
            model.LiveGain = value;
            if (value > 0) model.LiveMuted = false;
        }
        else
        {
            if (model.SourceGain == value) return;
            model.SourceGain = value;
            if (value > 0) model.SourceMuted = false;
        }
        MixChanged();
    }

    private void SlideGain(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (ready && !updating) SetGain(ReadTag(sender) == "live", e.NewValue);
    }

    private void ChangeMute(object sender, RoutedEventArgs e)
    {
        if (sender == LiveMuted) model.LiveMuted = LiveMuted.IsChecked == true;
        else model.SourceMuted = SourceMuted.IsChecked == true;
        MixChanged();
    }

    private void UpdateTuneInputs()
    {
        updating = true;
        ManualRow.Visibility = Visible(model.Manual);
        ManualButton.Content = model.Manual ? "手动模式已启用" : "切换为手动模式";
        NudgePanel.Visibility = Visible(model.BaseStartUs is not null);
        ManualStart.Text = Timing.Format(model.ManualStartUs);
        Offset.Text = (model.OffsetUs / 1000.0).ToString("0.###", CultureInfo.InvariantCulture);
        LiveGain.Text = model.LiveGain.ToString("0.##", CultureInfo.InvariantCulture);
        SourceGain.Text = model.SourceGain.ToString("0.##", CultureInfo.InvariantCulture);
        LiveSlider.Value = Math.Min(4, model.LiveGain);
        SourceSlider.Value = Math.Min(4, model.SourceGain);
        LiveMuted.IsChecked = model.LiveMuted;
        SourceMuted.IsChecked = model.SourceMuted;
        LiveLabel.Text = $"现场原声 · {WorkspaceViewModel.GainLabel(model.EffectiveLiveGain)}";
        SourceLabel.Text = $"清晰音源 · {WorkspaceViewModel.GainLabel(model.EffectiveSourceGain)}";
        updating = false;
    }

    private void MixChanged(bool refresh = true)
    {
        model.Confirmed = false;
        if (export is null)
        {
            exportedPath = null;
            model.ExportStatus = "";
            model.ExportProgress = 0;
        }
        lastPreview = null;
        StopPreview(refresh: false);
        UpdateTuneInputs();
        UpdateCandidateSelection();
        if (refresh) Refresh();
    }

    private void SeekVideo(long us)
    {
        MonitorTabs.SelectedIndex = 0;
        StopPreview();
        VideoDeck.Seek(us);
        UpdateTimeline();
    }

    private void Preview(object sender, RoutedEventArgs e)
    {
        if (model.Mix is not { } mix) return;
        var checkpoint = ReadTag(sender);
        var duration = long.Parse(ReadTag(PreviewLength.SelectedItem), CultureInfo.InvariantCulture) * 1_000_000;
        if (checkpoint == "current" && VideoDeck.PositionUs >= mix.Video.Info.DurationUs)
        {
            StopPreview("播放位置在录像末尾，请向前移动后再试听。");
            return;
        }
        var (start, length) = model.GetPreviewWindow(checkpoint, VideoDeck.PositionUs, duration);
        Track(PlayPreviewAsync(mix, (checkpoint, start, length)));
    }

    private void Replay(object sender, RoutedEventArgs e)
    {
        if (model.Mix is { } mix && lastPreview is { } recipe) Track(PlayPreviewAsync(mix, recipe));
    }

    private async Task PlayPreviewAsync(MixSettings mix, (string Checkpoint, long Start, long Duration) recipe)
    {
        MonitorTabs.SelectedIndex = 0;
        StopPreview(refresh: false);
        using var request = new CancellationTokenSource();
        preview = request;
        lastPreview = recipe;
        SourceDeck.Pause();
        VideoDeck.Pause();
        model.PreviewStatus = "正在生成试听…";
        Refresh();

        PreviewFile? file = null;
        try
        {
            await VideoDeck.WaitUntilReadyAsync(request.Token);
            VideoDeck.Seek(recipe.Start);
            file = await Processor.CreatePreviewAsync(mix, recipe.Checkpoint == "late" ? "late" : "early", recipe.Start, recipe.Duration, request.Token);
            request.Token.ThrowIfCancellationRequested();

            var engine = ((App)Application.Current).PlaybackEngine;
            var audio = new MediaPlayer(engine);
            previewAudio = audio;
            using var input = new LibVLCSharp.Shared.Media(engine, new Uri(file.Path));
            var opened = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            audio.Playing += (_, _) => opened.TrySetResult();
            audio.EncounteredError += (_, _) => Dispatcher.InvokeAsync(() =>
            {
                if (previewAudio != audio) return;
                var error = new InvalidOperationException("LibVLC 无法播放生成的试听音轨。");
                if (!opened.TrySetException(error)) StopPreview(error.Message);
            });
            audio.EndReached += (_, _) => Dispatcher.InvokeAsync(() =>
            {
                if (previewAudio == audio) FinishPreview();
            });
            audio.Volume = (int)Math.Round(PreviewVolume.Value * 100);
            if (!audio.Play(input)) throw new InvalidOperationException("无法启动试听播放器。");
            await opened.Task.WaitAsync(TimeSpan.FromSeconds(15), request.Token);
            request.Token.ThrowIfCancellationRequested();

            previewFile = file;
            file = null;
            model.PreviewWindow = previewFile.Window;
            model.PreviewStatus = $"正在试听 · {WorkspaceViewModel.Describe(previewFile.Window)}";
            VideoDeck.Seek(previewFile.Window.StartUs);
            VideoDeck.PlayPreview();
            previewSync.Restart();
            audio.Volume = (int)Math.Round(PreviewVolume.Value * 100);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (preview == request) StopPreview($"试听失败：{Explain(ex)}");
        }
        finally
        {
            if (file is not null) await ReleasePreviewAsync(file);
            if (preview == request) preview = null;
            Refresh();
        }
    }

    private void FinishPreview()
    {
        var end = model.PreviewWindow?.EndUs;
        StopPreview("试听结束");
        if (end.HasValue) VideoDeck.Seek(end.Value);
    }

    private void StopPreviewClick(object sender, RoutedEventArgs e) => StopPreview("试听已停止");

    private void StopPreview(string status = "", bool refresh = true)
    {
        preview?.Cancel();
        preview = null;
        var audio = previewAudio;
        previewAudio = null;
        audio?.Stop();
        audio?.Dispose();
        VideoDeck.StopPreview();
        if (previewFile is { } file)
        {
            previewFile = null;
            Track(ReleasePreviewAsync(file));
        }
        model.PreviewWindow = null;
        model.PreviewStatus = status;
        if (refresh) Refresh();
    }

    private static async Task ReleasePreviewAsync(PreviewFile file)
    {
        // Windows can briefly retain the WAV handle after playback stops.
        for (var attempt = 0; ; attempt++)
        {
            try { file.Dispose(); return; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (attempt == 9) { Trace.TraceWarning($"Unable to delete preview {file.Path}: {ex.Message}"); return; }
                await Task.Delay(100);
            }
        }
    }

    private void ChangePreviewVolume(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!ready) return;
        if (previewAudio is not null) previewAudio.Volume = (int)Math.Round(e.NewValue * 100);
        PreviewVolumeLabel.Text = $"{e.NewValue:P0}";
    }

    private void TogglePreviewVolume(object sender, RoutedEventArgs e) => PreviewVolume.Value = PreviewVolume.Value > 0 ? 0 : 1;

    private void Tick(object? sender, EventArgs e)
    {
        if (EditTab.IsSelected) { (editPreviewPath is null ? EditDeck : EditedDeck).UpdateClock(); return; }
        if (model.Video is null && model.Source is null) return;
        if (previewAudio is { } audio && model.PreviewWindow is { } window)
        {
            var target = window.StartUs + Math.Max(0, audio.Time) * 1000;
            if (target >= window.EndUs) FinishPreview();
            // LibVLC 3 reports the two clocks in coarse, independent updates.
            else if (previewSync.ElapsedMilliseconds >= 750 && Math.Abs(VideoDeck.PositionUs - target) > 350_000)
            {
                VideoDeck.Seek(target);
                previewSync.Restart();
            }
        }
        if (SourceMonitor.IsSelected) SourceDeck.UpdateClock();
        else VideoDeck.UpdateClock();
        if (Timeline.PlayheadUs != VideoDeck.PositionUs) UpdateTimeline();
    }

    private void Confirm(object sender, RoutedEventArgs e)
    {
        model.Confirmed = ConfirmExport.IsChecked == true;
        Refresh();
    }

    private void Export(object sender, RoutedEventArgs e)
    {
        if (!model.Confirmed || export is not null || model.Mix is not { } mix) return;
        var dialog = CreateExportDialog(mix, "aligned", "导出混音录像");
        if (dialog.ShowDialog(this) != true) return;
        var target = dialog.FileName;
        if (!Path.GetExtension(target).Equals(".mp4", StringComparison.OrdinalIgnoreCase))
        {
            model.ExportStatus = "请选择扩展名为 .mp4 的输出文件。";
            Refresh();
            return;
        }
        var overwrite = File.Exists(target);
        if (overwrite && MessageBox.Show(this, $"要覆盖已有文件吗？\n{target}", "确认覆盖", MessageBoxButton.YesNo,
                MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        if (model.Confirmed && model.Mix == mix) Track(ExportAsync(mix, target, overwrite));
    }

    private static SaveFileDialog CreateExportDialog(MixSettings mix, string type, string title)
    {
        var settings = DesktopApp.Settings;
        var dialog = new SaveFileDialog
        {
            Title = title,
            Filter = "MP4 视频|*.mp4",
            DefaultExt = ".mp4",
            FileName = settings.FormatFileName(mix.Video.Info.Name, mix.Source.Info.Name, type),
            OverwritePrompt = false
        };
        if (Directory.Exists(settings.OutputDirectory)) dialog.InitialDirectory = settings.OutputDirectory;
        return dialog;
    }

    private async Task ExportAsync(MixSettings mix, string target, bool overwrite)
    {
        using var request = new CancellationTokenSource();
        export = request;
        var version = CaptureWork();
        exportedPath = null;
        model.ExportProgress = 0;
        model.ExportStatus = $"正在导出…\n{target}";
        Refresh();
        try
        {
            IProgress<int> progress = new Progress<int>(value =>
            {
                if (export != request || request.IsCancellationRequested) return;
                model.ExportProgress = value;
                model.ExportStatus = $"正在导出… {value}%\n{target}";
                model.Refresh();
            });
            await Processor.ExportAsync(mix, target, progress.Report, overwrite, request.Token);
            exportedPath = target;
            if (EditList.Items.Count == 0) FinishDraftExport(version);
            model.ExportProgress = 100;
            model.ExportStatus = $"导出完成\n{target}";
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { model.ExportStatus = "导出已取消。"; }
        catch (Exception ex) { model.ExportStatus = $"导出失败：{Explain(ex)}"; }
        finally
        {
            export = null;
            Refresh();
        }
    }

    private void CancelExport(object sender, RoutedEventArgs e)
    {
        export?.Cancel();
        model.ExportStatus = "正在取消导出…";
        Refresh();
    }

    private void OpenExportFolder(object sender, RoutedEventArgs e)
    {
        if (exportedPath is null) return;
        try
        {
            using var explorer = Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{exportedPath}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            model.ExportStatus = $"成片已导出；无法打开文件夹：{Explain(ex)}\n{exportedPath}";
            Refresh();
        }
    }

    private async void OnClosing(object? sender, CancelEventArgs e)
    {
        if (canClose) return;
        e.Cancel = true;
        if (closing) return;
        if (draftTimer.IsEnabled && !SaveDraft() && MessageBox.Show(this, "草稿保存失败，仍要退出吗？", "自动草稿", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        draftTimer.Stop();
        draftRestore.Cancel();
        closing = true;
        IsEnabled = false;
        timer.Stop();
        videoLoad?.Cancel();
        sourceLoad?.Cancel();
        analysis?.Cancel();
        export?.Cancel();
        StopPreview(refresh: false);
        editJob?.Cancel();
        EditDeck.Close();
        CloseEditPreview();
        VideoDeck.Close();
        SourceDeck.Close();
        try { await Task.WhenAll(pending.ToArray()); }
        finally
        {
            DeleteEditFile(editProduct?.Path);
            draftLock?.Dispose();
            canClose = true;
            await Dispatcher.InvokeAsync(Close);
        }
    }

    private void Zoom(object sender, RoutedEventArgs e)
    {
        var delta = int.Parse(ReadTag(sender), CultureInfo.InvariantCulture);
        zoom = delta == 0 ? 0 : Math.Clamp(zoom + delta, 0, ZoomLevels.Length - 1);
        ResizeTimeline();
    }

    private void TimelineSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (ready) ResizeTimeline();
    }

    private void ResizeTimeline()
    {
        Timeline.Width = Math.Max(1, Math.Floor(TimelineScroll.ActualWidth)) * ZoomLevels[zoom];
        ZoomReset.Content = $"{ZoomLevels[zoom]:0.#}×";
        UpdateTimeline();
        var duration = model.Video?.Info.DurationUs ?? 1;
        var center = 36 + (Timeline.Width - 72) * VideoDeck.PositionUs / duration;
        TimelineScroll.ScrollToHorizontalOffset(Math.Max(0, center - TimelineScroll.ActualWidth / 2));
    }

    private void UpdateTimeline() => Timeline.Update(model, VideoDeck.PositionUs, ZoomLevels[zoom]);

    private void Refresh()
    {
        if (!ready || closing) return;
        model.Refresh();
        var hasMedia = model.HasMedia && videoLoad is null && sourceLoad is null;
        EditTab.IsEnabled = editProduct is not null || editJob is not null || hasMedia && model.Fits;
        EnterEditButton.IsEnabled = hasMedia && model.Fits && editJob is null;
        RangeTab.IsEnabled = TuneTab.IsEnabled = model.HasMedia;
        ExportTab.IsEnabled = model.Fits || export is not null || exportedPath is not null;
        if (ExportTab.IsSelected && !ExportTab.IsEnabled) Inspector.SelectedItem = TuneTab;
        VideoDeck.IsEnabled = ZoomTools.IsEnabled = model.Video is not null;
        SourceMonitor.IsEnabled = model.Source is not null;
        EmptyTimeline.Visibility = Visible(model.Video is null);
        WorkspaceStatus.Text = videoLoad is not null || sourceLoad is not null ? "正在读取素材…"
            : export is not null ? "正在导出成片…" : analysis is not null ? "正在分析选区…"
            : preview is not null || previewAudio is not null ? model.PreviewStatus
            : !model.HasMedia ? (model.Video is null ? "等待手元录像" : "等待内录音源") : "就绪";
        AnalyzeButton.IsEnabled = hasMedia && analysis is null;
        CancelAnalysisButton.IsEnabled = analysis is { IsCancellationRequested: false };
        PreviewActions.IsEnabled = hasMedia && model.Fits;
        ReplayButton.IsEnabled = lastPreview.HasValue && preview is null && previewAudio is null;
        StopPreviewButton.IsEnabled = preview is not null || previewAudio is not null;
        ConfirmExport.IsChecked = model.Confirmed;
        ConfirmExport.IsEnabled = model.Fits && export is null;
        ExportButton.IsEnabled = hasMedia && model.Fits && model.Confirmed && export is null;
        CancelExportButton.IsEnabled = export is { IsCancellationRequested: false };
        OpenFolderButton.IsEnabled = exportedPath is not null;
        PreviewVolumeLabel.Text = $"{PreviewVolume.Value:P0}";
        UpdateTimeline();
    }

    private static string ReadTag(object sender) => (string)((FrameworkElement)sender).Tag;
    private static Visibility Visible(bool value) => value ? Visibility.Visible : Visibility.Collapsed;

    private static string Explain(Exception ex)
    {
        if (ex.Message.StartsWith("Cannot start", StringComparison.Ordinal)) return "无法启动 FFmpeg 或 ffprobe，请检查设置中的 FFmpeg 工具目录、随附的工具或系统 PATH。";
        if (ex.Message == "Media has no audio track to analyze.") return "素材缺少可分析音轨。";
        if (ex.Message == "Audio track contains no decodable samples.") return "素材音轨没有可解码的音频。";
        if (ex.Message == "Export cannot replace an input file.") return "导出路径不能覆盖任一输入素材。";
        if (ex is TimeoutException) return "Windows 播放器打开素材超时。";
        return ex.Message;
    }

    private async void Track(Task work)
    {
        pending.Add(work);
        try { await work; }
        finally { pending.Remove(work); }
    }
}
