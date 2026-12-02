using System.Diagnostics;
using Sims4ModSieve.Caching;
using Sims4ModSieve.Core.Packages;
using Sims4ModSieve.Packages;

namespace Sims4ModSieve.Cli;

internal static class CliGameIndexProbe
{
    private static readonly (uint Type, string Name)[] FeaturedTypes =
    [
        (0x034AEECB, "CASP"),
        (0xC0DB5AE7, "OBJD"),
        (0x319E4F1D, "COBJ"),
        (0x8B18FF6E, "SimHotspotControl"),
        (0xC5F6763E, "SimModifier"),
        (0x067CAA11, "BlendGeometry"),
    ];

    internal static async Task<int> RunAsync(string root, string source, TextWriter output)
    {
        await output.WriteLineAsync($"游戏安装位置：{root}");
        await output.WriteLineAsync($"位置来源：{source}");
        var (version, versionPath) = GamePackageInventory.ReadVersion(root);
        await output.WriteLineAsync(version is not null ? $"游戏版本：{version}（{versionPath} 的文件版本）"
            : @"游戏版本：找不到（Game\Bin\TS4_x64.exe / TS4_DX9_x64.exe 未提供可读的文件版本）");

        var (packages, inventoryIssues) = GamePackageInventory.Read(root);
        await output.WriteLineAsync($"已发现的 package：{packages.Count} 个，{packages.Sum(package => package.Bytes)} 字节");
        foreach (var group in packages.GroupBy(package => package.Folder))
            await output.WriteLineAsync($"  {group.Key} · {group.Count()} 个 · {group.Sum(package => package.Bytes)} 字节");
        foreach (var issue in inventoryIssues)
            await output.WriteLineAsync($"目录未完整枚举：{issue}");

        IPackageIndexReader reader = LlamaLogicPackageIndexReader.CreateDefault();
        var failures = new List<PackageReadIssue>();
        var typeCounts = new Dictionary<uint, long>();
        var elapsed = Stopwatch.StartNew();
        foreach (var package in packages)
        {
            var result = await reader.ReadIndexAsync(package.Path);
            if (result.Issue is { } issue)
            {
                failures.Add(issue);
                continue;
            }

            foreach (var entry in result.Summary!.Resources)
            {
                var type = entry.Key.Type;
                typeCounts[type] = typeCounts.GetValueOrDefault(type) + 1;
            }
        }
        elapsed.Stop();

        await output.WriteLineAsync(FormattableString.Invariant($"目录表读取与统计耗时：{elapsed.Elapsed.TotalSeconds:F3} 秒"));
        await output.WriteLineAsync($"目录表读完：{packages.Count - failures.Count}/{packages.Count} 个 package");
        await output.WriteLineAsync($"资源总数（按读完的目录表条目计）：{typeCounts.Values.Sum()}");
        await output.WriteLineAsync("按资源类型统计：");
        foreach (var (type, name) in FeaturedTypes)
        {
            typeCounts.Remove(type, out var count);
            await output.WriteLineAsync($"  {name} · 0x{type:X8} · {count}");
        }
        foreach (var (type, count) in typeCounts.OrderBy(pair => pair.Key))
            await output.WriteLineAsync($"  0x{type:X8} · {LlamaLogicPackageIndexReader.GetResourceTypeDisplayName(type)} · {count}");

        await output.WriteLineAsync($"读取失败的 package：{failures.Count} 个");
        foreach (var issue in failures)
            await output.WriteLineAsync($"  {issue.Path} · {issue.Code} · {issue.Message} {issue.Detail}".TrimEnd());

        if (failures.Count > 0 || inventoryIssues.Count > 0) return 1;
        if (packages.Count > 0) return 0;
        await output.WriteLineAsync("没有可读取的游戏 package，请核对游戏安装目录。");
        return 2;
    }

}
