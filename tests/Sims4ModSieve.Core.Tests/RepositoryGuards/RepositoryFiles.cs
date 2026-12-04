using System.Xml;
using System.Xml.Linq;

namespace Sims4ModSieve.Core.Tests.RepositoryGuards;

internal sealed record GuardFinding(string Rule, string File, int Line, string Key, string Problem, string Fix)
{
    public override string ToString() => $"{File}:{Line}: {Rule} {Problem}。{Fix}";
}

internal sealed record GuardException(string Rule, string File, int Line, string Key, string Reason);

internal static class RepositoryFiles
{
    public const string GuardDirectory = "tests/Sims4ModSieve.Core.Tests/RepositoryGuards";

    public static string FindRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "Sims4ModSieve.sln"))) return directory.FullName;
        throw new InvalidOperationException("找不到 Sims4ModSieve.sln；请在仓库检出目录内运行守护测试。");
    }

    public static IEnumerable<string> Enumerate(string root, string extension)
    {
        foreach (var file in Directory.EnumerateFiles(root).Order(StringComparer.Ordinal))
            if (Path.GetExtension(file).Equals(extension, StringComparison.OrdinalIgnoreCase)) yield return file;
        foreach (var directory in Directory.EnumerateDirectories(root).Order(StringComparer.Ordinal))
        {
            var name = Path.GetFileName(directory);
            if (name.StartsWith('.') || name is "bin" or "obj" or "artifacts" or "TestResults" or "spikes"
                || (File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0) continue;
            foreach (var file in Enumerate(directory, extension)) yield return file;
        }
    }

    public static string Relative(string root, string path) => Path.GetRelativePath(root, path).Replace('\\', '/');
    public static int Line(XObject node) => ((IXmlLineInfo)node).LineNumber;
    public static int Line(string text, int offset) => 1 + text.AsSpan(0, offset).Count('\n');
    public static XDocument Xml(string path) => XDocument.Load(path, LoadOptions.SetLineInfo);

    // File.Exists 在 Windows 不检查大小写；逐级比较以保证两种系统得到同一结论。
    public static bool ExistsWithExactCase(string root, string path)
    {
        var relative = Relative(root, Path.TrimEndingDirectorySeparator(path));
        if (relative == ".." || relative.StartsWith("../", StringComparison.Ordinal)) return false;
        var current = root;
        foreach (var segment in relative.Split('/'))
        {
            if (segment == ".") continue;
            if (!Directory.Exists(current)) return false;
            var entry = Directory.EnumerateFileSystemEntries(current)
                .FirstOrDefault(entry => Path.GetFileName(entry).Equals(segment, StringComparison.Ordinal));
            if (entry is null) return false;
            current = entry;
        }
        return File.Exists(current) || Directory.Exists(current);
    }

    public static List<GuardFinding> Unexpected(IEnumerable<GuardFinding> findings, IEnumerable<GuardException> exceptions)
    {
        var remaining = exceptions.ToList();
        var errors = new List<GuardFinding>();
        foreach (var finding in findings)
        {
            var index = remaining.FindIndex(item => item.Rule == finding.Rule && item.File == finding.File && item.Key == finding.Key);
            if (index < 0) errors.Add(finding);
            else
            {
                if (string.IsNullOrWhiteSpace(remaining[index].Reason))
                    errors.Add(finding with { Problem = "例外理由为空", Fix = "请填写此例外的具体用途和范围，或移除例外" });
                remaining.RemoveAt(index);
            }
        }
        errors.AddRange(remaining.Select(item => new GuardFinding(item.Rule, item.File, item.Line, item.Key,
            "例外已失效或理由为空", $"请从 {GuardDirectory} 对应 JSON 中移除已失效条目，例外必须有具体理由")));
        return errors;
    }
}
