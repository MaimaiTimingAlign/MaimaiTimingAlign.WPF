using System.IO;
using System.Net.Http;
using System.Windows;
using MaimaiTimingAlign.Core;
using MaimaiTimingAlign.Features.ChartAudio;

namespace MaimaiTimingAlign.WPF;

/// <summary>
/// Interaction logic for App.xaml
/// </summary>
public partial class App : Application
{
    private static readonly string ChartAudioDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "MaimaiTimingAlign", "ChartAudio");
    private static readonly HttpClient ChartAudioClient = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
    {
        Timeout = Timeout.InfiniteTimeSpan,
        MaxResponseContentBufferSize = 32 * 1024 * 1024
    };

    internal ChartCatalog ChartCatalog { get; } = new(ChartAudioClient, ChartAudioDirectory);
    internal BilibiliVideo ChartVideo { get; } = new(ChartAudioClient, Path.Combine(ChartAudioDirectory, "Videos"));
    internal DesktopSettings Settings { get; private set; } = new();
    internal MediaProcessor Processor { get; private set; } = null!;
    private LibVLCSharp.Shared.LibVLC? playbackEngine;
    // DirectSound keeps volume and mute per player instead of changing the shared Windows audio session.
    internal LibVLCSharp.Shared.LibVLC PlaybackEngine => playbackEngine ??= new("--aout=directsound");

    protected override void OnStartup(StartupEventArgs e)
    {
        Settings = DesktopSettings.Load();
        Processor = CreateProcessor(Settings);
        ApplyTheme();
        base.OnStartup(e);
    }

    internal void SaveSettings(DesktopSettings settings)
    {
        settings.Save();
        if (settings.FfmpegDirectory != Settings.FfmpegDirectory) Processor = CreateProcessor(settings);
        Settings = settings;
    }

    internal void SetTheme(DesktopTheme theme)
    {
        Settings = Settings with { Theme = theme };
        ApplyTheme();
        Settings.Save();
    }

    private void ApplyTheme()
    {
#pragma warning disable WPF0001 // WPF marks the .NET 9 ThemeMode API experimental.
        ThemeMode = Settings.Theme switch
        {
            DesktopTheme.Light => ThemeMode.Light,
            DesktopTheme.Dark => ThemeMode.Dark,
            _ => ThemeMode.System
        };
#pragma warning restore WPF0001
    }

    protected override void OnExit(ExitEventArgs e)
    {
        playbackEngine?.Dispose();
        base.OnExit(e);
    }

    private static MediaProcessor CreateProcessor(DesktopSettings settings) =>
        new(FindTool("ffmpeg", settings.FfmpegDirectory), FindTool("ffprobe", settings.FfmpegDirectory));

    private static string FindTool(string name, string directory)
    {
        var executable = name + ".exe";
        if (directory.Length > 0) return Path.Combine(directory, executable);
        var bundled = Path.Combine(AppContext.BaseDirectory, "ffmpeg", executable);
        return File.Exists(bundled) ? bundled : executable;
    }
}
