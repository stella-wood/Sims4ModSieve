using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Sims4ModSieve.Core.Tests.RepositoryGuards;

[TestClass]
public sealed class RepositoryGuardTests
{
    [TestMethod]
    public void B1_DependencyBoundaries() => Check("B1");

    [TestMethod]
    public void B2_UiFileOperationsUseServices() => Check("B2");

    [TestMethod]
    public void B3_XamlColorsUseTokens() => Check("B3");

    [TestMethod]
    public void B4_RunTextBindingsHaveExplicitMode() => Check("B4");

    [TestMethod]
    public void B5_MarkdownLocalLinksExist() => Check("B5");

    [TestMethod]
    public void B6_ThemeStaticResourcesAreSelfContained() => Check("B6");

    [TestMethod]
    public void B7_XamlAvoidsSemiBold() => Check("B7");

    [TestMethod]
    public void B8_GoldenPathTestsExistAndCannotBeSkipped() => Check("B8");

    [TestMethod]
    public void B9_AiGuideHasNoRepositoryDocuments() => Check("B9");

    [TestMethod]
    public void B10_DesktopChineseTextLivesInResources() => Check("B10");

    internal static List<GuardFinding> Scan(string root, string rule) => rule switch
    {
        "B1" => DependencyBoundaryGuard.Scan(root),
        "B2" => UiFileOperationGuard.Scan(root),
        "B3" or "B4" or "B7" => XamlGuard.Scan(root, rule),
        "B5" => MarkdownLinkGuard.Scan(root),
        "B6" => ThemeResourceGuard.Scan(root),
        "B8" => GoldenPathGuard.Scan(root),
        "B9" => AiGuideGuard.Scan(root),
        "B10" => UiTextGuard.Scan(root),
        _ => throw new ArgumentOutOfRangeException(nameof(rule)),
    };

    private static void Check(string rule)
    {
        var root = RepositoryFiles.FindRoot();
        var name = rule is "B1" or "B2" or "B8" ? "Allowlist.json" : "Baseline.json";
        var exceptions = JsonSerializer.Deserialize<GuardException[]>(File.ReadAllText(Path.Combine(root, RepositoryFiles.GuardDirectory, name)))!;
        var errors = RepositoryFiles.Unexpected(Scan(root, rule), exceptions.Where(item => item.Rule == rule));
        Assert.IsEmpty(errors, string.Join(Environment.NewLine, errors));
    }
}
