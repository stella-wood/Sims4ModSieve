using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Sims4ModSieve.Core.Tests.RepositoryGuards;

internal static class UiTextGuard
{
    private const string Fix = "界面文字请写进 src/Sims4ModSieve.Desktop/UiText.resx，用 UiText.键名 引用；写进日志或仅供比对的文字，在 "
        + RepositoryFiles.GuardDirectory + "/Baseline.json 逐条登记理由";

    public static List<GuardFinding> Scan(string root)
    {
        var desktop = Path.Combine(root, "src", "Sims4ModSieve.Desktop");
        if (!Directory.Exists(desktop)) return [];
        return [.. RepositoryFiles.Enumerate(desktop, ".cs").SelectMany(path => ScanCode(root, path)),
            .. RepositoryFiles.Enumerate(desktop, ".xaml").SelectMany(path => ScanXaml(root, path))];
    }

    private static IEnumerable<GuardFinding> ScanCode(string root, string path)
    {
        var tree = UiFileOperationGuard.ParseAllBranches(path);
        foreach (var node in tree.GetRoot().DescendantNodes())
        {
            // 插值字符串只看固定文字；花括号里嵌套的字符串作为独立节点另行检查。
            var hasChinese = node switch
            {
                LiteralExpressionSyntax literal => literal.IsKind(SyntaxKind.StringLiteralExpression) && HasChinese(literal.Token.ValueText),
                InterpolatedStringExpressionSyntax text => text.Contents.OfType<InterpolatedStringTextSyntax>().Any(part => HasChinese(part.TextToken.ValueText)),
                _ => false,
            };
            if (!hasChinese) continue;
            var type = node.Ancestors().OfType<TypeDeclarationSyntax>().FirstOrDefault()?.Identifier.ValueText ?? "<top-level>";
            var expression = node.WithoutTrivia().ToFullString().ReplaceLineEndings("\n");
            yield return new("B10", RepositoryFiles.Relative(root, path), tree.GetLineSpan(node.Span).StartLinePosition.Line + 1,
                $"{type}.{MemberName(node)}|{expression}", "C# 里直接写了中文 " + expression, Fix);
        }
    }

    private static IEnumerable<GuardFinding> ScanXaml(string root, string path)
    {
        foreach (var element in RepositoryFiles.Xml(path).Descendants())
        {
            foreach (var attribute in element.Attributes().Where(attribute => HasChinese(attribute.Value) && !IsFontFamily(element, attribute)))
                yield return Finding(attribute, XamlGuard.XmlPath(element) + "/@" + attribute.Name + "=" + attribute.Value, attribute.Value);
            foreach (var text in element.Nodes().OfType<XText>().Where(text => HasChinese(text.Value) && !IsFontFamilyName(element.Name.LocalName)))
                yield return Finding(text, XamlGuard.XmlPath(element) + "=" + text.Value.Trim(), text.Value.Trim());
        }

        GuardFinding Finding(XObject node, string key, string value) => new("B10", RepositoryFiles.Relative(root, path),
            RepositoryFiles.Line(node), key, "XAML 里直接写了中文 " + value, Fix);
    }

    private static string MemberName(SyntaxNode node) => node.Ancestors().OfType<MemberDeclarationSyntax>().FirstOrDefault() switch
    {
        MethodDeclarationSyntax method => method.Identifier.ValueText,
        PropertyDeclarationSyntax property => property.Identifier.ValueText,
        ConstructorDeclarationSyntax => ".ctor",
        BaseFieldDeclarationSyntax field => field.Declaration.Variables[0].Identifier.ValueText,
        _ => "<initializer>",
    };

    private static bool IsFontFamily(XElement element, XAttribute attribute) => IsFontFamilyName(attribute.Name.LocalName)
        || (element.Name.LocalName == "Setter" && attribute.Name.LocalName == "Value" && IsFontFamilyName(element.Attribute("Property")?.Value ?? ""));

    private static bool IsFontFamilyName(string name) => name == "FontFamily" || name.EndsWith(".FontFamily", StringComparison.Ordinal);

    private static bool HasChinese(string value) => Regex.IsMatch(value, @"[\u3400-\u4DBF\u4E00-\u9FFF]");
}
