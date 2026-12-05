using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Sims4ModSieve.Core.Tests.RepositoryGuards;

[TestClass]
public sealed class GuardDetectionTests
{
    [TestMethod]
    [DataRow("Sims4ModSieve.Core", "<PackageReference Include='LlamaLogic.Packages' />")]
    [DataRow("Sims4ModSieve.Core", "<PackageReference Include='Microsoft.Data.Sqlite' />")]
    [DataRow("Sims4ModSieve.Core", "<Reference Include='PresentationFramework' />")]
    [DataRow("Sims4ModSieve.Core", "<FrameworkReference Include='Microsoft.WindowsDesktop.App.WPF' />")]
    [DataRow("Sims4ModSieve.Core", "<PropertyGroup><UseWPF>true</UseWPF></PropertyGroup>")]
    [DataRow("Sims4ModSieve.Cli", "<ProjectReference Include='..\\Sims4ModSieve.Desktop\\Sims4ModSieve.Desktop.csproj' />")]
    [DataRow("Sims4ModSieve.Caching", "<Compile Include='../Sims4ModSieve.Desktop/ViewModels/Probe.cs' />")]
    [DataRow("Sims4ModSieve.Cli", "<Compile Include='$(MSBuildProjectDirectory)/../Sims4ModSieve.Desktop/**/*.cs' />")]
    public void DependencyGuardRejectsForbiddenReferencesAndSourceLinks(string project, string item)
    {
        using var repository = new TemporaryRepository();
        repository.Write($"src/{project}/{project}.csproj", $"<Project>\n{item}\n</Project>");
        var findings = DependencyBoundaryGuard.Scan(repository.Root);
        Assert.HasCount(1, findings);
        Assert.AreEqual(2, findings[0].Line);
    }

    [TestMethod]
    public void DependencyGuardAllowsPackageOwnerAndNormalCoreReference()
    {
        using var repository = new TemporaryRepository();
        repository.Write("src/Sims4ModSieve.Packages/Sims4ModSieve.Packages.csproj",
            "<Project><PackageReference Include='LlamaLogic.Packages' /><ProjectReference Include='../Sims4ModSieve.Core/Sims4ModSieve.Core.csproj' /></Project>");
        Assert.IsEmpty(DependencyBoundaryGuard.Scan(repository.Root));
    }

    [TestMethod]
    [DataRow("System.IO.File.Delete(\"x\");")]
    [DataRow("System.IO.File.Move(\"a\", \"b\");")]
    [DataRow("global::System.IO.Directory.Delete(\"x\");")]
    [DataRow("System.IO.Directory.Move(\"a\", \"b\");")]
    [DataRow("new System.IO.FileInfo(\"x\").Delete();")]
    [DataRow("new System.IO.DirectoryInfo(\"x\").MoveTo(\"y\");")]
    [DataRow("Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(\"x\");")]
    [DataRow("Alias.Delete(\"x\");")]
    [DataRow("Delete(\"x\");")]
    public void FileOperationGuardRecognizesAliasesStaticImportsAndInstanceApis(string statement)
    {
        using var repository = new TemporaryRepository();
        repository.Write("src/Sims4ModSieve.Desktop/ViewModels/Probe.cs", "using Alias = System.IO.File; using static System.IO.File;\nclass Probe { void Execute() { " + statement + " } }");
        var findings = UiFileOperationGuard.Scan(repository.Root);
        Assert.HasCount(1, findings);
        Assert.AreEqual(2, findings[0].Line);
    }

    [TestMethod]
    public void FileOperationGuardIgnoresCommentsStringsAndUnrelatedMethods()
    {
        using var repository = new TemporaryRepository();
        repository.Write("src/Sims4ModSieve.Desktop/Probe.xaml.cs", """
            class File { public static void Delete(string path) { } }
            class Probe { void Execute() {
                // System.IO.File.Delete("x");
                var example = "System.IO.File.Delete(\"x\");";
                File.Delete(example);
            } }
            """);
        Assert.IsEmpty(UiFileOperationGuard.Scan(repository.Root));
    }

    [TestMethod]
    public void XamlGuardAllowsColorTokensButRejectsPageTemplateAndSetterLiterals()
    {
        using var repository = new TemporaryRepository();
        repository.Write("Probe.xaml", Xaml("""
            <Window.Resources>
              <SolidColorBrush x:Key="Brush" Color="#FFF" />
              <LinearGradientBrush x:Key="Gradient"><GradientStop Color="#123456" /></LinearGradientBrush>
              <Color x:Key="Color">#FFFFFFFF</Color>
              <Style x:Key="Style"><Setter Property="Foreground" Value="#123" /></Style>
            </Window.Resources>
            <Border Background="#1234"><Border.BorderBrush>#12345678</Border.BorderBrush></Border>
            """));
        var findings = XamlGuard.Scan(repository.Root, "B3");
        Assert.HasCount(3, findings);
    }

    [TestMethod]
    public void RunTextGuardChecksMarkupAndObjectBindingsWithoutAcceptingNestedMode()
    {
        using var repository = new TemporaryRepository();
        repository.Write("Probe.xaml", Xaml("""
            <StackPanel>
              <Run Text="{Binding A}" />
              <Run Text="{Binding A, Converter={Binding Converter, Mode=OneWay}}" />
              <Run Text="{Binding A, Mode = OneTime}" />
              <Run Text="{Binding A, Mode=OneWay}" />
              <Run><Run.Text><Binding Path="A" /></Run.Text></Run>
              <Run><Run.Text><Binding Path="A" Mode="OneWay" /></Run.Text></Run>
              <Run><Run.Text><MultiBinding><Binding Path="A" Mode="OneWay" /></MultiBinding></Run.Text></Run>
              <TextBlock Text="{Binding A}" />
            </StackPanel>
            """));
        Assert.HasCount(4, XamlGuard.Scan(repository.Root, "B4"));
    }

    [TestMethod]
    public void SemiBoldGuardChecksAttributesSettersAndPropertyElementsButNotFontFamilyNames()
    {
        using var repository = new TemporaryRepository();
        repository.Write("Probe.xaml", Xaml("""
            <StackPanel>
              <StackPanel.Resources>
                <Style TargetType="TextBlock">
                  <Setter Property="FontWeight" Value="SemiBold" />
                  <Setter Property="TextBlock.FontWeight" Value="DemiBold" />
                  <Setter Property="FontWeight" Value="Bold" />
                  <Setter Property="FontFamily" Value="Bahnschrift SemiBold, Microsoft YaHei UI" />
                </Style>
              </StackPanel.Resources>
              <TextBlock FontWeight="SemiBold" />
              <TextBlock FontWeight="Normal" />
              <TextBlock><TextBlock.FontWeight>SemiBold</TextBlock.FontWeight></TextBlock>
              <Run FontWeight="Bold" />
            </StackPanel>
            """));
        var findings = XamlGuard.Scan(repository.Root, "B7");
        Assert.HasCount(4, findings, string.Join(Environment.NewLine, findings));
    }

    [TestMethod]
    public void BaselineIsIndependentOfLineNumbersAndCannotHideDuplicateViolations()
    {
        var finding = new GuardFinding("B3", "Probe.xaml", 20, "key", "problem", "fix");
        var exception = new GuardException("B3", "Probe.xaml", 10, "key", "既有例外");
        Assert.IsEmpty(RepositoryFiles.Unexpected([finding], [exception]));
        Assert.HasCount(1, RepositoryFiles.Unexpected([finding, finding], [exception]));
        Assert.HasCount(1, RepositoryFiles.Unexpected([], [exception]));
        Assert.HasCount(1, RepositoryFiles.Unexpected([finding], [exception with { Reason = "" }]));
    }

    [TestMethod]
    public void MarkdownGuardChecksLocalLinksImagesReferencesCaseAndAnchors()
    {
        using var repository = new TemporaryRepository();
        repository.Write("目标 (说明).md", "# 中文标题\n# 中文标题\nSetext 标题\n===\n<a id='explicit'></a>\n");
        repository.Write("Source.cs", "first\nsecond\n");
        repository.Write("probe.md", """
            [正常](<目标 (说明).md#中文标题-1>)
            [编码](%E7%9B%AE%E6%A0%87%20%28%E8%AF%B4%E6%98%8E%29.md#setext-标题)
            [显式](<目标 (说明).md#explicit>)
            [平衡括号](目标%20(说明).md#中文标题)
            [源码](Source.cs#L1-L2)
            [坏行号](Source.cs#L3)
            ![缺图](missing.png)
            [引用][bad]
            [bad]: missing-reference.md "标题"
            [错大小写](source.cs)
            [坏锚点](<目标 (说明).md#missing>)
            [本机](C:\Users\someone\doc.md)
            [Linux](/home/someone/doc.md)
            [外部](https://example.invalid/no-check)
            ` [示例](not-a-link.md) `
            <!-- [注释](not-a-link.md) -->
            ~~~~markdown
            [代码块](not-a-link.md)
            ~~~~
            """);
        var findings = MarkdownLinkGuard.Scan(repository.Root);
        Assert.HasCount(7, findings, string.Join(Environment.NewLine, findings));
        Assert.IsTrue(findings.All(finding => finding.Line > 0));
    }

    [TestMethod]
    public void MarkdownAnchorsHandleFormattingPunctuationAndDuplicateHeadings()
    {
        var anchors = MarkdownLinkGuard.Anchors("# **你好** `code` (v2)\n# 重复\n# 重复\n# 重复-1\n# 不带尾空格\n");
        Assert.Contains("你好-code-v2", anchors);
        Assert.Contains("重复-1-1", anchors);
        Assert.Contains("不带尾空格", anchors);
    }

    [TestMethod]
    public void XamlBaselineSurvivesCleanSiblingInsertionButRejectsCopiedLiteral()
    {
        using var repository = new TemporaryRepository();
        repository.Write("Probe.xaml", Xaml("<StackPanel><Border Background='#123' /></StackPanel>"));
        var original = XamlGuard.Scan(repository.Root, "B3").Single();
        var exception = new GuardException("B3", original.File, original.Line, original.Key, "旧色值");
        repository.Write("Probe.xaml", Xaml("<StackPanel><Border Background='{StaticResource Brush}' /><Border Background='#123' /></StackPanel>"));
        Assert.IsEmpty(RepositoryFiles.Unexpected(XamlGuard.Scan(repository.Root, "B3"), [exception]));
        repository.Write("Probe.xaml", Xaml("<StackPanel><Border Background='#123' /><Border Background='#123' /></StackPanel>"));
        Assert.HasCount(1, RepositoryFiles.Unexpected(XamlGuard.Scan(repository.Root, "B3"), [exception]));
    }

    [TestMethod]
    public void FileOperationGuardChecksInactivePreprocessorBranches()
    {
        using var repository = new TemporaryRepository();
        repository.Write("src/Sims4ModSieve.Desktop/Probe.xaml.cs", """
            class Probe { void Execute() {
            #if DEBUG
                System.IO.File.Delete("x");
            #else
                System.IO.Directory.Delete("x");
            #endif
            } }
            """);
        Assert.HasCount(2, UiFileOperationGuard.Scan(repository.Root));
    }

    [TestMethod]
    public void MarkdownGuardAcceptsDirectoriesAndMarkdownLineAnchorsAndRejectsUndefinedReferences()
    {
        using var repository = new TemporaryRepository();
        repository.Write("docs/target.md", "# 标题\nsecond\n");
        repository.Write("probe.md", "[目录](docs/)\n[行号](docs/target.md#L1-L2)\n[缺定义][undefined]\n");
        var findings = MarkdownLinkGuard.Scan(repository.Root);
        Assert.HasCount(1, findings, string.Join(Environment.NewLine, findings));
        Assert.AreEqual(3, findings[0].Line);
    }

    [TestMethod]
    public void RunTextGuardAcceptsExplicitObjectModeAndChecksPriorityChildren()
    {
        using var repository = new TemporaryRepository();
        repository.Write("Probe.xaml", Xaml("""
            <StackPanel>
              <Run Text="{Binding A, Mode={x:Static BindingMode.OneWay}}" />
              <Run><Run.Text><Binding Path="A"><Binding.Mode>OneWay</Binding.Mode></Binding></Run.Text></Run>
              <Run><Run.Text><PriorityBinding><Binding Path="A" Mode="OneWay" /><Binding Path="B" /></PriorityBinding></Run.Text></Run>
            </StackPanel>
            """));
        Assert.HasCount(1, XamlGuard.Scan(repository.Root, "B4"));
    }

    private static string Xaml(string content) => "<Window xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'>\n" + content + "\n</Window>";

    [TestMethod]
    public void ThemeResourceGuardRejectsAppAndSiblingResources()
    {
        using var repository = new TemporaryRepository();
        repository.Write("App.xaml", Xaml("""
            <Window.Resources><ResourceDictionary>
              <ResourceDictionary.MergedDictionaries>
                <ResourceDictionary Source="Themes/Base.xaml" />
                <ResourceDictionary Source="Themes/CheckResults.xaml" />
              </ResourceDictionary.MergedDictionaries>
              <Style x:Key="DataTextStyle" />
            </ResourceDictionary></Window.Resources>
            """));
        repository.Write("Themes/Base.xaml", Theme("<Style x:Key='ConflictRowActionStyle' />"));
        repository.Write("Themes/CheckResults.xaml", Theme("""
            <Style x:Key="CheckSelectionTextStyle" BasedOn="{StaticResource DataTextStyle}" />
            <Style x:Key="ButtonStyle" BasedOn="{StaticResource ConflictRowActionStyle}" />
            """));
        var findings = ThemeResourceGuard.Scan(repository.Root);
        Assert.HasCount(2, findings);
        CollectionAssert.AreEquivalent(new[] { "DataTextStyle", "ConflictRowActionStyle" }, findings.Select(finding => finding.Key).ToArray());
        Assert.IsTrue(findings.All(finding => finding.File == "Themes/CheckResults.xaml" && finding.Line > 0));
    }

    [TestMethod]
    public void ThemeResourceGuardAllowsLocalAndTransitiveMergedResources()
    {
        using var repository = new TemporaryRepository();
        repository.Write("Tokens.xaml", Theme("<SolidColorBrush x:Key='InkBrush' />"));
        repository.Write("Themes/Base.xaml", Theme("""
            <ResourceDictionary.MergedDictionaries><ResourceDictionary Source="../Tokens.xaml" /></ResourceDictionary.MergedDictionaries>
            <Style x:Key="DataTextStyle"><Setter Property="Foreground" Value="{StaticResource InkBrush}" /></Style>
            """));
        repository.Write("Themes/CheckResults.xaml", Theme("""
            <ResourceDictionary.MergedDictionaries><ResourceDictionary Source="Base.xaml" /></ResourceDictionary.MergedDictionaries>
            <Style x:Key="CheckSelectionTextStyle" BasedOn="{StaticResource ResourceKey=DataTextStyle}">
              <Setter Property="Foreground"><Setter.Value><StaticResource ResourceKey="InkBrush" /></Setter.Value></Setter>
            </Style>
            <Style x:Key="LocalStyle" BasedOn="{StaticResource CheckSelectionTextStyle}" />
            """));
        Assert.IsEmpty(ThemeResourceGuard.Scan(repository.Root));
    }

    [TestMethod]
    public void ThemeResourceGuardChecksNestedMarkupObjectReferencesAndKeyCase()
    {
        using var repository = new TemporaryRepository();
        repository.Write("Themes/Probe.xaml", Theme("""
            <SolidColorBrush x:Key="InkBrush" />
            <Style x:Key="ProbeStyle"><Setter Property="Foreground" Value="{Binding Brush, FallbackValue={StaticResource inkbrush}}" />
              <Setter Property="Background"><Setter.Value><StaticResource ResourceKey="MissingBrush" /></Setter.Value></Setter>
            </Style>
            """));
        var findings = ThemeResourceGuard.Scan(repository.Root);
        Assert.HasCount(2, findings);
        CollectionAssert.AreEquivalent(new[] { "inkbrush", "MissingBrush" }, findings.Select(finding => finding.Key).ToArray());
    }

    [TestMethod]
    [DataRow("Missing.xaml", false)]
    [DataRow("base.xaml", false)]
    [DataRow("Base.xaml", true)]
    public void ThemeResourceGuardRejectsMissingMergesWrongCaseAndCycles(string source, bool cycle)
    {
        using var repository = new TemporaryRepository();
        repository.Write("Themes/Probe.xaml", Theme($"<ResourceDictionary.MergedDictionaries><ResourceDictionary Source='{source}' /></ResourceDictionary.MergedDictionaries>"));
        repository.Write("Themes/Base.xaml", Theme(cycle
            ? "<ResourceDictionary.MergedDictionaries><ResourceDictionary Source='Probe.xaml' /></ResourceDictionary.MergedDictionaries>"
            : ""));
        Assert.IsNotEmpty(ThemeResourceGuard.Scan(repository.Root));
    }

    private static string Theme(string content) => "<ResourceDictionary xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'>\n" + content + "\n</ResourceDictionary>";

    private sealed class TemporaryRepository : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "Sims4ModSieve-RepositoryGuards-" + Guid.NewGuid().ToString("N"));

        public TemporaryRepository() => Directory.CreateDirectory(Root);

        public void Write(string path, string content)
        {
            var fullPath = Path.Combine(Root, path.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
            File.WriteAllText(fullPath, content);
        }

        public void Dispose() => Directory.Delete(Root, recursive: true);
    }
}
