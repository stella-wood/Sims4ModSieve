using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Sims4ModSieve.Core.Tests.RepositoryGuards;

internal static class GoldenPathGuard
{
    private const string TestNamespace = "Microsoft.VisualStudio.TestTools.UnitTesting";
    private const string RecycleCondition = "Environment.GetEnvironmentVariable(\"SIMS4_MOD_SIEVE_RUN_RECYCLE_BIN_TEST\") != \"1\"";
    private static readonly Lazy<MetadataReference[]> References = new(() =>
        ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
        .Append(typeof(Assert).Assembly.Location).Append(typeof(TestMethodAttribute).Assembly.Location)
        .Distinct(StringComparer.Ordinal).Select(path => MetadataReference.CreateFromFile(path)).ToArray<MetadataReference>());

    public static List<GuardFinding> Scan(string root)
    {
        const string registry = "eng/golden-paths.json";
        using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, registry)));
        var trees = RepositoryFiles.Enumerate(Path.Combine(root, "tests"), ".cs").Select(ParseAllBranches).ToArray();
        var methods = trees.SelectMany(tree => tree.GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>())
            .ToLookup(method => $"{method.Ancestors().OfType<ClassDeclarationSyntax>().FirstOrDefault()?.Identifier.ValueText}.{method.Identifier.ValueText}", StringComparer.Ordinal);
        var models = new Dictionary<SyntaxTree, SemanticModel>();
        var findings = new List<GuardFinding>();
        // 一个测试可守护多条路；同一调用只消耗一条白名单，报错仍列出所有关联路径。
        var registrations = document.RootElement.EnumerateArray()
            .SelectMany(path => path.GetProperty("guardedBy").EnumerateArray()
                .Select(test => (Test: test.GetString()!, Path: $"{path.GetProperty("id").GetString()}（{path.GetProperty("name").GetString()}）")))
            .GroupBy(item => item.Test, StringComparer.Ordinal);
        foreach (var registration in registrations)
        {
            var test = registration.Key;
            var paths = string.Join("、", registration.Select(item => item.Path).Distinct(StringComparer.Ordinal));
            if (test.StartsWith("ps1:", StringComparison.Ordinal))
            {
                var name = test[4..];
                var exists = Directory.EnumerateFiles(Path.Combine(root, "eng"), "*.ps1")
                    .Any(file => Regex.Matches(File.ReadAllText(file), "(?m)^\\s*Write-Host\\s+[\"']PASS\\s+(?<name>[A-Za-z_][A-Za-z0-9_]*)(?=[\\s\"'(])")
                        .Any(match => match.Groups["name"].Value == name));
                if (!exists) Missing("找不到 PowerShell 用例", "请恢复 eng/*.ps1 中 Write-Host 的 PASS 用例名，或修正注册表的 ps1:用例名");
                continue;
            }

            var candidates = methods[test].Where(method => HasAttribute(method.AttributeLists, Model(method.SyntaxTree), "TestMethodAttribute")
                && method.Ancestors().OfType<ClassDeclarationSyntax>().Any(type => HasAttribute(type.AttributeLists, Model(method.SyntaxTree), "TestClassAttribute"))).ToArray();
            if (candidates.Length != 1)
            {
                Missing(candidates.Length == 0 ? "找不到真实测试方法" : "测试方法名称不唯一",
                    "请恢复带 TestClass/TestMethod 的测试类和方法，或将 guardedBy 修正为唯一且真实的 类名.方法名");
                continue;
            }

            var method = candidates[0];
            var model = Model(method.SyntaxTree);
            foreach (var attribute in method.AttributeLists.SelectMany(list => list.Attributes)
                .Concat(method.Ancestors().OfType<ClassDeclarationSyntax>().SelectMany(type => type.AttributeLists).SelectMany(list => list.Attributes))
                .Where(attribute => IsAttribute(attribute, model, "IgnoreAttribute")))
                Add(attribute, $"{test}|Ignore", "测试或所属类带有 [Ignore]", "请移除 Ignore 并恢复可执行测试，不要跳过黄金路径验证");

            var body = (SyntaxNode?)method.Body ?? method.ExpressionBody?.Expression;
            if (body is null) continue;
            foreach (var call in body.DescendantNodesAndSelf().OfType<InvocationExpressionSyntax>())
            {
                var info = model.GetSymbolInfo(call);
                var symbols = info.Symbol is IMethodSymbol symbol ? [symbol] : info.CandidateSymbols.OfType<IMethodSymbol>();
                if (!symbols.Any(symbol => symbol.Name == "Inconclusive" && symbol.ContainingType.ToDisplayString() == $"{TestNamespace}.Assert")) continue;
                var condition = call.Ancestors().OfType<IfStatementSyntax>()
                    .FirstOrDefault(branch => branch.Statement.Span.Contains(call.Span) && Normalize(branch.Condition) == RecycleCondition);
                var gate = condition is null ? "无回收站开关" : Normalize(condition.Condition);
                Add(call, $"{test}|{gate}|{Normalize(call)}", "测试调用 Assert.Inconclusive",
                    $"请改为有效断言；仅允许回收站环境开关条件内的调用在 {RepositoryFiles.GuardDirectory}/Allowlist.json 按文件、方法、条件和调用表达式逐条登记理由");
            }

            void Add(SyntaxNode node, string key, string problem, string fix) => findings.Add(new("B8",
                RepositoryFiles.Relative(root, method.SyntaxTree.FilePath), method.SyntaxTree.GetLineSpan(node.Span).StartLinePosition.Line + 1,
                key, $"黄金路径 {paths} 的 {test}：{problem}", fix));

            void Missing(string problem, string fix) => findings.Add(new("B8", registry, 1, test,
                $"黄金路径 {paths} 的 {test}：{problem}", fix));
        }
        return findings;

        SemanticModel Model(SyntaxTree tree)
        {
            if (models.TryGetValue(tree, out var model)) return model;
            var compilation = CSharpCompilation.Create("GoldenPathGuard",
                [tree, CSharpSyntaxTree.ParseText("global using System; global using Microsoft.VisualStudio.TestTools.UnitTesting;")],
                References.Value, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
            return models[tree] = compilation.GetSemanticModel(tree);
        }
    }

    private static bool HasAttribute(SyntaxList<AttributeListSyntax> lists, SemanticModel model, string name) =>
        lists.SelectMany(list => list.Attributes).Any(attribute => IsAttribute(attribute, model, name));

    private static bool IsAttribute(AttributeSyntax attribute, SemanticModel model, string name) =>
        model.GetTypeInfo(attribute).Type?.ToDisplayString() == $"{TestNamespace}.{name}";

    private static string Normalize(SyntaxNode node) => node.WithoutTrivia().NormalizeWhitespace().ToFullString();

    private static SyntaxTree ParseAllBranches(string path)
    {
        var text = File.ReadAllText(path);
        var parsed = CSharpSyntaxTree.ParseText(text, path: path);
        var characters = text.ToCharArray();
        foreach (var trivia in parsed.GetRoot().DescendantTrivia(descendIntoTrivia: true).Where(trivia => trivia.IsDirective))
            for (var index = trivia.Span.Start; index < trivia.Span.End; index++)
                if (characters[index] is not ('\n' or '\r')) characters[index] = ' ';
        return CSharpSyntaxTree.ParseText(new string(characters), path: path);
    }
}
