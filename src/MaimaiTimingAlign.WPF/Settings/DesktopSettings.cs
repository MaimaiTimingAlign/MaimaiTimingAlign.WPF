using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MaimaiTimingAlign.WPF;

public enum DesktopTheme { System, Light, Dark }

internal sealed record DesktopSettings
{
    internal const string DefaultNameTemplate = "{video}-{type}";
    private static readonly string SettingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MaimaiTimingAlign", "settings.json");
    private static readonly Regex Tokens = new(@"\{(video|source|type)\}|[{}]");
    private static readonly Regex ReservedName = new(
        @"^(CON|PRN|AUX|NUL|COM[1-9¹²³]|LPT[1-9¹²³])$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public DesktopTheme Theme { get; init; }
    public string OutputDirectory { get; init; } = "";
    public string NameTemplate { get; init; } = DefaultNameTemplate;
    public string FfmpegDirectory { get; init; } = "";

    internal static DesktopSettings Load()
    {
        try
        {
            var settings = JsonSerializer.Deserialize<DesktopSettings>(File.ReadAllText(SettingsPath));
            if (settings is null) return new();

            return settings with
            {
                Theme = Enum.IsDefined(settings.Theme) ? settings.Theme : DesktopTheme.System,
                OutputDirectory = GetAbsoluteDirectory(settings.OutputDirectory),
                NameTemplate = IsValidTemplate(settings.NameTemplate) ? settings.NameTemplate : DefaultNameTemplate,
                FfmpegDirectory = GetAbsoluteDirectory(settings.FfmpegDirectory)
            };
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return new(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            Trace.TraceWarning("无法读取桌面设置：{0}", ex.Message);
            return new();
        }
    }

    internal void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
        var temp = $"{SettingsPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(this));
            File.Move(temp, SettingsPath, overwrite: true);
        }
        finally
        {
            try { File.Delete(temp); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Trace.TraceWarning(ex.Message); }
        }
    }

    internal static string GetAbsoluteDirectory(string? value) =>
        !string.IsNullOrWhiteSpace(value) && Path.IsPathFullyQualified(value)
        && value.IndexOfAny(Path.GetInvalidPathChars()) < 0 ? value : "";

    internal static bool IsValidTemplate(string? value) =>
        !string.IsNullOrWhiteSpace(value) && value.IndexOfAny(Path.GetInvalidFileNameChars()) < 0
        && TryFormat(value, "录像", "音源", "aligned") is not null
        && TryFormat(value, "录像", "音源", "edited") is not null;

    internal string FormatFileName(string video, string source, string type)
    {
        var videoName = Path.GetFileNameWithoutExtension(video);
        var sourceName = Path.GetFileNameWithoutExtension(source);
        var name = TryFormat(NameTemplate, videoName, sourceName, type)
            ?? TryFormat(DefaultNameTemplate, videoName, sourceName, type)
            ?? type;
        return name + ".mp4";
    }

    private static string? TryFormat(string template, string video, string source, string type)
    {
        if (template.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase)) template = template[..^4];
        var name = Tokens.Replace(template, match => match.Groups[1].Value switch
        {
            "video" => video,
            "source" => source,
            "type" => type,
            _ => "\0"
        }).TrimEnd(' ', '.');

        if (name.Length is 0 or > 251 || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
            || ReservedName.IsMatch(name.Split('.', 2)[0].TrimEnd())) return null;
        return name;
    }
}
