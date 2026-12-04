using System.IO;
using System.Windows;
using MaimaiTimingAlign.Core;

namespace MaimaiTimingAlign.WPF;

/// <summary>
/// Interaction logic for App.xaml
/// </summary>
public partial class App : Application
{
    internal MediaProcessor Processor { get; } = new(FindTool("ffmpeg"), FindTool("ffprobe"));
    private LibVLCSharp.Shared.LibVLC? playbackEngine;
    // DirectSound keeps volume and mute per player instead of changing the shared Windows audio session.
    internal LibVLCSharp.Shared.LibVLC PlaybackEngine => playbackEngine ??= new("--aout=directsound");

    protected override void OnExit(ExitEventArgs e)
    {
        playbackEngine?.Dispose();
        base.OnExit(e);
    }

    private static string FindTool(string name)
    {
        var executable = name + ".exe";
        var bundled = Path.Combine(AppContext.BaseDirectory, "ffmpeg", executable);
        return File.Exists(bundled) ? bundled : executable;
    }
}
