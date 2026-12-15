using System.Net;
using System.Text.RegularExpressions;

namespace Sims4ModSieve.Core.Tests.RepositoryGuards;

// AI-GUIDE.md 随 CLI 嵌入并装进安装目录，读它的是玩家电脑上帮玩家查 mod 的 AI。
// 它要知道的都得写在指南里：不许引用仓库里的任何文档，相对路径不行，指向本仓库的网址也不行。
// 给玩家排查用的第三方网页（例如 MCCC 的排查说明）不算仓库文档，可以保留。
internal static class AiGuideGuard
{
    public const string GuidePath = "AI-GUIDE.md";

    private static readonly Regex BareRepositoryPath = new(
        @"(?<![\w/\\.%-])(?:\.{1,2}[/\\])?(?:docs|src|tests|eng)[/\\][^\s)\]>`'""，。；）]+",
        RegexOptions.IgnoreCase);

    private static readonly Regex OwnRepositoryUrl = new(
        @"github\.com/stella-wood/Sims4ModSieve\S*",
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
            // 网址交给下面的 OwnRepositoryUrl 判断，第三方网页可以留。
            if (Regex.IsMatch(target, @"^(?:https?|mailto):", RegexOptions.IgnoreCase)) continue;
            Add(link.Offset, link.Target, $"链接 {link.Target} 指向仓库内文档");
        }

        foreach (Match match in OwnRepositoryUrl.Matches(text))
            Add(match.Index, match.Value, $"出现本仓库网址 {match.Value}");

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
            RepositoryFiles.Line(text, offset), key, problem + "：AI-GUIDE 是给玩家电脑上帮玩家查 mod 的 AI 看的，开发文档跟它无关，它也打不开",
            "请把它真正需要的内容用大白话直接写进指南，用不上的就删掉，不要引用仓库文档"));
    }

    // 路径若是某个 http(s) 网址的一部分（同一段不含空白的文字以 http:// 或 https:// 开头），不算相对路径；
    // 本仓库网址已由 OwnRepositoryUrl 单独拦下。
    private static bool InsideUrl(string text, int index)
    {
        var start = index;
        while (start > 0 && !char.IsWhiteSpace(text[start - 1]) && text[start - 1] is not '(' and not '<' and not '[') start--;
        return Regex.IsMatch(text.AsSpan(start, index - start).ToString(), @"^https?://", RegexOptions.IgnoreCase);
    }
}
