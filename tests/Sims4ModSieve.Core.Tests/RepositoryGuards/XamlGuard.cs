using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Sims4ModSieve.Core.Tests.RepositoryGuards;

internal static class XamlGuard
{
    private static readonly XNamespace Presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";

    public static List<GuardFinding> Scan(string root, string rule)
    {
        var findings = new List<GuardFinding>();
        foreach (var path in RepositoryFiles.Enumerate(root, ".xaml"))
        {
            foreach (var element in RepositoryFiles.Xml(path).Descendants())
            {
                if (rule == "B3" && !IsColorToken(element))
                {
                    foreach (var attribute in element.Attributes().Where(attribute => IsColor(attribute.Value)))
                        Add(attribute, XmlPath(element) + "/@" + attribute.Name + "=" + attribute.Value, "直接写入色值 " + attribute.Value,
                            "请将色值定义为带 x:Key 的颜色/画刷资源，再引用令牌");
                    if (!element.HasElements && IsColor(element.Value))
                        Add(element, XmlPath(element) + "=" + element.Value.Trim(), "属性元素直接写入色值 " + element.Value.Trim(),
                            "请改为颜色/画刷令牌引用");
                }
                if (rule == "B7")
                {
                    const string fix = "中文字体（等线、微软雅黑）没有半粗字面，SemiBold 会被渲染成 Bold；请用 Normal，层级靠字号和颜色区分，确需强调用 Bold";
                    foreach (var attribute in element.Attributes().Where(attribute => IsFontWeightName(attribute.Name.LocalName) && IsHalfBold(attribute.Value)))
                        Add(attribute, XmlPath(element) + "/@" + attribute.Name + "=" + attribute.Value, "字重写成 " + attribute.Value, fix);
                    if (element.Name.LocalName == "Setter" && element.Attribute("Property") is { } property && IsFontWeightName(property.Value)
                        && element.Attribute("Value") is { } value && IsHalfBold(value.Value))
                        Add(value, XmlPath(element) + "/@Value=" + value.Value, "Setter 字重写成 " + value.Value, fix);
                    if (!element.HasElements && IsFontWeightName(element.Name.LocalName) && element.Name.LocalName.Contains('.') && IsHalfBold(element.Value))
                        Add(element, XmlPath(element) + "=" + element.Value.Trim(), "属性元素字重写成 " + element.Value.Trim(), fix);
                    continue;
                }
                if (rule != "B4") continue;
                foreach (var attribute in element.Attributes().Where(attribute => attribute.Name.LocalName == "Run.Text"
                    || (element.Name == Presentation + "Run" && attribute.Name.LocalName == "Text")))
                    if (IsBinding(attribute.Value) && !HasExplicitMode(attribute.Value))
                        Add(attribute, XmlPath(element) + "/@" + attribute.Name + "=" + attribute.Value, "Run.Text 绑定没有显式 Mode",
                            "请在绑定上写 Mode=OneWay，或其他明确需要的 Mode");
                if (element.Name != Presentation + "Run.Text") continue;
                foreach (var binding in element.Elements().SelectMany(MissingObjectModes))
                    Add(binding, XmlPath(binding) + "=" + binding.ToString(SaveOptions.DisableFormatting), "Run.Text 对象绑定没有显式 Mode",
                        "请在 Binding/MultiBinding 上写 Mode=OneWay，或其他明确需要的 Mode");
            }

            void Add(XObject node, string key, string problem, string fix) => findings.Add(new(rule,
                RepositoryFiles.Relative(root, path), RepositoryFiles.Line(node), key, problem,
                fix + $"；既有例外仅逐条记录在 {RepositoryFiles.GuardDirectory}/Baseline.json"));
        }
        return findings;
    }

    private static IEnumerable<XElement> MissingObjectModes(XElement binding)
    {
        if (binding.Name.Namespace != Presentation) yield break;
        if (binding.Name.LocalName == "PriorityBinding")
        {
            foreach (var missing in binding.Elements().SelectMany(MissingObjectModes)) yield return missing;
        }
        else if (binding.Name.LocalName is "Binding" or "MultiBinding" && binding.Attribute("Mode") is null
            && !binding.Elements().Any(child => child.Name.LocalName.EndsWith(".Mode", StringComparison.Ordinal))) yield return binding;
    }

    private static bool IsFontWeightName(string name) => name == "FontWeight" || name.EndsWith(".FontWeight", StringComparison.Ordinal);

    private static bool IsHalfBold(string value) => value.Trim() is "SemiBold" or "DemiBold";

    private static bool IsColor(string value) => Regex.IsMatch(value.Trim(), "^#(?:[0-9a-fA-F]{3}|[0-9a-fA-F]{4}|[0-9a-fA-F]{6}|[0-9a-fA-F]{8})$");

    private static bool IsColorToken(XElement element) => element.AncestorsAndSelf().Any(resource =>
        resource.Name.Namespace == Presentation && (resource.Name.LocalName == "Color" || resource.Name.LocalName.EndsWith("Brush", StringComparison.Ordinal))
        && resource.Attribute(Xaml + "Key") is not null
        && (resource.Parent?.Name.LocalName == "ResourceDictionary" || resource.Parent?.Name.LocalName.EndsWith(".Resources", StringComparison.Ordinal) == true));

    private static bool IsBinding(string value) => Regex.IsMatch(value.TrimStart(), @"^\{(?:\w+:)?(?:Binding|MultiBinding|PriorityBinding)(?:\s|\})");

    private static bool HasExplicitMode(string value)
    {
        var depth = 0;
        var quote = '\0';
        var top = new System.Text.StringBuilder();
        foreach (var character in value)
        {
            if (quote != '\0') { if (character == quote) quote = '\0'; top.Append(' '); continue; }
            if (character is '\'' or '"') { quote = character; top.Append(' '); continue; }
            if (character == '{') depth++;
            if (depth == 1) top.Append(character);
            else top.Append(' ');
            if (character == '}') depth--;
        }
        return Regex.IsMatch(top.ToString(), @"(?:,|\s)Mode\s*=");
    }

    // 使用元素类型和命名范围，插入正常兄弟节点不会挪动旧例外；同键重复项按数量逐条消耗。
    internal static string XmlPath(XElement element) => string.Join("/", element.AncestorsAndSelf().Reverse().Select(node =>
        node.Name.LocalName + (node.Attribute(Xaml + "Key") is { } key ? "[@Key=" + key.Value + "]"
            : node.Attribute(Xaml + "Name") is { } name ? "[@Name=" + name.Value + "]" : "")));
}
