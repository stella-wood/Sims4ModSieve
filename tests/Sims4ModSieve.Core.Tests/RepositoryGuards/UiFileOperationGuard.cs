using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Sims4ModSieve.Core.Tests.RepositoryGuards;

internal static class UiFileOperationGuard
{
    private static readonly Lazy<MetadataReference[]> References = new(() =>
        ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
        .Append(typeof(Microsoft.VisualBasic.FileIO.FileSystem).Assembly.Location).Distinct(StringComparer.Ordinal)
        .Select(path => MetadataReference.CreateFromFile(path)).ToArray<MetadataReference>());

    public static List<GuardFinding> Scan(string root)
    {
        var desktop = Path.Combine(root, "src", "Sims4ModSieve.Desktop");
        if (!Directory.Exists(desktop)) return [];
        var trees = RepositoryFiles.Enumerate(desktop, ".cs").Select(path => ParseAllBranches(path)).ToList();
        // 仅为解析 BCL 文件 API；WPF 不存在于 Linux，不要求此语义模型编译整个桌面项目。
        trees.Add(CSharpSyntaxTree.ParseText("global using System; global using System.IO;"));
        var compilation = CSharpCompilation.Create("RepositoryGuard", trees, References.Value,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var findings = new List<GuardFinding>();
        foreach (var tree in trees.Where(tree => tree.FilePath.Length > 0))
        {
            var model = compilation.GetSemanticModel(tree);
            foreach (var call in tree.GetRoot().DescendantNodes().OfType<InvocationExpressionSyntax>())
            {
                var info = model.GetSymbolInfo(call);
                var symbols = info.Symbol is IMethodSymbol method ? [method] : info.CandidateSymbols.OfType<IMethodSymbol>();
                foreach (var symbol in symbols.Where(IsForbidden).Distinct(SymbolEqualityComparer.Default))
                {
                    var api = $"{symbol!.ContainingType.ToDisplayString()}.{symbol.Name}";
                    var member = call.Ancestors().OfType<MethodDeclarationSyntax>().FirstOrDefault()?.Identifier.ValueText ?? "<initializer>";
                    var type = call.Ancestors().OfType<TypeDeclarationSyntax>().FirstOrDefault()?.Identifier.ValueText ?? "<top-level>";
                    var expression = call.WithoutTrivia().NormalizeWhitespace().ToFullString();
                    findings.Add(new("B2", RepositoryFiles.Relative(root, tree.FilePath), tree.GetLineSpan(call.Span).StartLinePosition.Line + 1,
                        $"{type}.{member}|{api}|{expression}", $"直接调用 {api}",
                        $"请经现有文件操作服务执行；确属临时文件/日志清理时，在 {RepositoryFiles.GuardDirectory}/Allowlist.json 按文件、方法、API、调用表达式逐条登记理由"));
                }
            }
        }
        return findings;
    }

    internal static SyntaxTree ParseAllBranches(string path)
    {
        var text = File.ReadAllText(path);
        var parsed = CSharpSyntaxTree.ParseText(text, path: path);
        var characters = text.ToCharArray();
        // 守护所有构建分支；不让 #if DEBUG 或平台条件隐藏危险调用。
        foreach (var trivia in parsed.GetRoot().DescendantTrivia(descendIntoTrivia: true).Where(trivia => trivia.IsDirective))
            for (var index = trivia.Span.Start; index < trivia.Span.End; index++)
                if (characters[index] is not ('\n' or '\r')) characters[index] = ' ';
        return CSharpSyntaxTree.ParseText(new string(characters), path: path);
    }

    private static bool IsForbidden(IMethodSymbol method) => method.ContainingType.ToDisplayString() switch
    {
        "System.IO.File" => method.Name is "Delete" or "Move" or "Replace",
        "System.IO.Directory" => method.Name is "Delete" or "Move",
        "System.IO.FileInfo" => method.Name is "Delete" or "MoveTo" or "Replace",
        "System.IO.DirectoryInfo" => method.Name is "Delete" or "MoveTo",
        "Microsoft.VisualBasic.FileIO.FileSystem" => method.Name is "DeleteFile" or "DeleteDirectory" or "MoveFile" or "MoveDirectory" or "RenameFile" or "RenameDirectory",
        _ => false,
    };
}
