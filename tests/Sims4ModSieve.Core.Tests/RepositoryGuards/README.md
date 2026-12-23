# 仓库守护检查

检查由现有 Core.Tests 和 CI 的 test-core 步骤运行，不需要 Windows 或 WPF 运行时。测试项目直接使用当前 .NET SDK 附带的 Roslyn 程序集，没有新增 NuGet 包。

```sh
dotnet test tests/Sims4ModSieve.Core.Tests -c Release --no-restore --nologo -m:1 --filter FullyQualifiedName~RepositoryGuards
```

| 入口（RepositoryGuardTests） | 实现 | 规则 |
|---|---|---|
| B1_DependencyBoundaries | DependencyBoundaryGuard.cs | XML 读取 csproj 的 ProjectReference、PackageReference、Compile Include/Update，也检查程序集引用、FrameworkReference、UseWPF、SDK。Windows/Linux 分隔符统一处理，条件项一并检查，无法解析的引用表达式报错。 |
| B2_UiFileOperationsUseServices | UiFileOperationGuard.cs | Roslyn 解析 Desktop 全部 C# 的文件删除、移动、替换、改名 API。识别全限定名、类型别名、静态导入及 FileInfo/DirectoryInfo 实例调用；检查条件编译的各分支。 |
| B3_XamlColorsUseTokens | XamlGuard.cs | XML 检查 XAML 属性、Setter 和属性元素中的十六进制色值；仅资源集合内带 x:Key 的 Color/画刷定义允许字面值，资源字典里的 Style/模板仍检查。 |
| B4_RunTextBindingsHaveExplicitMode | XamlGuard.cs | 检查 Run.Text 的标记扩展和对象形式绑定是否显式指定 Mode，嵌套 Converter 绑定的 Mode 不能代替外层绑定的 Mode。 |
| B5_MarkdownLocalLinksExist | MarkdownLinkGuard.cs | 检查 Markdown 内联链接、图片、引用定义、HTML a/img 的相对目标；逐级核对大小写。支持 GitHub 标题锚点（含重复标题、Setext 标题）、HTML id/name、文件行号锚点及 URL 编码。 |
| B6_ThemeStaticResourcesAreSelfContained | ThemeResourceGuard.cs | 扫描 Themes/*.xaml 的 StaticResource（含嵌套标记扩展与对象形式），键必须定义在本文件或其递归 MergedDictionaries 引用的文件中；不借用 App 或兄弟字典的资源。检查合并路径大小写、缺失文件和循环引用。 |
| B7_XamlAvoidsSemiBold | XamlGuard.cs | 检查 XAML 属性、Setter 和属性元素里的 FontWeight，不允许 SemiBold/DemiBold。界面中文字体（等线、微软雅黑）没有半粗字面，WPF 会把 SemiBold 就近渲染成 Bold，导致满屏粗体；用 Normal，层级靠字号和颜色，确需强调用 Bold。FontFamily 里的「Bahnschrift SemiBold」是字体名，不算。 |
| B8_GoldenPathTestsExistAndCannotBeSkipped | GoldenPathGuard.cs | 读取 eng/golden-paths.json 的 guardedBy，Roslyn 核对 tests/ 中真实的 TestClass/TestMethod，禁止方法及所属类的 Ignore、方法体（含表达式体）的 Assert.Inconclusive，识别别名与静态导入并检查条件编译各分支。ps1:用例名 对应 eng/*.ps1 中 Write-Host 输出的精确 PASS 用例名。 |
| B9_AiGuideHasNoRepositoryDocuments | AiGuideGuard.cs | 只查仓库根目录的 AI-GUIDE.md。它随 CLI 嵌入、随安装包分发，读它的是玩家电脑上帮玩家查 mod 的 AI，开发文档跟它无关，它要知道的都得直接写在指南里。不许出现指向仓库内文档的相对链接，正文（含行内代码）里不许出现 docs/、src/、tests/、eng/ 开头的仓库路径或其他 .md 文件名（AI-GUIDE.md 自身除外），也不许出现本仓库（github.com/stella-wood/Sims4ModSieve）的任何网址。给玩家排查用的第三方网页可以保留。 |
| B10_DesktopChineseTextLivesInResources | UiTextGuard.cs | Desktop 的 C# 字符串（含插值字符串）和 XAML 属性、正文里不允许直接写中文，界面文字写进 UiText.resx。注释和 FontFamily 不检查。只认中文字符，直接写的英文文案查不出来。 |

扫描排除隐藏目录、bin、obj、artifacts、TestResults、spikes 和目录符号链接，不读取凭据或构建产物。B5 仍会核对链接指向的文件是否存在；链接指向被排除的目录不代表自动豁免。外部 http(s) 链接不联网检查，代码块、行内代码和注释中的示例不算链接。其他非文件协议（例如 mailto）不检查目标；file 协议、本机绝对路径、仓库外路径均拒绝。

B1 针对项目文件声明，不执行完整 MSBuild 求值或分析外部导入文件。B2 用 .NET 基础程序集解析文件 API，无需在 Linux 上编译 WPF；不分析反射、dynamic 或自定义封装内部的调用。B5 支持仓库使用的 Markdown 写法，不是完整 CommonMark 实现；非 Markdown 文件除 #L行号外的自定义锚点只检查文件存在。

## 例外维护

- Allowlist.json：B1 仅允许 CLI 链接现有 WindowsStorageProfile.cs；B2 仅允许更新器自身临时文件清理和工具日志轮转的六个现有调用。每条都限定文件和具体引用/调用；不按整个目录或文件放行。
- B8 的 Allowlist.json 仅登记已注册的四个真实回收站测试开关：WindowsRecycleBinIntegrationTests 的 UnicodeFileCanRoundTripThroughWindowsRecycleBin、PersistentHistoryValidatesExactRecycleItemAndNeverOverwrites、NestedEmptyDirectoryRoundTripsExactRecycleEntryAndRejectsRestoreCollisions，以及 CliFileCommandsTests.CliRoundTripsThroughWindowsRecycleBin。按文件、方法、环境变量条件与调用表达式精确匹配，只有 SIMS4_MOD_SIEVE_RUN_RECYCLE_BIN_TEST 不为 1 的 if 主分支内允许跳过（CI 常开）；移除条件、移到 else、修改表达式或复制调用都会失败。
- Baseline.json：保留已有 XAML 色值和实施时确认的 Markdown 断链，不改变原文件。B10 登记的是日志、CLI 共用、内部比对等不进资源文件的文字，C# 按类型、成员和字符串原文匹配。Run.Text 当前没有例外。
- 每条例外包含规则、文件、采集时行号、匹配键和理由。行号只供定位，不参与匹配；XAML 按元素类型、命名范围和原值匹配，Markdown 按来源文件和原链接匹配，重复项按条数消耗。新增同样的违规不能借用旧条目。
- 失败会显示文件、行号、问题和修正方法。通常应修正新增违规；确需例外时逐条审查并写明用途、范围和原因，不自动重建基线。修正旧违规后要移除对应例外，失效例外也会使测试失败。

GuardDetectionTests 使用自动生成的临时目录验证违规、合法写法、大小写、误报和基线数量限制，不操作真实 Mods。
