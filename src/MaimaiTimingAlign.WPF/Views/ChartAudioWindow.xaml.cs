using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using MaimaiTimingAlign.Features.ChartAudio;

namespace MaimaiTimingAlign.WPF;

public partial class ChartAudioWindow : Window
{
    private sealed record Row(ChartEntry Entry)
    {
        public string Title => Entry.Title == "\u3000" ? "（全角空格）" : Entry.Title;
        public string Artist => Entry.Artist;
        public string Type => Entry.Type switch { "standard" => "标准", "dx" => "DX", "utage" => "宴会场", _ => "双人" };
        public string Difficulty => Entry.Type == "utage" ? "宴" : Entry.Difficulty switch
        {
            0 => "Basic", 1 => "Advanced", 2 => "Expert", 3 => "Master", 4 => "Re:MASTER", _ => "—"
        };
        public string Level => Entry.Level ?? "—";
        public string Availability => Entry.Video is { } video ? $"B 站 · 第 {video.Page} P" : "暂无匹配音源";
    }

    private readonly ChartCatalog catalog;
    private readonly BilibiliVideo videoDownloader;
    private Row[] rows = [];
    private CancellationTokenSource? operation;
    private bool offline, closeAfterCancellation;

    internal string? DownloadedPath { get; private set; }

    public ChartAudioWindow()
    {
        var app = (App)Application.Current;
        catalog = app.ChartCatalog;
        videoDownloader = app.ChartVideo;
        InitializeComponent();
    }

    private async void LoadCatalog(object sender, RoutedEventArgs e)
    {
        Loaded -= LoadCatalog;
        await RunAsync("正在读取谱面目录…", "读取目录失败", async request =>
        {
            var result = await catalog.LoadAsync(request.Token);
            request.Token.ThrowIfCancellationRequested();
            offline = result.UsedOfflineCache;
            rows = result.Charts.Select(chart => new Row(chart)).ToArray();
            UpdateResults();
            Status.Text = "";
        });
        if (!closeAfterCancellation && rows.Length > 0) Search.Focus();
    }

    private void SearchChanged(object sender, TextChangedEventArgs e) => UpdateResults();

    private void UpdateResults()
    {
        var terms = Search.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var matches = terms.Length == 0 ? rows : rows.Where(row => row.Entry.Matches(terms)).ToArray();
        Results.ItemsSource = matches;
        var count = matches.Count(row => row.Entry.Video is not null);
        var summary = matches.Length == 0 ? "未找到符合条件的谱面" : $"{matches.Length:N0} 张谱面 · {count:N0} 张有匹配音源";
        Summary.Text = offline ? $"{summary} · 正在使用本地目录" : summary;
    }

    private void SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateButtons();

    private async void Download(object sender, RoutedEventArgs e)
    {
        if (Results.SelectedItem is not Row { Entry.Video: { } video }) return;
        await RunAsync($"正在获取 B 站第 {video.Page} P…", "下载失败", async request =>
        {
            var progress = new Progress<int?>(percent =>
            {
                if (operation != request || request.IsCancellationRequested) return;
                DownloadProgress.IsIndeterminate = percent is null;
                DownloadProgress.Value = percent ?? 0;
                Status.Text = percent is null ? $"正在下载 B 站第 {video.Page} P…" : $"正在下载 B 站第 {video.Page} P · {percent}%";
            });
            var path = await videoDownloader.DownloadAsync(video, progress, request.Token);
            request.Token.ThrowIfCancellationRequested();
            DownloadedPath = path;
        });
        if (DownloadedPath is not null && !closeAfterCancellation) DialogResult = true;
    }

    private async Task RunAsync(string running, string failure, Func<CancellationTokenSource, Task> action)
    {
        if (operation is not null) return;
        using var request = new CancellationTokenSource();
        operation = request;
        Status.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        Status.Text = running;
        DownloadProgress.IsIndeterminate = true;
        UpdateButtons();
        try { await action(request); }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { Status.Text = "操作已取消。"; }
        catch (Exception ex)
        {
            Trace.TraceWarning("{0}：{1}", failure, ex);
            Status.SetResourceReference(TextBlock.ForegroundProperty, "SystemFillColorCriticalBrush");
            Status.Text = $"{failure}：{ex.Message}";
        }
        finally
        {
            operation = null;
            if (closeAfterCancellation) Close();
            else UpdateButtons();
        }
    }

    private void UpdateButtons()
    {
        var busy = operation is not null;
        Search.IsEnabled = Results.IsEnabled = !busy && rows.Length > 0;
        Import.IsEnabled = !busy && Results.SelectedItem is Row { Entry.Video: not null };
        Retry.Visibility = !busy && rows.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        DownloadProgress.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        Cancel.Content = busy ? "取消" : "关闭";
        Cancel.IsEnabled = operation?.IsCancellationRequested != true;
    }

    private void CancelOrClose(object sender, RoutedEventArgs e)
    {
        if (operation is null) Close();
        else CancelOperation();
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (operation is null) return;
        e.Cancel = true;
        closeAfterCancellation = true;
        CancelOperation();
    }

    private void CancelOperation()
    {
        operation?.Cancel();
        Status.Text = "正在取消…";
        UpdateButtons();
    }
}
