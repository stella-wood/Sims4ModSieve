using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using Sims4ModSieve.Caching;
using Sims4ModSieve.Core.Duplicates;
using Sims4ModSieve.Core.Settings;

namespace Sims4ModSieve.Desktop.Services;

public sealed record DiagnosticLog(string Name, string Content, bool HasContent, bool IsTruncated, bool ReadFailed);

public sealed partial class SettingsSupportService
{
    public const int MaximumLogCharacters = 65_536;
    public const string ProjectUrl = "https://github.com/stella-wood/Sims4ModSieve";
    public const string AfdianUrl = "https://ifdian.net/a/stella063";
    private readonly string documentsDirectory;
    private readonly string applicationDirectory;
    private readonly Action<string> openTarget;
    private readonly Action<string> copyText;
    private readonly Func<Stream?> openSupporters;
    private readonly Func<string?> findDefaultGameFolder;

    public SettingsSupportService(string? localApplicationData = null, string? documentsDirectory = null,
        string? applicationDirectory = null, Action<string>? openTarget = null, Action<string>? copyText = null,
        Func<Stream?>? openSupporters = null, Func<string?>? findDefaultGameFolder = null)
    {
        LogDirectory = Path.Combine(localApplicationData ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Sims4ModSieve");
        this.documentsDirectory = documentsDirectory ?? Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        this.applicationDirectory = applicationDirectory ?? AppContext.BaseDirectory;
        this.openTarget = openTarget ?? (target => Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }));
        this.copyText = copyText ?? Clipboard.SetText;
        this.openSupporters = openSupporters ?? (() => typeof(SettingsSupportService).Assembly
            .GetManifestResourceStream("Sims4ModSieve.Desktop.Assets.supporters.json"));
        this.findDefaultGameFolder = findDefaultGameFolder ?? (() => GamePackageInventory.FindDefaultInstallation().Root);
    }

    public void OpenRecycleBin() => openTarget("shell:RecycleBinFolder");

    public string LogDirectory { get; }
    public string ApplicationDirectory => Path.TrimEndingDirectorySeparator(applicationDirectory);
    public string ProductVersion => typeof(SettingsSupportService).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]
        ?? typeof(SettingsSupportService).Assembly.GetName().Version?.ToString() ?? string.Empty;
    public string SystemVersion => Environment.OSVersion.VersionString;

    public string? FindDefaultFolder(string kind) => kind == "Game"
        ? findDefaultGameFolder() : DuplicateSettingsStore.FindDefaultFolder(kind, documentsDirectory);

    public string GetApplicationLocationWarning(string? modsRoot, string? trayRoot, IEnumerable<string>? scanRoots = null)
    {
        var guard = new ApplicationDirectoryGuard(applicationDirectory);
        foreach (var root in new[] { modsRoot, trayRoot, FindDefaultFolder("Mods"), FindDefaultFolder("Tray") }
            .Concat(scanRoots ?? []))
        {
            if (root is not null && guard.IsLocatedWithin(root))
                return UiText.Settings_ApplicationLocationWarning;
        }
        return string.Empty;
    }

    public async Task<IReadOnlyList<DiagnosticLog>> ReadDiagnosticsAsync()
    {
        var logs = new List<DiagnosticLog>();
        foreach (var name in new[] { "application-error.log", "startup-error.log" })
        {
            try
            {
                await using var stream = new FileStream(Path.Combine(LogDirectory, name), FileMode.Open,
                    FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096, useAsync: true);
                using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
                var buffer = new char[MaximumLogCharacters + 1];
                var count = await reader.ReadBlockAsync(buffer.AsMemory());
                var truncated = count > MaximumLogCharacters;
                var content = RedactDiagnosticPaths(new string(buffer, 0, Math.Min(count, MaximumLogCharacters)));
                if (truncated) content += UiText.Settings_LogTruncated;
                logs.Add(new DiagnosticLog(name, content, !string.IsNullOrWhiteSpace(content), truncated, false));
            }
            catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
            {
                logs.Add(new DiagnosticLog(name, UiText.Settings_LogMissing, false, false, false));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                logs.Add(new DiagnosticLog(name, UiText.Settings_LogReadFailed, false, false, true));
            }
        }
        return logs;
    }

    public static string RedactDiagnosticPaths(string text)
    {
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrEmpty(profile))
        {
            var parent = Path.GetDirectoryName(profile);
            if (!string.IsNullOrEmpty(parent))
            {
                text = text.Replace(profile.Replace("\\", "\\\\"), parent.Replace("\\", "\\\\") + "\\\\<用户>", StringComparison.OrdinalIgnoreCase);
                text = text.Replace(profile, parent + "\\<用户>", StringComparison.OrdinalIgnoreCase);
            }
        }
        return Regex.Replace(text, @"(\b[A-Z]:(?:\\+|/+)Users(?:\\+|/+))([^\\/\r\n""<>]+)", "$1<用户>", RegexOptions.IgnoreCase);
    }

    public string BuildDiagnosticText(IReadOnlyList<DiagnosticLog> logs) => RedactDiagnosticPaths(
        string.Format(UiText.Settings_DiagnosticHeader, ProductVersion, SystemVersion) +
        string.Join("\n\n", logs.Select(log =>
        {
            var kind = log.Name switch
            {
                "application-error.log" => UiText.Settings_LogKindRuntime,
                "startup-error.log" => UiText.Settings_LogKindStartup,
                _ => string.Empty,
            };
            var content = log.HasContent || log.ReadFailed ? log.Content : string.Format(UiText.Settings_NoErrorsWithReason, log.Content);
            return $"[{log.Name}{kind}]\n{content}";
        })));

    public void OpenFolder(string path)
    {
        if (!Directory.Exists(path)) throw new DirectoryNotFoundException("文件夹不可访问");
        openTarget(Path.GetFullPath(path));
    }

    public void OpenProjectPage(bool feedback = false) => openTarget(feedback ? ProjectUrl + "/issues" : ProjectUrl);
    public void OpenAfdianPage() => openTarget(AfdianUrl);

    public void OpenReleasePage(string url)
    {
        if (UpdateCheckService.IsReleaseUrl(url)) openTarget(url);
    }

    public void CopyAiPrompt(string prompt) => copyText(prompt);
    public void CopyDiagnosticText(IReadOnlyList<DiagnosticLog> logs) => copyText(BuildDiagnosticText(logs));

    public string OpenLicenseDocument(string document)
    {
        if (document is not ("LICENSE" or "THIRD-PARTY-NOTICES.md")) throw new ArgumentException("未知的许可文件", nameof(document));
        return File.ReadAllText(Path.Combine(applicationDirectory, document));
    }
}
