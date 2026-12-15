using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;

namespace Sims4ModSieve.Core.Tests.RepositoryGuards;

internal static class MarkdownLinkGuard
{
    internal sealed record Link(int Offset, string Target);

    public static List<GuardFinding> Scan(string root)
    {
        var findings = new List<GuardFinding>();
        var anchors = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var path in RepositoryFiles.Enumerate(root, ".md"))
        {
            var text = File.ReadAllText(path);
            foreach (var link in Links(text))
            {
                var target = WebUtility.HtmlDecode(link.Target);
                target = Regex.Replace(target, @"\\([\p{P}\p{S}])", "$1");
                if (Regex.IsMatch(target, @"^https?://", RegexOptions.IgnoreCase)) continue;
                target = Uri.UnescapeDataString(target);
                if (Regex.IsMatch(target, @"^(?:[a-zA-Z]:|[/\\]|~[/\\]|file:)", RegexOptions.IgnoreCase))
                {
                    Add("禁止本机绝对路径或仓库根路径", "请使用相对当前 Markdown 文件的仓库内路径");
                    continue;
                }
                if (target.StartsWith("missing-reference-definition:", StringComparison.Ordinal))
                {
                    Add("引用式链接缺少定义", "请补上对应的 [名称]: 相对路径 定义");
                    continue;
                }
                // mailto 等非文件协议没有仓库内目标。
                if (Regex.IsMatch(target, @"^[a-zA-Z][a-zA-Z0-9+.-]*:")) continue;
                var pieces = target.Split('#', 2);
                var local = pieces[0].Split('?', 2)[0].Replace('\\', '/');
                var destination = local.Length == 0 ? path : Path.GetFullPath(local, Path.GetDirectoryName(path)!);
                if (!RepositoryFiles.ExistsWithExactCase(root, destination))
                {
                    Add("目标不存在、大小写不符或超出仓库：" + RepositoryFiles.Relative(root, destination), "请修正相对路径和大小写");
                    continue;
                }
                if (pieces.Length < 2 || pieces[1].Length == 0) continue;
                if (File.Exists(destination) && Regex.Match(pieces[1], @"^L(?<start>\d+)(?:-L(?<end>\d+))?$") is { Success: true } line)
                {
                    var start = int.Parse(line.Groups["start"].Value, CultureInfo.InvariantCulture);
                    var end = line.Groups["end"].Success ? int.Parse(line.Groups["end"].Value, CultureInfo.InvariantCulture) : start;
                    if (start < 1 || end < start || end > File.ReadLines(destination).Count())
                        Add("源码行号锚点超出文件范围：#" + pieces[1], "请更新行号或移除已失效的行号锚点");
                }
                else if (Path.GetExtension(destination).Equals(".md", StringComparison.OrdinalIgnoreCase))
                {
                    if (!anchors.TryGetValue(destination, out var ids))
                        anchors[destination] = ids = Anchors(File.ReadAllText(destination));
                    if (!ids.Contains(pieces[1])) Add("Markdown 锚点不存在：#" + pieces[1], "请使用目标文件标题生成的 GitHub 锚点或显式 HTML id/name");
                }

                void Add(string problem, string fix) => findings.Add(new("B5", RepositoryFiles.Relative(root, path),
                    RepositoryFiles.Line(text, link.Offset), link.Target, $"链接 {link.Target}：{problem}",
                    fix + $"；已确认的旧断链见 {RepositoryFiles.GuardDirectory}/Baseline.json，新增例外需逐条说明理由"));
            }
        }
        return findings;
    }

    internal static IEnumerable<Link> Links(string text)
    {
        var masked = MaskCode(text, inline: true);
        var definitions = new Dictionary<string, Link>(StringComparer.OrdinalIgnoreCase);
        var definitionSpans = new List<(int Start, int End)>();
        foreach (Match match in Regex.Matches(masked, @"(?m)^ {0,3}\[(?<id>[^\]\n]+)\]:[ \t]*"))
        {
            if (!ReadDestination(masked, match.Index + match.Length, out var target, out var end)) continue;
            var link = new Link(match.Index, target);
            definitions[ReferenceId(match.Groups["id"].Value)] = link;
            definitionSpans.Add((match.Index, end));
            yield return link;
        }
        var consumed = 0;
        foreach (Match match in Regex.Matches(masked, @"(?<!\\)\[(?<label>(?:\\.|[^\[\]\\]|\[(?:\\.|[^\[\]\\])*\])*)\]"))
        {
            if (match.Index < consumed || definitionSpans.Any(span => match.Index >= span.Start && match.Index < span.End)) continue;
            var end = match.Index + match.Length;
            if (end < masked.Length && masked[end] == '(' && ReadDestination(masked, end + 1, out var target, out var destinationEnd))
            {
                consumed = destinationEnd;
                yield return new(match.Index, target);
                continue;
            }
            var id = match.Groups["label"].Value;
            if (end < masked.Length && masked[end] == '[')
            {
                var close = masked.IndexOf(']', end + 1);
                if (close < 0) continue;
                var explicitId = masked[(end + 1)..close];
                if (explicitId.Length > 0) id = explicitId;
                consumed = close + 1;
                if (!definitions.ContainsKey(ReferenceId(id)))
                    yield return new(match.Index, "missing-reference-definition:" + id);
            }
            // 定义本身已经检查过；同一定义被引用多次不需要重复登记例外。
        }
        foreach (Match match in Regex.Matches(masked, "<(?:a|img)\\b[^>]*?\\b(?:href|src)\\s*=\\s*[\"'](?<target>[^\"']+)[\"'][^>]*>", RegexOptions.IgnoreCase))
            yield return new(match.Index, match.Groups["target"].Value);
        foreach (Match match in Regex.Matches(masked, @"<(?<target>(?:file:|[a-zA-Z]:[/\\]|/home/)[^>\n]+)>"))
            yield return new(match.Index, match.Groups["target"].Value);
    }

    private static string ReferenceId(string value) => Regex.Replace(value.Trim(), @"\s+", " ");

    private static bool ReadDestination(string text, int start, out string target, out int end)
    {
        while (start < text.Length && char.IsWhiteSpace(text[start])) start++;
        end = start;
        target = "";
        if (start == text.Length) return false;
        if (text[start] == '<')
        {
            end = text.IndexOf('>', start + 1);
            if (end < 0) return false;
            target = text[(start + 1)..end++];
            return true;
        }
        var depth = 0;
        while (end < text.Length)
        {
            var character = text[end];
            if (character == '\\' && end + 1 < text.Length) { end += 2; continue; }
            if (character == '(') depth++;
            if (character == ')' && depth-- == 0) break;
            if (char.IsWhiteSpace(character)) break;
            end++;
        }
        target = text[start..end];
        return target.Length > 0;
    }

    internal static HashSet<string> Anchors(string text)
    {
        var masked = MaskCode(text, inline: false);
        var result = new HashSet<string>(StringComparer.Ordinal);
        foreach (Match match in Regex.Matches(masked, "<[^>]+\\b(?:id|name)\\s*=\\s*[\"'](?<id>[^\"']+)[\"'][^>]*>", RegexOptions.IgnoreCase))
            result.Add(WebUtility.HtmlDecode(match.Groups["id"].Value));
        var headings = Regex.Matches(masked, @"(?m)^ {0,3}#{1,6}[ \t]+(?<atx>.+?)[ \t]*#*[ \t]*\r?$|^ {0,3}(?<setext>[^\r\n]+)\r?\n {0,3}(?:=+|-+)[ \t]*\r?$");
        foreach (Match heading in headings)
        {
            var title = heading.Groups["atx"].Success ? heading.Groups["atx"].Value : heading.Groups["setext"].Value;
            title = Regex.Replace(title, @"!?\[([^\]]+)\]\([^)]*\)", "$1");
            title = WebUtility.HtmlDecode(Regex.Replace(title, "<[^>]*>", ""));
            title = Regex.Replace(title, @"\\([\p{P}\p{S}])", "$1").Replace("`", "").Replace("*", "").Replace("~", "");
            var slug = string.Concat(title.Trim().ToLowerInvariant().EnumerateRunes().Where(rune =>
                rune.Value is '-' or '_' || RuneCategoryAllowed(System.Text.Rune.GetUnicodeCategory(rune)))
                .Select(rune => System.Text.Rune.IsWhiteSpace(rune) ? "-" : rune.ToString()));
            var unique = slug;
            for (var duplicate = 1; !result.Add(unique); duplicate++) unique = slug + "-" + duplicate;
        }
        return result;
    }

    private static bool RuneCategoryAllowed(UnicodeCategory category) => category is UnicodeCategory.UppercaseLetter
        or UnicodeCategory.LowercaseLetter or UnicodeCategory.TitlecaseLetter or UnicodeCategory.ModifierLetter
        or UnicodeCategory.OtherLetter or UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark
        or UnicodeCategory.DecimalDigitNumber or UnicodeCategory.LetterNumber or UnicodeCategory.OtherNumber
        or UnicodeCategory.SpaceSeparator or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator;

    private static string MaskCode(string text, bool inline)
    {
        var characters = text.ToCharArray();
        var fence = '\0';
        var fenceLength = 0;
        var offset = 0;
        foreach (var line in text.Split('\n'))
        {
            var match = Regex.Match(line, @"^ {0,3}(?<fence>`{3,}|~{3,})(?<rest>.*)$");
            var wasFenced = fence != '\0';
            if (match.Success)
            {
                var marker = match.Groups["fence"].Value;
                if (fence == '\0') { fence = marker[0]; fenceLength = marker.Length; }
                else if (marker[0] == fence && marker.Length >= fenceLength && match.Groups["rest"].Value.Trim().Length == 0) fence = '\0';
            }
            if (wasFenced || fence != '\0') Array.Fill(characters, ' ', offset, line.Length);
            offset += line.Length + 1;
        }
        foreach (Match comment in Regex.Matches(new string(characters), @"<!--[\s\S]*?-->"))
            for (var i = comment.Index; i < comment.Index + comment.Length; i++) if (characters[i] != '\n') characters[i] = ' ';
        if (inline)
            foreach (Match code in Regex.Matches(new string(characters), @"(?<!`)(?<ticks>`+)(?!`)[\s\S]*?(?<!`)\k<ticks>(?!`)"))
                for (var i = code.Index; i < code.Index + code.Length; i++) if (characters[i] != '\n') characters[i] = ' ';
        return new string(characters);
    }
}
