using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Sims4ModSieve.Core.Tests.RepositoryGuards;

internal static class ThemeResourceGuard
{
    private static readonly XNamespace Presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";

    public static List<GuardFinding> Scan(string root)
    {
        var findings = new List<GuardFinding>();
        var documents = new Dictionary<string, XDocument>(StringComparer.Ordinal);
        foreach (var path in RepositoryFiles.Enumerate(root, ".xaml")
            .Where(path => Path.GetFileName(Path.GetDirectoryName(path)) == "Themes"))
            Check(path, new HashSet<string>(StringComparer.Ordinal));
        return findings.Distinct().ToList();

        HashSet<string> Check(string path, HashSet<string> loading)
        {
            if (!documents.TryGetValue(path, out var document))
                documents[path] = document = RepositoryFiles.Xml(path);
            var dictionary = document.Root!;
            var keys = new HashSet<string>(StringComparer.Ordinal);
            loading.Add(path);
            foreach (var merged in dictionary.Elements(Presentation + "ResourceDictionary.MergedDictionaries")
                .Elements(Presentation + "ResourceDictionary"))
            {
                var source = merged.Attribute("Source");
                if (source is null)
                {
                    Add(path, merged, "MergedDictionaries", "合并字典没有 Source", "请将主题依赖放入独立 XAML 文件并通过 Source 引用");
                    continue;
                }
                var target = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path)!, source.Value.Replace('\\', '/')));
                if (!RepositoryFiles.ExistsWithExactCase(root, target))
                    Add(path, source, source.Value, "合并字典不存在或大小写不匹配：" + source.Value, "请修正相对于当前字典的 Source 路径");
                else if (loading.Contains(target))
                    Add(path, source, source.Value, "合并字典循环引用：" + source.Value, "请把共用资源移到无反向依赖的基础字典");
                else
                    keys.UnionWith(Check(target, loading));
            }
            // 只沿当前字典自己的合并引用查找；App 或兄弟字典里的键不能替它补齐依赖。
            keys.UnionWith(dictionary.DescendantsAndSelf().Attributes(Xaml + "Key").Select(key => key.Value));
            foreach (var element in dictionary.DescendantsAndSelf())
            {
                foreach (var attribute in element.Attributes())
                    foreach (Match match in Regex.Matches(attribute.Value, @"\{StaticResource\s+(?:ResourceKey\s*=\s*)?([^{}]+)\}"))
                        CheckKey(match.Groups[1].Value.Trim().Trim('\'', '"'), attribute);
                if (element.Name == Presentation + "StaticResource" && element.Attribute("ResourceKey") is { } resourceKey)
                    CheckKey(resourceKey.Value, resourceKey);
            }
            loading.Remove(path);
            return keys;

            void CheckKey(string key, XObject node)
            {
                if (!keys.Contains(key))
                    Add(path, node, key, "StaticResource 找不到键：" + key,
                        "请在本文件或其 MergedDictionaries 引用的文件中定义该键，不依赖 App 或兄弟字典的加载顺序");
            }
        }

        void Add(string path, XObject node, string key, string problem, string fix) => findings.Add(new("B6",
            RepositoryFiles.Relative(root, path), RepositoryFiles.Line(node), key, problem, fix));
    }
}
