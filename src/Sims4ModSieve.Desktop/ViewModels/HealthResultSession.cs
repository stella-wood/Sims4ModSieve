using Sims4ModSieve.Core.Health;

namespace Sims4ModSieve.Desktop.ViewModels;

internal enum HealthRunState { Initial, Scanning, Complete, Cancelled, Failed }

internal sealed class HealthResultSession
{
    private readonly List<(HealthGroupHeader Header, HealthFindingRow[] Findings)> groups = [];
    private IReadOnlySet<string> sourceWarnings = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    public HealthRunState State { get; set; }
    public string Status { get; set; } = "尚未检查";
    public HealthCheckReport? Report { get; private set; }
    public IReadOnlyList<object> Rows { get; private set; } = [];
    public HealthIssueSeverity? SeverityFilter { get; private set; }
    public bool HasSourceWarningsInRange { get; private set; }

    public void ReplaceReport(HealthCheckReport report, IReadOnlySet<string> unavailableSources)
    {
        Report = report;
        sourceWarnings = unavailableSources;
        groups.Clear();
        foreach (var group in report.Issues.GroupBy(issue => (issue.Severity, issue.Kind))
            .OrderBy(group => group.Key.Severity).ThenBy(group => group.Key.Kind))
        {
            var title = group.Key switch
            {
                (HealthIssueSeverity.Abnormal, HealthIssueKind.ExcessiveDepth) => "脚本层级过深",
                (HealthIssueSeverity.Risk, HealthIssueKind.ExcessiveDepth) => "package 层级过深",
                (_, HealthIssueKind.DamagedFile) => "文件损坏",
                (_, HealthIssueKind.DownloadResidue) => "下载残留",
                (_, HealthIssueKind.UnextractedArchive) => "未解压压缩包",
                (_, HealthIssueKind.EmptyDirectory) => "空文件夹",
                (_, HealthIssueKind.ScanScope) => "检查范围问题",
                _ => "文件读取未完成",
            };
            var byLocation = group.Key.Kind is HealthIssueKind.ReadIncomplete or HealthIssueKind.ScanScope;
            foreach (var card in group.GroupBy(issue => byLocation ? issue.Path : "", StringComparer.OrdinalIgnoreCase))
            {
                var count = card.Count();
                var number = groups.Count + 1;
                if (group.Key.Kind == HealthIssueKind.ReadIncomplete)
                {
                    var reasons = card.Select(issue => string.IsNullOrEmpty(issue.EntryName)
                        ? issue.Summary : $"{issue.EntryName} · {issue.Summary}").Distinct(StringComparer.Ordinal).ToArray();
                    groups.Add((new(group.Key.Kind, group.Key.Severity, title, number, count, Reasons: reasons),
                        [new(card.First(), true)]));
                }
                else
                {
                    var findings = card.Select((issue, index) => new HealthFindingRow(issue, index == count - 1)).ToArray();
                    groups.Add((new(group.Key.Kind, group.Key.Severity, title, number, count), findings));
                }
            }
        }
        RebuildRows();
    }

    public bool UpdateSourceWarnings(IReadOnlySet<string> paths)
    {
        if (sourceWarnings.SetEquals(paths)) return false;
        sourceWarnings = paths;
        RebuildRows();
        return true;
    }

    public bool SelectSeverity(HealthIssueSeverity? severity)
    {
        if (SeverityFilter == severity) return false;
        SeverityFilter = severity;
        RebuildRows();
        return true;
    }

    public HealthGroupHeader? ToggleExpanded(HealthGroupHeader header)
    {
        if (header.IsFileReadProblem || !Rows.Any(row => ReferenceEquals(row, header))) return null;
        var index = header.GroupIndex - 1;
        var group = groups[index];
        groups[index] = (group.Header with { IsExpanded = !header.IsExpanded }, group.Findings);
        RebuildRows();
        return Rows.OfType<HealthGroupHeader>().FirstOrDefault(row => row.GroupIndex == header.GroupIndex);
    }

    private void RebuildRows()
    {
        var rows = new List<object>();
        HasSourceWarningsInRange = false;
        foreach (var (header, allFindings) in groups)
        {
            if (SeverityFilter is { } severity && header.Severity != severity) continue;
            var findings = allFindings;
            if (header.Kind == HealthIssueKind.ScanScope && sourceWarnings.Contains(findings[0].Issue.Path))
                findings = allFindings.Where(row => row.Issue.Code != "source-not-found").ToArray();
            var hasDuplicates = findings.Length != allFindings.Length;
            HasSourceWarningsInRange |= hasDuplicates;
            if (findings.Length == 0) continue;
            rows.Add(hasDuplicates ? header with { Count = findings.Length } : header);
            if (!header.IsExpanded && !header.IsFileReadProblem) continue;
            rows.AddRange(findings);
            if (hasDuplicates && !findings[^1].IsCardEnd)
                rows[^1] = findings[^1] with { IsCardEnd = true };
        }
        Rows = rows;
    }
}

public sealed record HealthGroupHeader(HealthIssueKind Kind, HealthIssueSeverity Severity, string Title,
    int GroupIndex, int Count, bool IsExpanded = false, IReadOnlyList<string>? Reasons = null)
{
    public string Key => $"health/{GroupIndex}";
    public bool IsFileReadProblem => Kind == HealthIssueKind.ReadIncomplete;
    public string? MainReason => Reasons?.FirstOrDefault();
    public IEnumerable<string> AdditionalReasons => Reasons?.Skip(1) ?? [];
    public string GroupLabel => $"第 {GroupIndex} 组";
    public string ExpandName => (IsExpanded ? "收起 " : "展开 ") + GroupLabel + " " + Title + " " + SeverityLabel;
    public string ItemCountText => $"{Count} 项";
    public string SeverityLabel => Severity switch
    {
        HealthIssueSeverity.Abnormal => "异常",
        HealthIssueSeverity.Risk => "有隐患",
        HealthIssueSeverity.NoEffect => "不影响",
        _ => "未分析",
    };
}

public sealed record HealthFindingRow(HealthIssue Issue, bool IsCardEnd)
{
    public bool IsFileReadProblem => Issue.Kind == HealthIssueKind.ReadIncomplete;
    public string FileName { get; } = System.IO.Path.GetFileName(System.IO.Path.TrimEndingDirectorySeparator(Issue.Path));
}
