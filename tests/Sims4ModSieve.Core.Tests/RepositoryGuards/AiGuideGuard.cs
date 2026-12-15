using System.Net;
using System.Text.RegularExpressions;

namespace Sims4ModSieve.Core.Tests.RepositoryGuards;

// AI-GUIDE.md 随 CLI 嵌入并装进安装目录，读它的是玩家电脑上的 AI，手里没有仓库。
// 相对路径（docs/…、某某.md）在那边打不开，只能写成完整的 http(s) 链接或把内容直接写进指南。
internal static class AiGuideGuard
{
    public const string GuidePath = "AI-GUIDE.md";

    private static readonly Regex BareRepositoryPath = new(
        @"(?<![\w/\\.%-])(?:\.{1,2}[/\\])?(?:docs|src|tests|eng)[/\\][^\s)\]>`'""，。；）]+",
        RegexOptions.IgnoreCase);

    private static readonly Regex BareMarkdownFile = new(
        @"(?<![\w/\\.%-])[\p{L}\p{N}_.-]+\.md\b",
        RegexOptions.IgnoreCase);

    public static List<GuardFinding> Scan(string root)
    {
        var findings = new List<GuardFinding>();
        var path = Path.Combine(root, GuidePath);
        if (!File.Exists(path)) return findings;
        var text = File.ReadAllText(path);

        foreach (var link in MarkdownLinkGuard.Links(text))
        {
            var target = WebUtility.HtmlDecode(link.Target).Trim();
            if (Regex.IsMatch(target, @"^(?:https?|mailto):", RegexOptions.IgnoreCase)) continue;
            Add(link.Offset, link.Target, $"链接 {link.Target} 不是完整网址");
        }

        foreach (var regex in new[] { BareRepositoryPath, BareMarkdownFile })
            foreach (Match match in regex.Matches(text))
            {
                if (match.Value.Equals(GuidePath, StringComparison.OrdinalIgnoreCase)) continue;
                if (InsideUrl(text, match.Index)) continue;
                Add(match.Index, match.Value, $"出现仓库内文档路径 {match.Value}");
            }

        return findings
            .GroupBy(item => (item.Line, item.Key))
            .Select(group => group.First())
            .ToList();

        void Add(int offset, string key, string problem) => findings.Add(new("B9", GuidePath,
            RepositoryFiles.Line(text, offset), key, problem + "：AI-GUIDE 随 CLI 分发，读者没有仓库，打不开相对路径",
            "请改成完整的 https://github.com/stella-wood/Sims4ModSieve/blob/main/… 链接，或把需要的内容直接写进指南"));
    }

    // 路径若是某个 http(s) 网址的一部分（同一段不含空白的文字以 http:// 或 https:// 开头），不算相对路径。
    private static bool InsideUrl(string text, int index)
    {
        var start = index;
        while (start > 0 && !char.IsWhiteSpace(text[start - 1]) && text[start - 1] is not '(' and not '<' and not '[') start--;
        return Regex.IsMatch(text.AsSpan(start, index - start).ToString(), @"^https?://", RegexOptions.IgnoreCase);
    }
}
