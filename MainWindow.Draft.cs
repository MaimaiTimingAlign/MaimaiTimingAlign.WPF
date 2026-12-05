using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using MaimaiTimingAlign.Core;
using Microsoft.Win32;

namespace MaimaiTimingAlign.WPF;

public partial class MainWindow
{
    private sealed record EditRecipe(string Video, string Source, long StartUs, Selection? Range, double LiveGain, double SourceGain);
    private sealed record Work(string? Video, string? Source, Selection VideoRange, Selection SourceRange,
        string Algorithm, AnalysisResult? Analysis, Guid? CandidateId, bool Manual, long ManualStartUs,
        long OffsetUs, double LiveGain, double SourceGain, bool LiveMuted, bool SourceMuted, bool Confirmed,
        EditRecipe? Edit, Selection EditRange, EditMark[] Marks);
    private sealed record Draft(int Version, Work Work, long VideoPosition, long SourcePosition, long EditPosition,
        int Inspector, int Monitor, int Zoom, int PreviewLength, double PreviewVolume);

    private readonly DispatcherTimer draftTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly CancellationTokenSource draftRestore = new();
    private FileStream? draftLock;
    private string draftPath = "";
    private string? lastDraft, exportedWork;

    private Work CaptureWork() => new(model.Video?.Path, model.Source?.Path, model.VideoRange, model.SourceRange,
        model.Algorithm, model.Analysis, model.Candidate?.Id, model.Manual, model.ManualStartUs, model.OffsetUs,
        model.LiveGain, model.SourceGain, model.LiveMuted, model.SourceMuted, model.Confirmed,
        editMix is { } m ? new(m.Video.Path, m.Source.Path, m.VideoStartUs, m.SourceRange, m.LiveGain, m.SourceGain) : null,
        editSelection, EditList.Items.Cast<EditMark>().ToArray());

    private void FinishDraftExport(Work version)
    {
        // A user can change the mix or edit list while an export is running.
        var exported = JsonSerializer.Serialize(version);
        if (exported != JsonSerializer.Serialize(CaptureWork())) return;
        exportedWork = exported;
        SaveDraft();
    }

    private bool SaveDraft()
    {
        if (draftLock is null || model.Video is null && model.Source is null) return true;
        try
        {
            var work = CaptureWork();
            if (exportedWork != null && JsonSerializer.Serialize(work) == exportedWork)
            {
                if (lastDraft != null || File.Exists(draftPath)) File.Delete(draftPath);
                lastDraft = null;
                return true;
            }
            exportedWork = null;
            var snapshot = new Draft(1, work, VideoDeck.PositionUs, SourceDeck.PositionUs, EditDeck.PositionUs,
                Inspector.SelectedIndex, MonitorTabs.SelectedIndex, zoom, PreviewLength.SelectedIndex, PreviewVolume.Value);
            var json = JsonSerializer.Serialize(snapshot);
            if (json == lastDraft) return true;
            File.WriteAllText(draftPath + ".tmp", json);
            File.Move(draftPath + ".tmp", draftPath, true);
            lastDraft = json;
            return true;
        }
        catch (Exception ex)
        {
            WorkspaceStatus.Text = $"自动保存失败：{Explain(ex)}";
            return false;
        }
    }

    private void StartDraftSession(object sender, RoutedEventArgs e)
    {
        Loaded -= StartDraftSession;
        Track(StartDraftAsync());
    }

    private async Task StartDraftAsync()
    {
        IsEnabled = false;
        try
        {
            var directory = Directory.CreateDirectory(Path.Combine(Environment.GetFolderPath(
                Environment.SpecialFolder.LocalApplicationData), "MaimaiTimingAlign", "Drafts"));
            // Each open window owns its slot. Prefer an existing, unclaimed draft on startup.
            var existing = directory.GetFiles("*.json").OrderByDescending(f => f.LastWriteTimeUtc).Select(f => f.FullName);
            foreach (var path in existing.Append(Path.Combine(directory.FullName, $"{Guid.NewGuid():N}.json")))
            {
                try { draftLock = new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose); }
                catch (IOException ex) when ((ex.HResult & 0xffff) is 32 or 33) { continue; }
                draftPath = path;
                break;
            }
            if (draftLock is null) throw new IOException("无法打开草稿目录。");
            if (File.Exists(draftPath))
            {
                var answer = MessageBox.Show(this, "发现未完成的工作。\n是：继续上次工作\n否：丢弃草稿\n取消：保留草稿并退出",
                    "恢复工作进度", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
                if (answer == MessageBoxResult.Cancel) throw new OperationCanceledException();
                if (answer == MessageBoxResult.No) File.Delete(draftPath);
                else
                {
                    var draft = JsonSerializer.Deserialize<Draft>(File.ReadAllText(draftPath));
                    if (draft?.Version != 1) throw new InvalidDataException("无法读取此版本的草稿。");
                    await RestoreDraftAsync(draft, draftRestore.Token);
                }
            }
            if (closing) return;
            IsEnabled = true;
            draftTimer.Tick += (_, _) => SaveDraft();
            draftTimer.Start();
        }
        catch (Exception ex)
        {
            if (closing) return;
            if (ex is not OperationCanceledException)
                MessageBox.Show(this, $"无法打开工作草稿：{Explain(ex)}\n请检查后重新打开程序。", "自动草稿", MessageBoxButton.OK, MessageBoxImage.Warning);
            _ = Dispatcher.BeginInvoke(new Action(Close));
        }
    }

    private async Task RestoreDraftAsync(Draft draft, CancellationToken token)
    {
        var work = draft.Work;
        var processor = Processor;
        var files = new Dictionary<string, LocalMedia>(StringComparer.OrdinalIgnoreCase);
        async Task<LocalMedia> Resolve(string path)
        {
            if (files.TryGetValue(path, out var media)) return media;
            var actual = path;
            if (!File.Exists(path))
            {
                var dialog = new OpenFileDialog { Title = $"请重新定位素材：{path}", FileName = Path.GetFileName(path) };
                if (dialog.ShowDialog(this) != true) throw new OperationCanceledException();
                actual = dialog.FileName;
            }
            files[path] = media = await processor.OpenMediaAsync(actual, token);
            token.ThrowIfCancellationRequested();
            return media;
        }

        async Task RestoreMedia(bool video, string path, Selection range)
        {
            var media = await Resolve(path);
            if (video && media.Info.VideoIndex is null) throw new InvalidDataException("所选录像没有视频轨。");
            Interval.Resolve(range, media.Info.DurationUs);
            ShowMedia(video, media, range);
        }

        if (work.Video != null) await RestoreMedia(true, work.Video, work.VideoRange);
        if (work.Source != null) await RestoreMedia(false, work.Source, work.SourceRange);
        Algorithm.SelectedItem = Algorithm.Items.Cast<ComboBoxItem>().First(i => ReadTag(i) == work.Algorithm);
        model.Analysis = work.Analysis;
        model.Candidate = work.Analysis?.Candidates.FirstOrDefault(c => c.Id == work.CandidateId);
        if (work.Analysis is { } result)
        {
            model.AnalysisProgress = 100;
            model.AnalysisStatus = $"分析完成 · {result.Candidates.Length} 个候选";
        }
        model.Manual = work.Manual;
        model.ManualStartUs = work.ManualStartUs;
        model.OffsetUs = work.OffsetUs;
        model.LiveGain = work.LiveGain;
        model.SourceGain = work.SourceGain;
        model.LiveMuted = work.LiveMuted;
        model.SourceMuted = work.SourceMuted;
        model.Confirmed = work.Confirmed;
        var staleEdit = work.Edit is { } recipe &&
            (!string.Equals(recipe.Video, work.Video, StringComparison.OrdinalIgnoreCase) ||
             !string.Equals(recipe.Source, work.Source, StringComparison.OrdinalIgnoreCase));
        if (!staleEdit && work.Edit is { } edit)
        {
            WorkspaceStatus.Text = "正在从草稿重建剪辑素材…";
            var mix = new MixSettings(await Resolve(edit.Video), await Resolve(edit.Source), edit.StartUs,
                edit.Range, edit.LiveGain, edit.SourceGain);
            await PrepareEditAsync(mix);
            token.ThrowIfCancellationRequested();
            if (editProduct is null) throw new InvalidDataException(EditStatus.Text);
            editSelection = work.EditRange;
            EditRange.Open(editProduct.Info.DurationUs, editSelection);
            foreach (var mark in work.Marks) EditList.Items.Add(mark);
            EditDeck.Seek(draft.EditPosition);
        }
        enteredAlignment = model.HasMedia;
        RebuildCandidates();
        UpdateTuneInputs();
        Refresh();
        VideoDeck.Seek(draft.VideoPosition);
        SourceDeck.Seek(draft.SourcePosition);
        zoom = Math.Clamp(draft.Zoom, 0, ZoomLevels.Length - 1);
        ResizeTimeline();
        MonitorTabs.SelectedIndex = draft.Monitor;
        PreviewLength.SelectedIndex = draft.PreviewLength;
        PreviewVolume.Value = draft.PreviewVolume;
        if (staleEdit && Inspector.Items.IndexOf(EditTab) == draft.Inspector) Inspector.SelectedItem = MediaTab;
        else Inspector.SelectedIndex = draft.Inspector;
    }
}
