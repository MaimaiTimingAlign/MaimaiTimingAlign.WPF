using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Navigation;
using MaimaiTimingAlign.Core;
using Microsoft.Win32;

namespace MaimaiTimingAlign.WPF;

public partial class SettingsPage : UserControl
{
    private static App DesktopApp => (App)Application.Current;

    public SettingsPage()
    {
        InitializeComponent();
        var settings = DesktopApp.Settings;
        ThemeSelector.SelectedValue = settings.Theme;
        OutputDirectory.Text = settings.OutputDirectory;
        NameTemplate.Text = settings.NameTemplate;
        FfmpegDirectory.Text = settings.FfmpegDirectory;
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
