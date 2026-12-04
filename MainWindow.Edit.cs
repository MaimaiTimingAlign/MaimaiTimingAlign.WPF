using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using MaimaiTimingAlign.Core;
using Microsoft.Win32;

namespace MaimaiTimingAlign.WPF;

public partial class MainWindow
{
    private sealed record EditMark(Interval Range, bool Cut)
    {
        public override string ToString() => $"{(Cut ? "裁掉" : "禁音")}　{Timing.Format(Range.StartUs)} – {Timing.Format(Range.EndUs)}";
    }

    private LocalMedia? editProduct;
    private MixSettings? editMix;
    private CancellationTokenSource? editJob;
    private Selection editSelection = new();
    private string? editPreviewPath;
    private CancellationTokenSource? renderingPreview;
    private Task editTask = Task.CompletedTask;
    private CancellationTokenSource? savingEdit;

    private void TrackEdit(Task task)
    {
        editTask = task;
        Track(task);
    }

    private async Task FinishPreviousEditAsync(CancellationToken token)
    {
        while (!editTask.IsCompleted)
        {
            // Allow an explicitly requested file export to finish before releasing its input.
            if (editJob != savingEdit) editJob?.Cancel();
            await editTask.WaitAsync(token);
        }
        token.ThrowIfCancellationRequested();
    }

    private void ClearEditWorkspace()
    {
        if (EditTab.IsSelected) Inspector.SelectedItem = MediaTab;
        CloseEditPreview();
        EditDeck.Close();
        DeleteEditFile(editProduct?.Path);
        editProduct = null;
        editMix = null;
        editSelection = new();
        EditRange.Open(0);
        EditList.Items.Clear();
        EditStatus.Text = "";
        UpdateEditControls();
    }

    private void InspectorChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!ready || closing || e.OriginalSource != Inspector) return;
        var editing = EditTab.IsSelected;
        MixMonitors.Visibility = AlignmentTimeline.Visibility = Visible(!editing);
        EditMonitor.Visibility = Visible(editing);
        if (!editing)
        {
            renderingPreview?.Cancel();
            EditDeck.Pause();
            EditedDeck.Pause();
            return;
        }
        StopPreview();
        VideoDeck.Pause();
        SourceDeck.Pause();
        if (editProduct is null && editJob is null && model.Mix is { } mix) TrackEdit(PrepareEditAsync(mix));
    }

    private void EnterEdit(object sender, RoutedEventArgs e)
    {
        if (model.Mix is not { } mix || editJob is not null) return;
        if (editProduct is not null && editMix != mix)
        {
            if (EditList.Items.Count > 0 && MessageBox.Show(this, "载入当前混音会清除剪辑台上的选段，继续吗？", "替换剪辑素材",
                MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            TrackEdit(PrepareEditAsync(mix));
        }
        Inspector.SelectedItem = EditTab;
    }

    private void RetryEditClick(object sender, RoutedEventArgs e)
    {
        if (editJob is null && model.Mix is { } mix) TrackEdit(PrepareEditAsync(mix));
    }

    private void UpdateEditControls()
    {
        EditControls.IsEnabled = editProduct is not null && editJob is null;
        var selecting = editPreviewPath is null;
        EditRange.IsEnabled = MarkButtons.IsEnabled = RemoveMarkButton.IsEnabled = selecting;
        PreviewEditButton.Content = selecting ? "预览剪辑效果" : "返回选段";
        EditDeck.Visibility = Visible(selecting);
        EditedDeck.Visibility = Visible(!selecting);
        EditMonitorTitle.Text = selecting ? "完整混音 · 选段监听" : "剪辑效果 · 成片预览";
        CancelEdit.Visibility = Visible(editJob is not null);
        RetryEdit.Visibility = Visible(editProduct is null && editJob is null);
        Refresh();
    }

    private async Task PrepareEditAsync(MixSettings mix)
    {
        using var request = new CancellationTokenSource();
        editJob = request;
        UpdateEditControls();
        EditStatus.Text = "正在载入完整混音…";
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.edit.mp4");
        try
        {
            IProgress<int> progress = new Progress<int>(value =>
            {
                if (editJob == request) EditStatus.Text = $"正在载入完整混音… {value}%";
            });
            await processor.ExportAsync(mix, path, progress.Report, token: request.Token);
            var product = await processor.OpenMediaAsync(path, request.Token);
            request.Token.ThrowIfCancellationRequested();
            CloseEditPreview();
            EditDeck.Open(product);
            DeleteEditFile(editProduct?.Path);
            editProduct = product;
            editMix = mix;
            editSelection = new();
            EditRange.Open(product.Info.DurationUs);
            EditList.Items.Clear();
            EditStatus.Text = $"剪辑素材：{mix.Video.Info.Name}";
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { EditStatus.Text = "已取消载入。"; }
        catch (Exception ex) { EditStatus.Text = $"载入失败：{Explain(ex)}"; }
        finally
        {
            if (editProduct?.Path != path) DeleteEditFile(path);
            editJob = null;
            UpdateEditControls();
        }
    }

    private static void DeleteEditFile(string? path)
    {
        if (path is null) return;
        try { File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Trace.TraceWarning(ex.Message); }
    }

    private void CancelEditClick(object sender, RoutedEventArgs e) => editJob?.Cancel();

    private void CloseEditPreview()
    {
        EditedDeck.Close();
        DeleteEditFile(editPreviewPath);
        editPreviewPath = null;
    }

    private void PreviewEdit(object sender, RoutedEventArgs e)
    {
        if (editJob is not null || editProduct is null || editMix is null) return;
        if (editPreviewPath is not null)
        {
            CloseEditPreview();
            EditStatus.Text = $"剪辑素材：{editMix.Video.Info.Name}";
            UpdateEditControls();
            return;
        }
        TrackEdit(RenderEditPreviewAsync(editProduct, editMix));
    }

    private async Task RenderEditPreviewAsync(LocalMedia product, MixSettings mix)
    {
        using var request = new CancellationTokenSource();
        editJob = renderingPreview = request;
        EditDeck.Pause();
        EditStatus.Text = "正在渲染整段剪辑预览…";
        UpdateEditControls();
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.preview.mp4");
        try
        {
            await RenderMarkedEditAsync(product, mix, path, false, request.Token);
            var media = await processor.OpenMediaAsync(path, request.Token);
            request.Token.ThrowIfCancellationRequested();
            EditDeck.Pause();
            EditedDeck.Open(media, autoPlay: true);
            editPreviewPath = path;
            EditStatus.Text = $"成片时长 {Timing.Format(media.Info.DurationUs)}";
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { EditStatus.Text = "已取消剪辑预览。"; }
        catch (Exception ex) { EditStatus.Text = $"剪辑预览失败：{Explain(ex)}"; }
        finally
        {
            if (editPreviewPath is null) { EditedDeck.Close(); DeleteEditFile(path); }
            editJob = renderingPreview = null;
            UpdateEditControls();
        }
    }

    private Task RenderMarkedEditAsync(LocalMedia product, MixSettings mix, string target, bool overwrite, CancellationToken token)
    {
        var marks = EditList.Items.Cast<EditMark>().ToList();
        return processor.ExportEditAsync(product, mix, marks.Where(m => m.Cut).Select(m => m.Range).ToArray(),
            marks.Where(m => !m.Cut).Select(m => m.Range).ToArray(), target, overwrite, token);
    }
    private void AddCut(object sender, RoutedEventArgs e) => AddEdit(true);
    private void AddMute(object sender, RoutedEventArgs e) => AddEdit(false);

    private void AddEdit(bool cut)
    {
        if (editProduct is null) return;
        var range = Interval.Resolve(editSelection, editProduct.Info.DurationUs);
        var mark = new EditMark(range, cut);
        if (!EditList.Items.Contains(mark)) EditList.Items.Add(mark);
        EditList.SelectedItem = mark;
        EditList.ScrollIntoView(mark);
    }

    private void RemoveEdit(object sender, RoutedEventArgs e)
    {
        if (EditList.SelectedItem is EditMark mark) EditList.Items.Remove(mark);
    }

    private void SaveEdit(object sender, RoutedEventArgs e)
    {
        if (editProduct is null || editMix is null || editJob is not null) return;
        var dialog = new SaveFileDialog { Filter = "MP4 视频|*.mp4", DefaultExt = ".mp4", OverwritePrompt = false,
            FileName = Path.GetFileNameWithoutExtension(editMix.Video.Info.Name) + "-edited.mp4" };
        if (dialog.ShowDialog(this) != true) return;
        if (!Path.GetExtension(dialog.FileName).Equals(".mp4", StringComparison.OrdinalIgnoreCase))
        { EditStatus.Text = "请选择扩展名为 .mp4 的输出文件。"; return; }
        bool overwrite = File.Exists(dialog.FileName);
        if (overwrite && MessageBox.Show(this, $"覆盖已有文件？\n{dialog.FileName}", "确认覆盖", MessageBoxButton.YesNo,
            MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        TrackEdit(SaveEditAsync(editProduct, editMix, dialog.FileName, overwrite));
    }

    private async Task SaveEditAsync(LocalMedia product, MixSettings mix, string target, bool overwrite)
    {
        using var request = new CancellationTokenSource();
        editJob = savingEdit = request;
        EditStatus.Text = "正在导出剪辑…";
        var version = CaptureWork();
        UpdateEditControls();
        try
        {
            await RenderMarkedEditAsync(product, mix, target, overwrite, request.Token);
            EditStatus.Text = $"剪辑已导出\n{target}";
            if (model.Mix == mix) FinishDraftExport(version);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { EditStatus.Text = "剪辑导出已取消。"; }
        catch (Exception ex) { EditStatus.Text = $"剪辑导出失败：{Explain(ex)}"; }
        finally { editJob = savingEdit = null; UpdateEditControls(); }
    }
}
