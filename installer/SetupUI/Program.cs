using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using WixToolset.BootstrapperApplicationApi;

namespace SetupUI;

internal static class Program
{
    private static void Main() => ManagedBootstrapperApplication.Run(new SetupApplication());
}

internal sealed class SetupApplication : BootstrapperApplication
{
    private const string ProjectFolder = "MaimaiTimingAlign";
    private const string DefaultFolder = "[ProgramFiles64Folder]" + ProjectFolder;
    private const string FolderVariable = "InstallFolder";
    private const string RuntimeVariable = "InstallDesktopRuntime";
    private const string FfmpegVariable = "InstallFfmpeg";

    private IBootstrapperCommand command = null!;
    private SetupWindow window = null!;
    private IntPtr owner;
    private bool interactive;
    private bool busy;
    private bool finished;
    private bool newerBundleInstalled;
    private string? previousBundle;
    private Version? previousVersion;
    private LaunchAction action;
    private int exitCode = 1602;

    protected override void OnCreate(CreateEventArgs args)
    {
        base.OnCreate(args);
        command = args.Command;
    }

    protected override void Run()
    {
        try
        {
            interactive = command.Display == Display.Full;
            window = new SetupWindow();
            window.Browse.Click += (_, _) => Browse();
            window.Primary.Click += (_, _) => PrimaryClick();
            window.Remove.Click += (_, _) => Begin(LaunchAction.Uninstall);
            window.Closing += (_, args) => args.Cancel = busy;
            window.Closed += (_, _) => window.Dispatcher.BeginInvokeShutdown(DispatcherPriority.Normal);

            if (command.Action == LaunchAction.Help)
            {
                if (interactive)
                    MessageBox.Show("双击开始安装。命令行支持 /quiet、/passive、/repair 和 /uninstall。", window.Title);
                exitCode = 0;
                return;
            }

            owner = new WindowInteropHelper(window).EnsureHandle();
            if (command.Display != Display.None)
                window.Show();

            busy = true;
            engine.Detect(owner);
            Dispatcher.Run();
        }
        catch (Exception ex)
        {
            exitCode = Marshal.GetHRForException(ex);
            engine.Log(LogLevel.Error, ex.ToString());
            if (interactive)
                MessageBox.Show(ex.Message, "安装程序错误", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally { engine.Quit(exitCode); }
    }

    protected override void OnDetectRelatedBundle(DetectRelatedBundleEventArgs args)
    {
        if (args.RelationType != RelationType.Upgrade || !Version.TryParse(args.Version, out var version))
            return;

        var current = Version.Parse(engine.GetVariableVersion("WixBundleVersion"));
        if (version > current)
            newerBundleInstalled = true;
        else if (previousVersion == null || version > previousVersion)
        {
            previousVersion = version;
            previousBundle = args.ProductCode;
        }
    }

    protected override void OnDetectComplete(DetectCompleteEventArgs args) => Post(() =>
    {
        busy = false;
        if (args.Status < 0)
        {
            Complete(args.Status);
            return;
        }

        action = command.Action;
        if (newerBundleInstalled && action == LaunchAction.Install && command.Relation == RelationType.None)
        {
            Complete(1638, "此电脑已安装更新版本。");
            return;
        }

        var installed = engine.GetVariableNumeric("WixBundleInstalled") != 0;
        if (installed && (action == LaunchAction.Install || action == LaunchAction.Modify))
            action = LaunchAction.Repair;

        if (!installed && action == LaunchAction.Install && previousBundle != null)
            ReadPreviousOptions(previousBundle);

        if (!interactive || action == LaunchAction.Layout || command.Resume == ResumeType.Reboot)
        {
            Begin(action);
            return;
        }

        if (action != LaunchAction.Install)
        {
            window.Options.Visibility = Visibility.Collapsed;
            window.Primary.Content = action == LaunchAction.Uninstall ? "卸载" : "修复";
            if (action == LaunchAction.Repair && installed)
                window.Remove.Visibility = Visibility.Visible;
            window.Status.Text = action == LaunchAction.Uninstall ? "确认卸载 Maimai Timing Align。" : "可修复或卸载当前版本。";
            window.Primary.IsEnabled = true;
            return;
        }

        window.InstallPath.Text = GetInstallFolder();
        window.DesktopRuntime.IsChecked = engine.GetVariableNumeric(RuntimeVariable) != 0;
        window.Ffmpeg.IsChecked = engine.GetVariableNumeric(FfmpegVariable) != 0;
        if (engine.ContainsVariable("DesktopRuntimeVersion") &&
            engine.CompareVersions(engine.GetVariableVersion("DesktopRuntimeVersion"), "9.0.0") >= 0)
        {
            window.DesktopRuntime.IsChecked = true;
            window.DesktopRuntime.IsEnabled = false;
            window.RuntimeHint.Text = "已检测到兼容的运行时，将跳过此步骤。";
        }

        window.Options.IsEnabled = true;
        window.Primary.IsEnabled = true;
        window.Status.Text = "";
    });

    private void ReadPreviousOptions(string bundle)
    {
        // Upgrade detection can also see a bundle that never completed its first install.
        try
        {
            var folder = engine.GetRelatedBundleVariable(bundle, FolderVariable);
            if (!string.IsNullOrWhiteSpace(folder))
                engine.SetVariableString(FolderVariable, folder, folder == DefaultFolder);

            foreach (var variable in new[] { RuntimeVariable, FfmpegVariable })
            {
                if (long.TryParse(engine.GetRelatedBundleVariable(bundle, variable), out var value))
                    engine.SetVariableNumeric(variable, value);
            }
        }
        catch (Exception ex) when (ex is COMException || ex is System.ComponentModel.Win32Exception)
        {
            engine.Log(LogLevel.Standard, $"Previous installation options unavailable: {ex.Message}");
        }
    }

    private string GetInstallFolder() => Path.GetFullPath(engine.FormatString($"[{FolderVariable}]"));

    private void Browse()
    {
        try
        {
            var parent = FolderPicker.Pick(owner, Path.GetDirectoryName(window.InstallPath.Text));
            if (parent != null)
                window.InstallPath.Text = Path.Combine(parent, ProjectFolder);
            window.Status.Text = "";
        }
        catch (COMException ex)
        {
            engine.Log(LogLevel.Error, ex.ToString());
            window.Status.Text = "无法打开系统目录选择器，请重试。";
        }
    }

    private void PrimaryClick()
    {
        if (finished)
        {
            window.Close();
            return;
        }

        if (action == LaunchAction.Install)
        {
            engine.SetVariableString(FolderVariable, window.InstallPath.Text, false);
            engine.SetVariableNumeric(RuntimeVariable, window.DesktopRuntime.IsChecked == true ? 1 : 0);
            engine.SetVariableNumeric(FfmpegVariable, window.Ffmpeg.IsChecked == true ? 1 : 0);
        }

        Begin(action);
    }

    private void Begin(LaunchAction requestedAction)
    {
        action = requestedAction;
        busy = true;
        window.Options.IsEnabled = false;
        window.Primary.IsEnabled = false;
        window.Remove.Visibility = Visibility.Collapsed;
        window.InstallProgress.Visibility = Visibility.Visible;
        window.Status.Text = "正在处理，请稍候…";
        engine.Plan(action, BundleScope.Default);
    }

    protected override void OnPlanComplete(PlanCompleteEventArgs args) => Post(() =>
    {
        if (args.Status < 0)
            Complete(args.Status);
        else
            engine.Apply(owner);
    });

    protected override void OnProgress(ProgressEventArgs args) => Post(() => window.InstallProgress.Value = args.OverallPercentage);

    protected override void OnApplyComplete(ApplyCompleteEventArgs args) => Post(() =>
    {
        if (args.Status < 0)
            Complete(args.Status);
        else if (args.Restart != ApplyRestart.None)
            Complete(3010, "已完成。请重新启动 Windows。");
        else
            Complete(0, action switch
            {
                LaunchAction.Uninstall => "卸载完成。",
                LaunchAction.Repair => "修复完成。",
                LaunchAction.Layout => "已导出离线安装文件。",
                _ => "安装完成。"
            });
    });

    private void Complete(int status, string? message = null)
    {
        busy = false;
        finished = true;
        exitCode = (status & unchecked((int)0xFFFF0000)) == unchecked((int)0x80070000) ? status & 0xFFFF : status;
        if (!interactive)
        {
            window.Dispatcher.BeginInvokeShutdown(DispatcherPriority.Normal);
            return;
        }

        window.InstallProgress.Visibility = Visibility.Collapsed;
        window.Status.Text = message ?? $"安装程序未能完成（0x{status:X8}）。";
        window.Primary.Content = "关闭";
        window.Primary.IsEnabled = true;
    }

    private void Post(Action action) => window.Dispatcher.BeginInvoke(new Action(() =>
    {
        try { action(); }
        catch (Exception ex)
        {
            engine.Log(LogLevel.Error, ex.ToString());
            Complete(Marshal.GetHRForException(ex));
        }
    }));
}
