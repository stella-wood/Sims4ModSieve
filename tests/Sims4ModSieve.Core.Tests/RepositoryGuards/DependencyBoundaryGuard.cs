using System.Xml.Linq;

namespace Sims4ModSieve.Core.Tests.RepositoryGuards;

internal static class DependencyBoundaryGuard
{
    public static List<GuardFinding> Scan(string root)
    {
        var findings = new List<GuardFinding>();
        foreach (var path in RepositoryFiles.Enumerate(root, ".csproj"))
        {
            var owner = Path.GetFileNameWithoutExtension(path);
            var file = RepositoryFiles.Relative(root, path);
            foreach (var node in RepositoryFiles.Xml(path).Descendants())
            {
                var kind = node.Name.LocalName;
                if (kind is "UseWPF" && owner == "Sims4ModSieve.Core" && node.Value.Trim().Equals("true", StringComparison.OrdinalIgnoreCase))
                    Add(node, "UseWPF=true", "Core 不得启用 WPF");
                if (kind is not ("ProjectReference" or "PackageReference" or "Compile" or "Reference" or "FrameworkReference" or "Project")) continue;
                var include = (string?)node.Attribute("Include") ?? (string?)node.Attribute("Update") ?? (string?)node.Attribute("Sdk");
                if (include is null) continue;
                foreach (var raw in include.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
                {
                    var value = raw.Replace('\\', '/');
                    if (kind is "ProjectReference" or "Compile")
                    {
                        value = value.Replace("$(MSBuildProjectDirectory)", Path.GetDirectoryName(path), StringComparison.OrdinalIgnoreCase)
                            .Replace("$(MSBuildThisFileDirectory)", Path.GetDirectoryName(path) + "/", StringComparison.OrdinalIgnoreCase);
                        if (value.Contains("$(", StringComparison.Ordinal) || value.Contains("@(", StringComparison.Ordinal))
                        {
                            Add(node, $"{kind}={raw}", "引用路径包含尚未解析的 MSBuild 表达式，无法证明依赖边界");
                            continue;
                        }
                        value = RepositoryFiles.Relative(root, Path.GetFullPath(value, Path.GetDirectoryName(path)!));
                    }
                    if (value.Contains("$(", StringComparison.Ordinal) || value.Contains("@(", StringComparison.Ordinal))
                    {
                        Add(node, $"{kind}={raw}", "依赖名称包含尚未解析的 MSBuild 表达式，无法证明依赖边界");
                        continue;
                    }
                    var llama = value.Contains("LlamaLogic.Packages", StringComparison.OrdinalIgnoreCase);
                    var desktop = value.Contains("Sims4ModSieve.Desktop", StringComparison.OrdinalIgnoreCase);
                    var sqlite = value.Contains("sqlite", StringComparison.OrdinalIgnoreCase)
                        || value.Contains("Sims4ModSieve.Caching", StringComparison.OrdinalIgnoreCase);
                    var wpf = desktop || value.Contains("PresentationFramework", StringComparison.OrdinalIgnoreCase)
                        || value.Contains("PresentationCore", StringComparison.OrdinalIgnoreCase)
                        || value.Contains("WindowsBase", StringComparison.OrdinalIgnoreCase)
                        || value.Contains("WindowsDesktop", StringComparison.OrdinalIgnoreCase)
                        || value.Contains("WPF", StringComparison.OrdinalIgnoreCase);
                    if (llama && owner != "Sims4ModSieve.Packages")
                        Add(node, $"{kind}={value}", "只有 Sims4ModSieve.Packages 可以直接引用 LlamaLogic.Packages 或其源码");
                    else if (owner == "Sims4ModSieve.Core" && (wpf || sqlite))
                        Add(node, $"{kind}={value}", "Core 不得引用 WPF、SQLite 或引入这些依赖的 Desktop/Caching 源码");
                    else if (owner is "Sims4ModSieve.Cli" or "Sims4ModSieve.Caching" && desktop)
                        Add(node, $"{kind}={value}", "CLI 和 Caching 不得引用 Desktop（包括 Compile 源码链接）");
                }
            }

            void Add(XElement node, string key, string problem) => findings.Add(new("B1", file, RepositoryFiles.Line(node), key,
                problem, $"请移除越界引用；已有的唯一源码复用例外见 {RepositoryFiles.GuardDirectory}/Allowlist.json，不要扩大为目录白名单"));
        }
        return findings;
    }
}
