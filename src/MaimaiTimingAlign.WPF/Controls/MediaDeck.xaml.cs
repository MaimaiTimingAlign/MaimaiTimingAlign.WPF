using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using LibVLCSharp.Shared;
using MaimaiTimingAlign.Core;

namespace MaimaiTimingAlign.WPF;

public partial class MediaDeck : UserControl
{
    private MediaPlayer? player;
    private Action? startVideo;
    private TaskCompletionSource? opened;
    private long positionUs;
    private long durationUs;
    private bool updating;
    private bool playing;
    private bool ended;
    private bool previewing;
    private bool muted;
    private bool dragging;
    private double displayRatio;
    private int fps = 60;

    public event Action? UserInteraction;
    public event Action? PlaybackFailed;
    public long PositionUs => playing && IsReady && player!.Time is >= 0 and var ms ? Math.Clamp(ms * 1000, 0, durationUs) : positionUs;
    private bool IsReady => opened?.Task.IsCompletedSuccessfully == true;

    public MediaDeck()
    {
        InitializeComponent();
        Picture.IsVisibleChanged += (_, _) => QueueVideoStart();
        Picture.Loaded += (_, _) => QueueVideoStart();
    }

    private void QueueVideoStart()
    {
        if (startVideo is null || !Picture.IsVisible || !Picture.IsLoaded) return;
        Dispatcher.InvokeAsync(() =>
        {
            if (!Picture.IsVisible || !Picture.IsLoaded) return;
            var start = startVideo;
            startVideo = null;
            start?.Invoke();
        }, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    internal void Open(LocalMedia media, bool autoPlay = false)
    {
        Close();
        playing = autoPlay;
        if (autoPlay) PlayButton.Content = "Ⅱ";
        durationUs = media.Info.DurationUs;
        var hasVideo = media.Info.VideoIndex is not null;
        var track = media.Info.Streams.FirstOrDefault(t => t.Index == media.Info.VideoIndex);
        displayRatio = !hasVideo ? 0 : track is { Width: > 0, Height: > 0 }
            ? (double)track.Width.Value / track.Height.Value : 16d / 9;
        ResizeScreen();
        Placeholder.Text = hasVideo ? "正在打开画面…" : "♫  纯音频";
        Placeholder.Visibility = Visibility.Visible;
        Error.Text = "";
        var engine = ((App)Application.Current).PlaybackEngine;
        var current = new MediaPlayer(engine) { EnableHardwareDecoding = hasVideo };
        using var input = new Media(engine, new Uri(media.Path));
        input.AddOption(":start-paused");
        if (!hasVideo) input.AddOption(":no-video");
        current.Media = input;
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        player = current;
        opened = ready;
        bool awaitingStart = true;
        current.Paused += (_, _) => Dispatcher.InvokeAsync(() =>
        {
            if (player != current || !awaitingStart && !ended) return;
            awaitingStart = ended = false;
            if (hasVideo)
            {
                using var activeMedia = current.Media;
                var video = activeMedia?.Tracks.FirstOrDefault(t => t.TrackType == TrackType.Video && t.Id == current.VideoTrack).Data.Video;
                if (video is { Width: > 0, Height: > 0 } v)
                {
                    displayRatio = (double)v.Width / v.Height;
                    if (v.SarNum > 0 && v.SarDen > 0) displayRatio *= (double)v.SarNum / v.SarDen;
                    if (v.Orientation is VideoOrientation.LeftTop or VideoOrientation.LeftBottom or VideoOrientation.RightTop or VideoOrientation.RightBottom)
                        displayRatio = 1 / displayRatio;
                    ResizeScreen();
                }
                Placeholder.Visibility = Visibility.Collapsed;
            }
            current.Volume = (int)Volume.Value;
            current.Mute = previewing || muted;
            current.Time = positionUs / 1000;
            if (playing) current.SetPause(false);
            ready.TrySetResult();
        });
        void Fail(string message = "LibVLC 无法播放此素材，请检查文件是否可读或已损坏。")
        {
            if (player != current) return;
            playing = false;
            Picture.Visibility = Visibility.Collapsed;
            Placeholder.Visibility = Visibility.Visible;
            Error.Text = message;
            Placeholder.Text = "播放失败";
            ready.TrySetException(new InvalidOperationException(message));
            _ = ready.Task.Exception;
            PlaybackFailed?.Invoke();
        }
        current.EncounteredError += (_, _) => Dispatcher.InvokeAsync(() => Fail());
        current.EndReached += (_, _) => Dispatcher.InvokeAsync(() =>
        {
            if (player != current) return;
            positionUs = durationUs;
            playing = false;
            ended = true;
            PlayButton.Content = "▶";
            UpdateClock();
        });
        BuildSteps(hasVideo);
        Scrubber.Maximum = durationUs;
        UpdateClock();
        if (hasVideo)
        {
            startVideo = () =>
            {
                Picture.ApplyTemplate();
                Picture.UpdateLayout();
                Picture.MediaPlayer = current;
                if (current.Hwnd == IntPtr.Zero) Fail("未能连接工作台的视频画面。");
                else if (!current.Play()) Fail();
            };
            Picture.Visibility = Visibility.Visible;
            QueueVideoStart();
        }
        else if (!current.Play()) Fail();
    }

    public Task WaitUntilReadyAsync(CancellationToken token) => (opened?.Task ?? Task.CompletedTask)
        .WaitAsync(TimeSpan.FromSeconds(15), token);

    public void Seek(long us)
    {
        positionUs = Math.Clamp(us, 0, durationUs);
        if (IsReady && ended)
        {
            player!.Stop();
            player.Play();
        }
        else if (IsReady) player!.Time = positionUs / 1000;
        UpdateClock(useRequestedPosition: true);
    }

    public void Pause()
    {
        if (playing && IsReady) positionUs = PositionUs;
        playing = false;
        if (IsReady && !ended) player!.SetPause(true);
        PlayButton.Content = "▶";
    }

    public void PlayPreview()
    {
        previewing = true;
        if (player is not null) player.Mute = true;
        Play();
    }

    public void StopPreview()
    {
        if (!previewing) return;
        Pause();
        previewing = false;
        if (player is not null) player.Mute = muted;
    }

    public void UpdateClock(bool useRequestedPosition = false)
    {
        if (dragging) return;
        updating = true;
        Scrubber.Value = useRequestedPosition ? positionUs : PositionUs;
        updating = false;
        Clock.Text = $"{Timing.Format((long)Scrubber.Value)} / {Timing.Format(durationUs)}";
    }

    public void Close()
    {
        dragging = false;
        startVideo = null;
        var previous = player;
        player = null;
        opened?.TrySetCanceled();
        opened = null;
        previous?.Stop();
        Picture.MediaPlayer = null;
        Picture.Visibility = Visibility.Collapsed;
        previous?.Dispose();
        positionUs = 0;
        playing = previewing = ended = false;
        PlayButton.Content = "▶";
    }

    private void Play()
    {
        if (!IsReady) return;
        if (positionUs >= durationUs) Seek(0);
        if (!ended) player!.SetPause(false);
        playing = true;
        PlayButton.Content = "Ⅱ";
    }

    private void TogglePlay(object sender, RoutedEventArgs e)
    {
        var wasPlaying = playing;
        UserInteraction?.Invoke();
        if (wasPlaying) Pause();
        else Play();
    }

    private void ToggleMute(object sender, RoutedEventArgs e)
    {
        muted = !muted;
        if (player is not null) player.Mute = previewing || muted;
        MuteButton.Content = muted ? "\uE74F" : "\uE767";
    }

    private void ChangeVolume(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (player is not null) player.Volume = (int)e.NewValue;
    }

    private void Scrub(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (updating || player is null) return;
        if (dragging)
        {
            Clock.Text = $"{Timing.Format((long)e.NewValue)} / {Timing.Format(durationUs)}";
            return;
        }
        UserInteraction?.Invoke();
        Seek((long)e.NewValue);
    }

    private void StartScrub(object sender, DragStartedEventArgs e)
    {
        dragging = true;
        UserInteraction?.Invoke();
    }

    private void FinishScrub(object sender, DragCompletedEventArgs e)
    {
        if (!dragging) return;
        dragging = false;
        if (!e.Canceled) Seek((long)Scrubber.Value);
        else UpdateClock();
    }

    private void ViewportSizeChanged(object sender, SizeChangedEventArgs e) => ResizeScreen();

    private void ResizeScreen()
    {
        var height = Viewport.ActualHeight;
        if (displayRatio > 0) height = Math.Min(height, Viewport.ActualWidth / displayRatio);
        Screen.Height = height;
        Screen.Width = displayRatio > 0 ? height * displayRatio : Viewport.ActualWidth;
    }

    private void BuildSteps(bool hasVideo)
    {
        Steps.Children.Clear();
        var labels = hasVideo ? new[] { "−1s", "−5帧", "−1帧", "+1帧", "+5帧", "+1s" }
            : ["−1s", "−100ms", "−10ms", "+10ms", "+100ms", "+1s"];
        for (var i = 0; i < labels.Length; i++)
        {
            var index = i;
            var button = new Button { Content = labels[i], ToolTip = "暂停并移动播放位置" };
            button.Click += (_, _) =>
            {
                UserInteraction?.Invoke();
                Pause();
                var frame = (long)Math.Round(1_000_000.0 / fps);
                long[] deltas = hasVideo ? [-1_000_000, -5 * frame, -frame, frame, 5 * frame, 1_000_000]
                    : [-1_000_000, -100_000, -10_000, 10_000, 100_000, 1_000_000];
                Seek(PositionUs + deltas[index]);
            };
            Steps.Children.Add(button);
        }
        if (!hasVideo) return;
        var fpsButton = new Button { Content = $"{fps} fps", ToolTip = "切换 60 / 30 fps 步进基准" };
        fpsButton.Click += (_, _) =>
        {
            fps = fps == 60 ? 30 : 60;
            fpsButton.Content = $"{fps} fps";
        };
        Steps.Children.Add(fpsButton);
    }
}
