using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Navigation;
using MaimaiTimingAlign.Core;
using MaimaiTimingAlign.Features.ChartAudio;
using Microsoft.Win32;

namespace MaimaiTimingAlign.WPF;

public partial class SettingsPage : UserControl
{
    private static App DesktopApp => (App)Application.Current;
    private static ChartCatalog Catalog => DesktopApp.ChartCatalog;
    private bool catalogBusy;

    public SettingsPage()
    {
        InitializeComponent();
        var settings = DesktopApp.Settings;
        ThemeSelector.SelectedValue = settings.Theme;
        OutputDirectory.Text = settings.OutputDirectory;
        NameTemplate.Text = settings.NameTemplate;
        FfmpegDirectory.Text = settings.FfmpegDirectory;
        CatalogPath.Text = Catalog.CachePath;
        ChartVideoPath.Text = DesktopApp.ChartVideo.MediaDirectory;
        WpfVersion.Text = $"WPF 版本　{GetVersion(typeof(App).Assembly)}";
        CoreVersion.Text = $"Core 版本　{GetVersion(typeof(MediaProcessor).Assembly)}";
    }

    private static string? GetVersion(Assembly assembly) =>
        assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+', 2)[0]
        ?? assembly.GetName().Version?.ToString();

    private void ThemeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || ThemeSelector.SelectedValue is not DesktopTheme theme) return;

        try
        {
            DesktopApp.SetTheme(theme);
            ThemeSaveError.Visibility = Visibility.Collapsed;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ThemeSaveError.Text = $"主题已切换，保存失败：{ex.Message}";
            ThemeSaveError.Visibility = Visibility.Visible;
        }
    }

    private void BrowseDirectory(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: TextBox field }) return;
        var dialog = new OpenFolderDialog
        {
            Title = field == OutputDirectory ? "选择默认输出目录" : "选择 FFmpeg 工具目录"
        };
        if (Directory.Exists(field.Text)) dialog.InitialDirectory = field.Text;
        if (dialog.ShowDialog(Window.GetWindow(this)) == true) field.Text = dialog.FolderName;
    }

    private void Save(object sender, RoutedEventArgs e)
    {
        var output = OutputDirectory.Text.Trim();
        var template = NameTemplate.Text.Trim();
        var ffmpeg = FfmpegDirectory.Text.Trim();
        if (output.Length > 0 && (DesktopSettings.GetAbsoluteDirectory(output).Length == 0 || !Directory.Exists(output)))
        {
            ShowStatus("请选择一个存在的输出目录，或留空。", error: true);
            OutputDirectory.Focus();
            return;
        }
        if (!DesktopSettings.IsValidTemplate(template))
        {
            ShowStatus("请输入有效的文件名模板，或使用默认模板 {video}-{type}。", error: true);
            NameTemplate.Focus();
            return;
        }
        if (ffmpeg.Length > 0 && (DesktopSettings.GetAbsoluteDirectory(ffmpeg).Length == 0
            || !File.Exists(Path.Combine(ffmpeg, "ffmpeg.exe")) || !File.Exists(Path.Combine(ffmpeg, "ffprobe.exe"))))
        {
            ShowStatus("请选择同时包含 ffmpeg.exe 和 ffprobe.exe 的目录，或留空。", error: true);
            FfmpegDirectory.Focus();
            return;
        }

        try
        {
            DesktopApp.SaveSettings(DesktopApp.Settings with
            {
                OutputDirectory = output,
                NameTemplate = template,
                FfmpegDirectory = ffmpeg
            });
            ThemeSaveError.Visibility = Visibility.Collapsed;
            ShowStatus("设置已保存。");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowStatus($"无法保存设置：{ex.Message}", error: true);
        }
    }

    private void ShowStatus(string message, bool error = false)
    {
        SaveStatus.Text = message;
        SaveStatus.SetResourceReference(TextBlock.ForegroundProperty,
            error ? "SystemFillColorCriticalBrush" : "TextFillColorSecondaryBrush");
    }

    private async void LoadCatalogInfo(object sender, RoutedEventArgs e)
    {
        await RunCatalogActionAsync("", "读取目录失败", async () =>
            ShowCatalogInfo(await Catalog.GetCacheInfoAsync(CancellationToken.None)));
    }

    private async void UpdateCatalog(object sender, RoutedEventArgs e)
    {
        await RunCatalogActionAsync("正在检查上游版本…", "更新目录失败", async () =>
        {
            var result = await Catalog.RefreshAsync(CancellationToken.None);
            ShowCatalogInfo(result.Info);
            ShowCatalogStatus(result.Changed ? "谱面目录已更新。" : "当前已是最新版本。");
        });
    }

    private async void ClearCatalog(object sender, RoutedEventArgs e)
    {
        var confirmed = MessageBox.Show(Window.GetWindow(this),
            "清除谱面元数据缓存？下次打开选谱时会重新下载目录。已下载的视频和草稿会保留。",
            "清除目录缓存", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
        if (confirmed != MessageBoxResult.Yes) return;

        await RunCatalogActionAsync("正在清除目录缓存…", "清除目录失败", async () =>
        {
            await Catalog.ClearAsync(CancellationToken.None);
            ShowCatalogInfo(null);
            ShowCatalogStatus("目录缓存已清除。");
        });
    }

    private async Task RunCatalogActionAsync(string running, string failure, Func<Task> action)
    {
        if (catalogBusy) return;
        catalogBusy = true;
        UpdateCatalogButton.IsEnabled = ClearCatalogButton.IsEnabled = false;
        ShowCatalogStatus(running);
        try { await action(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowCatalogStatus($"{failure}：{ex.Message}", error: true);
        }
        finally
        {
            catalogBusy = false;
            UpdateCatalogButton.IsEnabled = true;
            ClearCatalogButton.IsEnabled = File.Exists(Catalog.CachePath);
        }
    }

    private void ShowCatalogInfo(ChartCacheInfo? info)
    {
        CatalogSummary.Text = info is not null ? $"{info.ChartCount:N0} 张谱面 · {info.MatchedCount:N0} 张有匹配音源"
            : File.Exists(Catalog.CachePath) ? "本地目录无法读取，可检查更新重新下载。" : "尚未下载谱面目录。";
        CatalogVersion.Text = info is null ? "" : $"本地版本　{info.Version}";
        CatalogCheckedAt.Text = info is null ? "" : $"最近检查　{info.CheckedAt.ToLocalTime():g}";
        CatalogVersion.Visibility = CatalogCheckedAt.Visibility = info is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void ShowCatalogStatus(string message, bool error = false)
    {
        CatalogStatus.Text = message;
        CatalogStatus.Visibility = message.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        CatalogStatus.SetResourceReference(TextBlock.ForegroundProperty,
            error ? "SystemFillColorCriticalBrush" : "TextFillColorSecondaryBrush");
    }

    private void OpenChartVideoFolder(object sender, RoutedEventArgs e)
    {
        try
        {
            var directory = Directory.CreateDirectory(DesktopApp.ChartVideo.MediaDirectory);
            using var explorer = Process.Start(new ProcessStartInfo(directory.FullName) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(Window.GetWindow(this), $"无法打开视频下载目录：{ex.Message}",
                "视频下载目录", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void OpenProject(object sender, RequestNavigateEventArgs e)
    {
        e.Handled = true;
        try { using var browser = Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true }); }
        catch (Win32Exception ex)
        {
            MessageBox.Show(Window.GetWindow(this), $"无法打开项目地址：{ex.Message}", "关于", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}
