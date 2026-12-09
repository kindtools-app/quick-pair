using System.Text.RegularExpressions;

namespace DeviceTray.Core.Services;

/// <summary>
/// How Quick Pair starts Volume Leveler. The target comes only from a verified connection (the path of the process
/// that served the Leveler's pipe) or from the Leveler's own Run value; it is checked again before every use.
/// </summary>
public static partial class LevelerLaunch
{
    public const string ExeName = "VolumeLeveler.exe";

    /// <summary>The Application Id in the Leveler's MSIX manifest.</summary>
    public const string PackageAppId = "VolumeLeveler";

    private const string AppsFolderPrefix = @"shell:AppsFolder\";

    /// <summary>
    /// Exe path for a normal install; for an MSIX install (under WindowsApps, which cannot be started directly)
    /// "shell:AppsFolder\&lt;family name&gt;!VolumeLeveler". Null when the path does not look like the Leveler.
    /// </summary>
    public static string? FromServerPath(string? path)
    {
        if (!IsLevelerExe(path)) return null;
        var parts = path!.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        int apps = Array.FindIndex(parts, p => p.Equals("WindowsApps", StringComparison.OrdinalIgnoreCase));
        if (apps < 0) return path;
        if (apps + 1 >= parts.Length) return null;

        // Package folder: Name_Version_Arch_ResourceId_PublisherId → family name Name_PublisherId.
        var folder = parts[apps + 1].Split('_');
        if (folder.Length != 5) return null;
        var target = $"{AppsFolderPrefix}{folder[0]}_{folder[4]}!{PackageAppId}";
        return IsValid(target) ? target : null;
    }

    /// <summary>The Leveler's Run value ("\"C:\…\VolumeLeveler.exe\" --minimized") → exe path, or null.</summary>
    public static string? FromRunValue(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        value = value.Trim();
        string path = value.StartsWith('"') && value.IndexOf('"', 1) is int end and > 1 ? value[1..end] : value.Split(' ')[0];
        return IsLevelerExe(path) ? path : null;
    }

    /// <summary>A target Quick Pair may start: an absolute local path to VolumeLeveler.exe, or the package id form.</summary>
    public static bool IsValid(string? target) =>
        target is not null && (IsLevelerExe(target) || PackageTarget().IsMatch(target));

    public static bool IsPackageTarget(string target) => target.StartsWith(AppsFolderPrefix, StringComparison.OrdinalIgnoreCase);

    private static bool IsLevelerExe(string? path) =>
        path is { Length: > 3 and < 1024 }
        && char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] == '\\' // local drive only, no UNC or relative paths
        && path.IndexOfAny(['"', '\0', '\n', '\r', '*', '?', '<', '>', '|']) < 0
        && !path.Contains(@"\..\", StringComparison.Ordinal)
        && path.EndsWith(@"\" + ExeName, StringComparison.OrdinalIgnoreCase);

    [GeneratedRegex(@"^shell:AppsFolder\\[A-Za-z0-9.\-]{1,50}_[a-z0-9]{13}!VolumeLeveler$", RegexOptions.CultureInvariant)]
    private static partial Regex PackageTarget();
}
