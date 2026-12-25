# Sims 4 Mod Sieve · Agent 指南

正式产品名称为 `Sims 4 Mod Sieve`；工程目录、命名空间、程序集和可执行文件使用 `Sims4ModSieve`。

Windows 本地的《模拟人生 4》Mod 整理工具，.NET 10 + WPF。SDK 版本以 [global.json](global.json) 为准。

## 跟用户说话

- 用户没看过你写的那段代码，讲清楚是你的事，不是用户的。用大白话。
- 先说结论和对用户的影响，再说细节。
- 你起的名字、缩写、术语，第一次出现先说是干嘛的。
- 用 [CONTEXT.md](CONTEXT.md) 里的词，别自造叫法。

## 1. 以什么为准

冲突时按顺序：

1. 用户当前的要求和纠正
2. 仓库里的代码与测试
3. 本文件
4. [冲突评级与拆分标准](docs/product/冲突评级与拆分标准.md)
5. `docs/product/产品需求文档.md`
6. [架构概览 v4](docs/architecture/架构概览-v4.md)、`docs/design/UI设计风格规范-v1.md`
7. `docs/archive/`、`docs/research/`

冲突评级与页面归属的产品规则以《冲突评级与拆分标准》为准；代码与测试用于核实现状，尚未对齐的实现不改变该标准。CLI 字段约定暂待对齐。

## 2. 工作方式

- 一次只做指定的一项任务，做完停下汇报。不顺手做下一项，不顺手重构。
- 动手前用一两句话说明要改哪些文件、大概多少改动；明显超出任务时先问。
- 预计跨多个项目或改动较大的任务，先只读调查，不改文件。调查结果写：要改的文件、风险最高的三处（文件:行号）、哪些步骤必须先后做；用户确认后再动手。
- 卡住了就停下来问，不猜：评级归哪一档拿不准、文档和代码对不上、任务描述有两种读法时，不自己编规则往下做。
- 用户给了文件或路径，就直接打开，不全仓库搜索。不为「了解项目」通读仓库。
- 开始前看工作树，保留用户和其他 Agent 未提交的修改。
- 用户只说了一处，就只改那一处，不自行推广成全局规则。
- 修复问题时优先查明是否存在同类问题并汇报；任务范围内统一处理，超出范围时先确认再改。
- 汇报写：改了哪些文件、跑了哪些测试、结果、哪些没验证。
- 汇报最后写「这次卡在哪」：最多两条，挑最耽误事的（偶发测试、跑不通的脚本、过期文档、任务单没说清都算）。写清发生了什么、怎么复现、耽误了多少。没有就写没有，不要凑。只写不修，也不自己开 issue。
- 说法要带证据：指出问题或说改了某处，附「文件:行号」；说测试通过，贴所跑命令和输出的最后几行。没有出处的结论不算数，审查别人的报告时也照此核对。
- 以下事情不做，除非用户在当前对话里明确要求：推送、合并、打 tag、发布；安装或升级依赖、改 `packages.lock.json`；读取或改动密钥、令牌、`.env` 类文件。

## 3. 写代码

- 改动尽量小，只改任务需要的地方。跟着周围代码的命名、写法和注释密度走。
- 防御只放在真正不可信的边界：读文件、解析 package／zip／日志、用户输入。内部调用之间不为不可能发生的情况加检查。
- 不新建抽象、接口或工具类，除非同样的代码已经出现三次。
- 不留注释掉的代码，不写复述代码本身的注释。注释只写「为什么」。
- 改了行为，同一个提交里更新相关文档（README、`docs/`、各项目 README）。

## 4. 写文档

文档写给开发者看：

- 写这个功能做什么、规则是什么、现在做到哪。
- 不写全文摘要、不写给文档自己的验收标准、不写替自己免责的句子。
- 同一条规则只在一个地方写，其他地方链接过去。
- 链接用仓库内相对路径，不写本机绝对路径。由 `RepositoryGuardTests.B5_MarkdownLocalLinksExist` 检查保证，既有断链逐条记入基线。
- 文档只写**现在**是什么样。「什么时候改了什么」写进根目录 [CHANGELOG.md](CHANGELOG.md) 的「未发布」，不在文档开头堆状态更新。
- 用 [CONTEXT.md](CONTEXT.md) 里的叫法。需要新词先加进 CONTEXT.md，不自己另起名字。
- 改了行为的 PR，在同一个 PR 里顺手更新：[架构概览 v4](docs/architecture/架构概览-v4.md) 里对应的那节、CONTEXT.md（有新词时）、CHANGELOG.md。
- 做了有取舍的决定（难回滚、比过几个方案），在 [docs/decisions/](docs/decisions/README.md) 加一份。动手前先看有没有已经否掉的方案。

## 5. 当前状态

- 程序启动时后台检查一次更新，仅有新版本时显示首页右下角图标；安装版从此入口下载、校验安装包，再重启更新。当前历史便携版仍跳转 GitHub 发布页。
- 重复文件检测：界面完整（扫描、选择、回收站删除、撤回、CLI 报告）。
- 冲突检测：四入口总览和基础排查已接入 WPF；package 按 v2 文件关系展示资源覆盖冲突、疑似同一 mod、合集包含及整文件重复卡，脚本按模块卡片展示；支持状态与类型复选筛选、多选批量删除／禁用／忽略、文件关系弹层及虚拟化技术明细。分组与展示规则见 [分组方案 v2](docs/design/冲突检测分组方案-v2.md)，多选规则见 [冲突检测页面方案](docs/design/冲突检测页面方案-v1.md#多选文件)。
  - `Packages`：只读 DBPF 索引与结构预检
  - `Core/Conflicts`：TGI 候选冲突、资源内容比较、文件对汇总、package 包含证明与 v2 文件关系分组（未压缩、zlib；RefPack 返回结构化失败）
  - `Core/Scripts`：`.ts4script` 模块同名碰撞，损坏条目不影响同归档的正常模块
- 设置页：常规、删除与忽略、诊断与反馈、AI 排查、感谢名单、关于已接入；保存共用默认 Mods 与独立 Tray，管理已禁用文件、长期回收站历史和文件忽略，查看和复制脱敏的工具错误诊断。已禁用替代原隔离区，规则见 [设置页面方案](docs/design/设置页面方案-v1.md#已禁用)。
- 安装包、首页更新器及 CI 候选产物已接入，流程见 [安装版发布流程](docs/release/安装版发布流程.md)。当前便携包保留为历史版本，后续只发布安装包；正式发布状态以 GitHub Releases 为准。
- 健康性检查：从冲突总览进入，复用扫描事实检查读取状态、文件结构和未完成项，支持 Mod 启用状态、Resource.cfg、云端文件、来源 OneDrive 提醒、Mods 同级缓存大小、空资源检查及可选的 Tray 检测；手动文件操作复用现有服务，空文件夹支持单行移入回收站与撤回。范围见[产品需求](docs/product/产品需求文档.md#41-健康性检查)，目录操作限制见[文件操作安全](docs/release/file-operation-safety.md#空文件夹)。
- 报错日志分析：CLI 可只读整理游戏与界面报错，按调用栈路径查找经过的脚本 mod。规则见[报错日志读取](docs/architecture/架构概览-v4.md#报错日志读取)。
- 未做：桌面报错日志分析、报错调参与 package 对照、健康检查的后续项目、二分排查、一键体检。package 包含信息尚未接入独立重复检测。

冲突页的状态、技术详情与会话规则见 [冲突检测页面方案](docs/design/冲突检测页面方案-v1.md)。两种检测的来源列表、勾选状态和当前结果各自独立，同次运行期间切换页面保留；重启恢复默认范围，不持久化来源选择或扫描历史。「当前 Mods 文件夹」位置仍共用并保存。

首页和导航里灰色的「尚未开放」不是已完成的功能。

## 6. 项目地图

各块怎么配合、数据怎么流，见[架构概览 v4](docs/architecture/架构概览-v4.md)；全部文档见[文档目录](docs/README.md)。

```text
src/
├─ Sims4ModSieve.Core/        业务逻辑，不依赖 WPF 或 SQLite；第三方只用 SharpZipLib
│  ├─ Duplicates/              重复扫描、建议保留、来源发现与路径规则
│  ├─ Conflicts/               TGI 候选冲突、资源内容比较、文件关系分组、处理预算
│  ├─ Scripts/                 .ts4script 模块碰撞与内容哈希
│  ├─ Packages/                DBPF 预检与读取接口
│  ├─ Health/                  只读收集扫描事实与健康性检查
│  ├─ Tray/                    Tray 文件读取与 CC 引用对照
│  ├─ GameLogs/                只读整理游戏报错与脚本调用栈线索，不判定肇因
│  ├─ Settings/                扫描设置持久化与文件忽略记录
│  ├─ Diagnostics/             扫描性能记录与并发决策
│  └─ Reporting/               JSON / HTML 报告
├─ Sims4ModSieve.Packages/    依赖 Core；唯一引用 LlamaLogic.Packages，只读索引 + 自写资源内容读取
├─ Sims4ModSieve.Caching/     依赖 Core，不依赖 WPF；SQLite 哈希缓存与游戏本体资源索引
├─ Sims4ModSieve.FileOperations/  依赖 Core，不依赖 WPF；Windows 回收站删除与撤回、禁用与恢复、删除与忽略记录
├─ Sims4ModSieve.Desktop/     WPF 界面与会话；调用 Core、Packages、Caching、FileOperations
└─ Sims4ModSieve.Cli/         命令行扫描报告、日志分析、Tray 对照、游戏本体索引与文件操作；复用上述四个项目，不引用 Desktop 项目
tests/
├─ Sims4ModSieve.Core.Tests/      业务规则、解析边界与仓库守卫；Linux 也能跑
├─ Sims4ModSieve.Packages.Tests/  package 读取与冲突集成、游戏本体索引及相关 CLI；含真实样本测试
├─ Sims4ModSieve.Caching.Tests/   哈希缓存命中、失效、事务与故障回退
├─ Sims4ModSieve.Desktop.Tests/   界面、会话、文件操作与 CLI；只能在 Windows 跑（WPF 测试用 STA）
├─ Sims4ModSieve.Benchmarks.Tests/  eng 下基准工具的结果快照、基线对照、复用统计与并发参数
└─ fixtures/                    测试样本，不是项目
```

依赖边界由 `RepositoryGuardTests.B1_DependencyBoundaries` 检查保证，包含项目引用、包引用和源码链接；唯一既有源码链接例外记录在检查白名单中。

真实样本测试默认跳过。设置 `SIMS4_MOD_SIEVE_REAL_MODS=<Mods 路径>` 后用 `--filter TestCategory=RealCorpus` 运行。

## 7. 不能改动的业务规则

### 7.1 建议保留

`Core/Duplicates/DuplicateSelectionService` 是唯一权威：Mods 内优先 → 目录更深优先 → 稳定路径顺序。一键勾选和组勾选都调用它，不在 ViewModel、code-behind 或删除服务里另写判断。

组复选框显示选中的两种情况：当前选择等于建议删除集合；或用户手动选中了整组。用户选中整组时不要自动取消组复选框。

### 7.2 删除与撤回

```text
ViewModel → IFileActionService → IRecycleBinAdapter → Windows Shell
```

- UI 事件里不直接调用删除 API；只删用户明确指定的单个文件、当前勾选的真实文件，或健康页指定的空文件夹结果。不提供通用文件夹删除。UI 不直接调用文件删除／改名 API 由 `RepositoryGuardTests.B2_UiFileOperationsUseServices` 检查保证。
- 执行前按 [文件快照核对规则](docs/release/file-operation-safety.md) 复核；不支持回收站时不退化为永久删除。
- 部分成功和部分失败分别报告。
- 检测页撤回只针对最近一次删除批次（含单文件删除）；原路径已有同名文件时绝不覆盖。设置页长期删除历史的恢复与保留规则见 [删除与忽略](docs/design/设置页面方案-v1.md#删除与忽略)。
- 删除后重建当前重复组，建议仍由 `DuplicateSelectionService` 给出。

确认窗：文件操作统一遵循 [文件操作确认规则](docs/design/冲突检测页面方案-v1.md#多选文件)。

### 7.3 结果会话

| 事件 | 结果 |
|---|---|
| 当前检测页来源列表清空 | 只清空该页结果、选择、扫描状态、删除提示、会话撤回记录 |
| 开始新扫描 | 新建会话替换旧会话 |
| 新增、移除部分、启停来源 | 保留现有结果 |
| 扫描进行中 | 锁定来源复选框 |
| 返回首页再进入 | 保留现有结果 |

新增带状态的功能，接入现有会话生命周期，不在各个按钮旁边各养一套布尔变量。

## 8. 界面

- **避免不必要的次要标签、说明文字、辅助文案、描述性文字和冗余的微文案，让布局、视觉层级、间距和清晰的主操作自己完成解释。**
- 需要补充信息时，优先用 info 图标 + Tooltip，不在区块下面加「帮助说明」、教学段落或口号式文字。
- 去掉说明以后，第一次用的人也要看得懂下一步点哪里、点了会发生什么。
- 保留必要的标签和可访问名称（`AutomationProperties.Name`）。界面清爽不能牺牲可访问性，测试也靠它找控件。
- 危险或不可逆的操作必须说清后果：删除说清楚是进回收站，禁用说清楚是改成 `.off`，批量操作说清楚是多少个文件。
- 报告里说明确定程度的话不是冗余文案：「可能」「确定」「未比完」「报告没有判定哪份会生效」这类是在说实话，不能为了少写字删掉。
- 已有界面删文字、合并标签也算界面改动：先列清单给用户过，不自己删。

视觉、尺寸、颜色、字体见 `docs/design/UI设计风格规范-v1.md`。最常被改坏的几条：

- 气质：克制、温暖、清楚，有工具感。不用默认蓝、大圆角、大面积渐变或玻璃效果。
- 桌面界面文字写在 `src/Sims4ModSieve.Desktop/UiText.resx`，XAML 用 `{x:Static local:UiText.键名}`，C# 用 `UiText.键名`，带变量的用 `string.Format`。整句放一条，变量用 `{0}`，不拆成几段拼接。写进日志或计时文件的内容、标识和测试比对用的文字不放进去。守卫 B10 会拦直接写在代码里的中文。
- 文案用短语，按钮不加句号，不写防御性说明，不把标题、按钮和提示重复说三遍。
- 完整路径必须含文件名，可以截断显示，Tooltip 给全文。
- 首页随窗口舒展，字号和图标不放大；不用 Viewbox 整页缩放。
- 图标自绘矢量，不用 emoji 或 Unicode 方块。图标视觉尺寸和点击热区分开：图标 `IsHitTestVisible=false`，矩形宿主负责命中（批量展开按钮：图标 16×16，热区 24×24）。改命中后运行 `BareIconButtonHitTests`。

界面用到的颜色、字号、间距、圆角和组件样式以 [DESIGN.md](DESIGN.md) 为准：颜色只用令牌名，不直接写 `#` 色值，确实需要新颜色先加进 DESIGN.md；字号、间距、圆角从 DESIGN.md 的档位里选。某个页面自己的尺寸写在该页 XAML 里，不往 DESIGN.md 记；DESIGN.md 只收全程序共用的令牌和组件。新增 `#` 色值由 `RepositoryGuardTests.B3_XamlColorsUseTokens` 检查保证，颜色／画刷令牌定义允许，既有违规逐条记入基线。

## 9. WPF 已知陷阱

1. 改相似 Style 时补丁要带准确的 `x:Key`。曾经改到了 `HeaderNavButtonStyle`，要改的 `BareIconButtonStyle` 没变。
2. 无背景的 `ContentPresenter` 只让 Path 参与命中，热区要用明确的矩形宿主。
3. `Run.Text` 绑定只读属性必须 `Mode=OneWay`，否则确认窗布局时抛 `InvalidOperationException`。绑定是否显式指定 `Mode` 由 `RepositoryGuardTests.B4_RunTextBindingsHaveExplicitMode` 检查保证。
4. WPF 测试要 STA；一个进程里不要反复创建 `Application`。
5. 运行中的应用会锁 EXE／DLL，先关掉再构建。

## 10. 测试范围：
- 改动过程中只跑相关的测试项目，用 --filter 缩到相关的测试类，例如：
  .\eng\dotnet.cmd test .\tests\Sims4ModSieve.Core.Tests -c Release --no-restore --nologo -m:1 --filter "FullyQualifiedName~DuplicateSelectionServiceTests"
- 优先跑修改项目的相关测试类：Core 对应 Core.Tests，Packages 对应 Packages.Tests，界面对应 Desktop.Tests；公共契约或跨项目行为变化时，补跑直接受影响的调用方测试类。
- 只改了文档、注释、文案或纯外观数值，不跑测试，回复里说明「未跑测试，原因：……」。
- 整套测试只在准备发布新版本或合并 PR 前跑一次。
- 测试失败时先查明原因并修复，不通过放宽断言、加长超时、跳过或删除测试让 CI 通过。确认是测试本身写错时，修改前在汇报里说明原因，等用户同意再改。

## 11. 完成标准

- 改在正确的控件和代码路径上，没有扩大范围。
- 代码或行为修改需编译 0 警告 0 错误；是否运行测试按 [测试范围](#10-测试范围) 执行，需运行的相关测试通过。纯文档、注释修改无需构建。
- 自动测试覆盖逻辑和界面行为：判定规则、组号、筛选、忽略、跳转、展开与收起、按钮是否可点击及点击区域命中。
- 不编写断言具体尺寸、间距、颜色、字号、字重等外观数值的测试（例如「宽度必须等于 248」），也不做截图像素比对。外观由用户手动查看；可以保存截图供用户查看。
- 测试可以设置窗口尺寸、读取控件实际尺寸来构造场景或验证命中，但不把这些尺寸本身作为验收断言。
- 每次新增测试，回复中用一句话列出新增测试的名称及各自验证的行为；没有新增测试时明确说明。
- 高风险操作只用临时文件验证，不碰真实 Mods。
- 界面改动要实际启动看过。点击区域、渲染、删除与撤回要有行为证据，编译通过不算完成。

## 12. 常用命令

```powershell
.\eng\dotnet.cmd build .\Sims4ModSieve.sln -c Release --no-restore --nologo -m:1
.\eng\dotnet.cmd test  .\Sims4ModSieve.sln -c Release --no-restore --no-build --nologo -m:1
.\eng\dotnet.cmd run --project .\src\Sims4ModSieve.Desktop\Sims4ModSieve.Desktop.csproj -c Release
```

真实回收站往返测试见 README。

## 13. 代码来源

- 第三方代码只按许可证使用，来源写进 `THIRD-PARTY-NOTICES.md`。
- 格式规则以源码或规范为依据。真实样本只能证伪：样本里没见过某个值，不代表它不存在。

## 14. 与用户协作

- 用户说「这个颜色」「这个位置」，以截图标注和最近一句为准，先弄清是背景、文件区、按钮还是文字。
- 用户纠正后立刻放弃旧方案，不替它辩护，也不跳到另一个极端。
- 可以提判断，但不用架构或规范压过用户明确的产品决定。
- 不让用户反复点击、截图来定位本该由自动测试发现的问题。
- 没验证过的，不报告成已完成。
