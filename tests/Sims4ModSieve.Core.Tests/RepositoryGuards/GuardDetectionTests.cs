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
    public void UiTextGuardFindsChineseInCodeAndXaml()
    {
        using var repository = new TemporaryRepository();
        repository.Write("src/Sims4ModSieve.Desktop/Probe.cs", """
            class Probe {
                string Plain = "删除";
                string Escaped = "\u5220";
                string Count(int n) => $"共 {n} 个";
                string Nested(bool b) => $"{(b ? "是" : "no")}";
            }
            """);
        repository.Write("src/Sims4ModSieve.Desktop/Probe.xaml", Xaml("""
            <StackPanel>
              <TextBlock Text="标题" />
              <TextBlock>正文</TextBlock>
              <Style><Setter Property="Text" Value="样式" /></Style>
            </StackPanel>
            """));
        var findings = RepositoryGuardTests.Scan(repository.Root, "B10");
        Assert.HasCount(4, findings.Where(finding => finding.File.EndsWith(".cs", StringComparison.Ordinal)));
        Assert.HasCount(3, findings.Where(finding => finding.File.EndsWith(".xaml", StringComparison.Ordinal)));
    }

    [TestMethod]
    public void UiTextGuardIgnoresCommentsFontNamesResourcesAndOtherProjects()
    {
        using var repository = new TemporaryRepository();
        repository.Write("src/Sims4ModSieve.Desktop/Probe.cs", """
            /// <summary>说明</summary>
            class Probe { /* 注释 */ string Text = UiText.Common_Delete; string Icon = "delete"; } // 注释
            """);
        repository.Write("src/Sims4ModSieve.Desktop/Probe.xaml", Xaml("""
            <StackPanel>
              <!-- 注释 -->
              <TextBlock FontFamily="等线" Text="{x:Static local:UiText.Common_Delete}" />
              <Style><Setter Property="FontFamily" Value="Segoe UI, 等线" /></Style>
            </StackPanel>
            """).Replace("<StackPanel>", "<StackPanel xmlns:local='clr-namespace:Sims4ModSieve.Desktop'>"));
        repository.Write("src/Sims4ModSieve.Core/Probe.cs", "class Probe { string Text = \"底层\"; }");
        Assert.IsEmpty(RepositoryGuardTests.Scan(repository.Root, "B10"));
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

    [TestMethod]
    [DataRow("[TestClass] class Other { [TestMethod] public void Run() { } }")]
    [DataRow("[TestClass] class Probe { [TestMethod] public void Renamed() { } }")]
    [DataRow("[TestClass] class Probe { public void Run() { } }")]
    [DataRow("class Probe { [TestMethod] public void Run() { } }")]
    public void GoldenPathGuardRejectsMissingTests(string source)
    {
        using var repository = new TemporaryRepository();
        WriteGoldenPath(repository, source);
        var finding = GoldenPathGuard.Scan(repository.Root).Single();
        Assert.Contains("找不到真实测试方法", finding.Problem);
        Assert.Contains("probe（临时路径）", finding.Problem);
        Assert.Contains("Probe.Run", finding.Problem);
        Assert.Contains("guardedBy", finding.Fix);
    }

    [TestMethod]
    [DataRow("[TestClass] class Probe { [TestMethod, Ignore] public void Run() { } }")]
    [DataRow("[TestClass, Ignore] class Probe { [TestMethod] public void Run() { } }")]
    [DataRow("using Skip = Microsoft.VisualStudio.TestTools.UnitTesting.IgnoreAttribute; [TestClass] class Probe { [TestMethod, Skip] public void Run() { } }")]
    public void GoldenPathGuardRejectsIgnoredTests(string source)
    {
        using var repository = new TemporaryRepository();
        WriteGoldenPath(repository, source);
        var finding = GoldenPathGuard.Scan(repository.Root).Single();
        Assert.Contains("[Ignore]", finding.Problem);
        Assert.AreEqual("tests/Probe.cs", finding.File);
        Assert.IsTrue(finding.Line > 0);
    }

    [TestMethod]
    [DataRow("Assert.Inconclusive(\"skip\");")]
    [DataRow("if (true) Assert.Inconclusive(\"skip\");")]
    [DataRow("Check.Inconclusive(\"skip\");")]
    [DataRow("Inconclusive(\"skip\");")]
    public void GoldenPathGuardRejectsInconclusiveIncludingAliasesAndStaticImports(string body)
    {
        using var repository = new TemporaryRepository();
        WriteGoldenPath(repository, "using Check = Microsoft.VisualStudio.TestTools.UnitTesting.Assert; using static Microsoft.VisualStudio.TestTools.UnitTesting.Assert; "
            + "[TestClass] class Probe { [TestMethod] public void Run() { " + body + " } }");
        var finding = GoldenPathGuard.Scan(repository.Root).Single();
        Assert.Contains("Assert.Inconclusive", finding.Problem);
        Assert.Contains("probe（临时路径）", finding.Problem);
        Assert.Contains("Probe.Run", finding.Problem);
    }

    [TestMethod]
    public void GoldenPathGuardAllowsOnlyExplicitRecycleSwitchException()
    {
        using var repository = new TemporaryRepository();
        const string condition = "Environment.GetEnvironmentVariable(\"SIMS4_MOD_SIEVE_RUN_RECYCLE_BIN_TEST\") != \"1\"";
        const string call = "Assert.Inconclusive(\"enable recycle test\")";
        WriteGoldenPath(repository, $"[TestClass] class Probe {{ [TestMethod] public void Run() {{ if ({condition}) {{ {call}; }} }} }}");
        repository.Write(RepositoryFiles.GuardDirectory + "/Allowlist.json", System.Text.Json.JsonSerializer.Serialize(new[]
        {
            new GuardException("B8", "tests/Probe.cs", 99, $"Probe.Run|{condition}|{call}", "仅回收站环境开关；CI 常开"),
        }));
        var exceptions = System.Text.Json.JsonSerializer.Deserialize<GuardException[]>(File.ReadAllText(
            Path.Combine(repository.Root, RepositoryFiles.GuardDirectory, "Allowlist.json")))!;
        var findings = GoldenPathGuard.Scan(repository.Root);
        Assert.HasCount(1, findings);
        Assert.HasCount(1, RepositoryFiles.Unexpected(findings, []));
        Assert.IsEmpty(RepositoryFiles.Unexpected(findings, exceptions));

        repository.Write("tests/Probe.cs", $"[TestClass] class Probe {{ [TestMethod] public void Run() {{ {call}; }} }}");
        Assert.HasCount(2, RepositoryFiles.Unexpected(GoldenPathGuard.Scan(repository.Root), exceptions));
        repository.Write("tests/Probe.cs", $"[TestClass] class Probe {{ [TestMethod] public void Run() {{ if ({condition}) {{ }} else {{ {call}; }} }} }}");
        Assert.HasCount(2, RepositoryFiles.Unexpected(GoldenPathGuard.Scan(repository.Root), exceptions));
        Assert.HasCount(2, RepositoryFiles.Unexpected(findings, [exceptions[0] with { File = "tests/Other.cs" }]));
        Assert.HasCount(2, RepositoryFiles.Unexpected(findings, [exceptions[0] with { Key = exceptions[0].Key.Replace("Probe.Run", "Probe.Other", StringComparison.Ordinal) }]));
        Assert.HasCount(2, RepositoryFiles.Unexpected(findings, [exceptions[0] with { Key = exceptions[0].Key.Replace("enable recycle test", "other skip", StringComparison.Ordinal) }]));
    }

    [TestMethod]
    public void GoldenPathGuardIgnoresCommentsStringsAndUnrelatedAssertTypes()
    {
        using var repository = new TemporaryRepository();
        WriteGoldenPath(repository, """
            [TestClass] class Probe {
                [TestMethod] public void Run() {
                    // [Ignore] Assert.Inconclusive("skip");
                    var example = "Assert.Inconclusive(\"skip\")";
                    Assert.Inconclusive(example);
                }
            }
            class Assert { public static void Inconclusive(string message) { } }
            """);
        Assert.IsEmpty(GoldenPathGuard.Scan(repository.Root));
    }

    [TestMethod]
    public void GoldenPathGuardChecksInactiveBranchesAndExpressionBodies()
    {
        using var repository = new TemporaryRepository();
        WriteGoldenPath(repository, """
            [TestClass] class Probe {
                [TestMethod] public void Run() => Assert.Inconclusive("expression body");
            #if DEBUG
                [TestMethod, Ignore] public void Other() { }
            #endif
            }
            """);
        repository.Write("eng/golden-paths.json", """
            [{ "id": "probe", "name": "临时路径", "guardedBy": ["Probe.Run", "Probe.Other"] }]
            """);
        Assert.HasCount(2, GoldenPathGuard.Scan(repository.Root));
    }

    [TestMethod]
    public void GoldenPathGuardChecksPowerShellCaseNamesInsteadOfComments()
    {
        using var repository = new TemporaryRepository();
        WriteGoldenPath(repository, "", "ps1:UpgradeSettings");
        repository.Write("eng/test-installer.ps1", "# Write-Host \"PASS UpgradeSettings\"\nWrite-Host \"PASS UpgradeSettingsRenamed\"\n");
        var finding = GoldenPathGuard.Scan(repository.Root).Single();
        Assert.Contains("找不到 PowerShell 用例", finding.Problem);
        repository.Write("eng/test-installer.ps1", "Write-Host \"PASS UpgradeSettings ($oldVersion -> $newVersion)\"\n");
        Assert.IsEmpty(GoldenPathGuard.Scan(repository.Root));
    }

    [TestMethod]
    public void GoldenPathGuardReportsAllPathsSharingTheSameTestOnce()
    {
        using var repository = new TemporaryRepository();
        WriteGoldenPath(repository, "[TestClass] class Probe { [TestMethod] public void Run() { Assert.Inconclusive(\"skip\"); } }");
        repository.Write("eng/golden-paths.json", """
            [
                { "id": "first", "name": "第一条", "guardedBy": ["Probe.Run"] },
                { "id": "second", "name": "第二条", "guardedBy": ["Probe.Run"] }
            ]
            """);
        var finding = GoldenPathGuard.Scan(repository.Root).Single();
        Assert.Contains("first（第一条）", finding.Problem);
        Assert.Contains("second（第二条）", finding.Problem);
    }

    [TestMethod]
    public void GoldenPathGuardAllowsPathGatedPowerShellCaseButStillRequiresPassName()
    {
        using var repository = new TemporaryRepository();
        WriteGoldenPath(repository, "", "ps1:PreviousReleaseUpgradeVersionAndSettings");
        const string script = """
            function Test-PreviousReleaseUpgrade {
                Write-Host "PASS PreviousReleaseUpgradeVersionAndSettings ($oldVersion -> $newVersion)"
            }
            if ($SkipPreviousReleaseUpgrade) {
                Write-Host "SKIP PreviousReleaseUpgrade: PR has no installer/update path changes"
            } else {
                Test-PreviousReleaseUpgrade
            }
            """;
        repository.Write("eng/test-installer.ps1", script);
        Assert.IsEmpty(GoldenPathGuard.Scan(repository.Root));
        repository.Write("eng/test-installer.ps1", script.Replace("PASS PreviousReleaseUpgradeVersionAndSettings", "PASS Renamed", StringComparison.Ordinal));
        Assert.Contains("找不到 PowerShell 用例", GoldenPathGuard.Scan(repository.Root).Single().Problem);
    }

    private static void WriteGoldenPath(TemporaryRepository repository, string source, string test = "Probe.Run")
    {
        repository.Write("eng/golden-paths.json", System.Text.Json.JsonSerializer.Serialize(new[]
        {
            new { id = "probe", name = "临时路径", guardedBy = new[] { test } },
        }));
        repository.Write("tests/Probe.cs", source);
    }

    [TestMethod]
    [DataRow("见[说明](docs/architecture/a.md#x)。", 1)]
    [DataRow("见[说明](./docs/a.md)。", 1)]
    [DataRow("见[说明](CHANGELOG.md)。", 1)]
    [DataRow("[说明]: docs/a.md", 1)]
    [DataRow("字段见 docs/architecture/a.md。", 1)]
    [DataRow("规则写在 `docs/release/b.md` 里。", 1)]
    [DataRow("参见 CONTEXT.md。", 1)]
    [DataRow("见[说明](https://github.com/stella-wood/Sims4ModSieve/blob/main/docs/a.md#x)。", 1)]
    [DataRow("见 https://github.com/stella-wood/Sims4ModSieve/tree/main/docs 。", 1)]
    [DataRow("见[说明](https://GitHub.com/Stella-Wood/Sims4ModSieve/wiki)。", 1)]
    public void AiGuideGuardRejectsRelativeDocumentPaths(string line, int count)
    {
        using var repository = new TemporaryRepository();
        repository.Write("AI-GUIDE.md", "# 指南\n\n" + line + "\n");
        var findings = AiGuideGuard.Scan(repository.Root);
        Assert.HasCount(count, findings, string.Join(Environment.NewLine, findings));
        Assert.AreEqual(3, findings[0].Line);
        Assert.AreEqual("B9", findings[0].Rule);
    }

    [TestMethod]
    public void AiGuideGuardAllowsThirdPartyPagesAndTheGuideItself()
    {
        using var repository = new TemporaryRepository();
        repository.Write("AI-GUIDE.md", """
            # 指南

            [MCCC 排查说明](https://deaderpool-mccc.com/troubleshooting)
            别家仓库的文档 https://github.com/someone/tool/blob/main/docs/b.md 不算本仓库。
            [联系](mailto:someone@example.com)
            安装目录里有 AI-GUIDE.md，`guide` 命令输出同一份内容。
            程序在 `%LOCALAPPDATA%\Programs\Sims4ModSieve\Sims4ModSieve.Cli.exe`。
            """);
        Assert.IsEmpty(AiGuideGuard.Scan(repository.Root));
    }

    [TestMethod]
    public void AiGuideGuardIgnoresOtherMarkdownFiles()
    {
        using var repository = new TemporaryRepository();
        repository.Write("README.md", "见[说明](docs/a.md)。");
        Assert.IsEmpty(AiGuideGuard.Scan(repository.Root));
    }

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
