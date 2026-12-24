# Sims 4 Mod Sieve

[![CI](https://github.com/stella-wood/Sims4ModSieve/actions/workflows/ci.yml/badge.svg)](https://github.com/stella-wood/Sims4ModSieve/actions/workflows/ci.yml)
[![Release](https://img.shields.io/github/v/release/stella-wood/Sims4ModSieve?include_prereleases)](https://github.com/stella-wood/Sims4ModSieve/releases)
[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](./LICENSE)

把乱糟糟的 Mods 过一遍筛子。

Sims 4 Mod Sieve 是一个给《模拟人生 4》玩家用的 Windows 小工具，帮你找出重复的 Mod 文件、排查 Mod 之间的冲突，并且可以安全地禁用或删除它们。扫描和文件处理在本机完成，启动时联网检查工具更新。

> 本工具永久免费，只在 GitHub 发布。如果你是付钱买到它的，你被骗了。

![Sims 4 Mod Sieve 主界面](docs/images/home.jpg)

## 功能

**重复文件检测**

- 扫描一个或多个文件夹里的 `.package` 和 `.ts4script`
- 找出文件名不同、内容完全相同的副本
- 自动给出建议保留和建议删除，可以逐个、按组或一键处理
- 删除的文件进入 Windows 回收站，最近一次删除可以撤回

**Mod 冲突检测（基础排查）**

- 比较 package 资源和脚本模块，找出互相覆盖的 Mod
- 按资源或模块分组展示，列出涉及哪些文件、为什么冲突
- 需要时可以展开技术详情
- 可以单个或批量删除、禁用或忽略

**禁用与恢复**

- 禁用是原地禁用，文件不移动、不删除
- 扫描 Mods 后，可以在「已禁用」查看和处理已识别的外部禁用文件。 [识别规则](docs/design/设置页面方案-v1.md#已禁用)
- 在「设置 → 删除与忽略」里可以单个、批量或全部恢复
- 支持忽略名单，把不想再看到的文件排除在外

**健康性检查**

- 在[设置 → 常规 → 健康性检查](docs/design/设置页面方案-v1.md#健康性检查)调整 package 检测层数
- 从冲突检测总览进入，查看读取问题、文件层级、空文件夹、下载残留和 Mods 内未解压的压缩包
- 扫描不改动文件；支持打开文件夹、复制路径、单个或批量删除、禁用和忽略；空文件夹可逐行移入回收站并撤回，[核对与限制](docs/release/file-operation-safety.md#空文件夹)
- 勾选 Mods 本身时检查游戏是否启用了 Mod 和本次发现的脚本 Mod
- 检查 Mods 根目录的 Resource.cfg 是否包含 package 加载规则
- 按文件提醒仅联机可用的 package 和脚本。扫描读取内容可能触发下载
- 提醒勾选来源是否位于 OneDrive 同步范围，列出零资源 package、空脚本包；勾选 Mods 本身时显示缩略图缓存大小
- 可选检查 Tray，列出家庭、地块、房间可能缺少的 CC 或未安装的资料片，并显示缺件编号
- 判断时会用到游戏本体信息：设置里打开「使用游戏本体信息」，游戏不在默认位置时在设置里选一次安装位置；第一次检查 Tray 时会读取一次游戏本体，之后只在游戏更新后重读
- 基础排查完成时同步生成健康结果，也可以单独检查；[范围与限制](docs/product/产品需求文档.md#41-健康性检查)

桌面的报错日志分析和二分排查还在开发中。

## 下载与使用

从 0.2.0 起使用安装包，`0.1.0-alpha.1` 便携包保留为历史版本。

1. 打开 [Releases](https://github.com/stella-wood/Sims4ModSieve/releases)，下载 `Sims4ModSieve-版本号-setup.exe`
2. 运行中文安装向导，选择安装位置与快捷方式
3. 安装完成后运行工具；以后从首页「下载更新 → 重启并更新」升级

安装版自带运行环境，不需要另外安装 .NET，也不需要管理员权限。可以用同一页下载的 `.exe.sha256` 核对安装包。更新器无法工作时，可正常关闭工具后手动运行完整安装包。

首次从便携版换用安装版需要下载安装一次，已有设置和管理记录继续使用。安装版详细操作见 [安装版使用说明](docs/release/安装版使用说明.md)，历史便携版见 [便携版使用说明](docs/release/便携版使用说明.md)。

### 第一次运行时 Windows 拦截了怎么办

程序还没有代码签名，Windows SmartScreen 可能会提示「Windows 已保护你的电脑」。点 **更多信息**，再点 **仍要运行** 即可。

### 系统要求

- Windows 10 或 Windows 11（x64）

### 让 AI 帮你查 Mod

新版安装目录里有 `AI-GUIDE.md` 和 `Sims4ModSieve.Cli.exe`。如果你使用的是自带这两个文件的便携包，在解压目录里找。

1. 打开能在你电脑上执行命令的 AI 助手。
2. 在「设置 → AI 排查」复制提示词，补上你遇到的问题发给它。也可以直接把 [AI-GUIDE.md](AI-GUIDE.md) 给它，告诉它 Sieve 在哪里。你可以先打开说明看看它会怎么做。
3. 直接问「帮我看看 Mods 里有没有冲突」或「我是不是重复下载了 Mod」。执行命令前，AI 可能会请你允许。

命令行扫描不会改动 Mod 文件，发现外部禁用文件时会更新 Sieve 的禁用账本。需要处理文件时，AI 可以用 Sieve 先预览要动的文件。你确认后，它可以帮你禁用、恢复或移入回收站。只在云端运行、无法访问这台电脑文件的 AI 助手无法执行本机扫描或文件操作。

## 安全与隐私

- 扫描、分析、生成报告全部在本机完成；程序启动时会向 GitHub 查询一次最新版本号，不上传 Mod、路径或报告
- 不执行 `.ts4script` 里的代码，不修改 package 内部内容
- 删除 Mod 一律进入回收站，没有永久删除
- 删除和禁用前会再次核对文件，防止误操作扫描后被改动过的文件
- 配置和日志保存在 `%LOCALAPPDATA%\Sims4ModSieve\`，不会写进 Mods 文件夹

导出的报告可能包含你电脑上的完整路径，分享前请自己检查一下。

### 卸载

先在「设置 → 删除与忽略」中处理禁用的 Mod，再正常关闭工具，从 Windows「设置 → 应用」卸载。设置与记录默认保留，可明确选择删除；卸载不会替你恢复或删除 Mod。历史便携版的步骤见 [便携版使用说明 · 卸载](docs/release/便携版使用说明.md#卸载)。

## 常见问题

**扫描好慢？**
文件很多时扫描需要一些时间，请耐心等待。没有变化的文件会复用上次的计算结果，再次扫描会快一些。

**禁用以后 Mod 去哪了？**
还在原来的位置，只是游戏暂时不会读取它。在设置里恢复就回来了。

**发现 bug 或者有建议？**
欢迎在 [Issues](https://github.com/stella-wood/Sims4ModSieve/issues) 里反馈。附上「设置 → 诊断与反馈」里复制的版本和系统信息会更好排查。

**提示链接没有跟进去检查？**
可点击「改为扫描真实位置」把目标目录加入当前页的检查范围，再开始扫描。具体规则见[链接与真实位置](docs/design/冲突检测页面方案-v1.md#链接与真实位置)。

## 反馈与联系

- **Bug 和建议**：在 [Issues](https://github.com/stella-wood/Sims4ModSieve/issues) 里反馈。附上「设置 → 诊断与反馈」里复制的版本和系统信息会更好排查。
- **小红书**：一滴海（小红书号 94581120819），日常宣传账号，可以反馈和留言。
- **爱发电**：[afdian.com/a/stella063](https://afdian.com/a/stella063)。Sieve 永久免费，想支持作者可以来这里。

> Sieve 只由作者本人通过 GitHub 和以上账号发布。其他账号自称「正在创作 Sims 4 Mod Sieve」、以作者名义收取赞助或售卖本工具，都与作者无关。

## 从源码构建

需要 .NET SDK 10.0.403 或兼容的 .NET 10 SDK（版本由 `global.json` 固定）。`eng\dotnet.cmd` 会优先使用项目内的本地 SDK，找不到时使用系统的 `dotnet`。两处都没有 SDK 时会报 `A compatible .NET SDK was not found`，先从 [.NET 下载页](https://dotnet.microsoft.com/download/dotnet/10.0) 安装 .NET 10 SDK（不是 Runtime）。

```powershell
.\eng\dotnet.cmd restore .\Sims4ModSieve.sln --locked-mode
.\eng\dotnet.cmd build .\Sims4ModSieve.sln -c Release --no-restore --nologo -m:1
.\eng\dotnet.cmd test .\Sims4ModSieve.sln -c Release --no-build --no-restore --nologo -m:1
```

每次推送到 `main` 或提交 Pull Request，GitHub Actions 会在 Windows 上并行执行还原、构建、测试和安装包验证（`test-desktop (1)`、`test-desktop (2)`、`test-core`、`package`）。失败的 job 有诊断文件时，会上传对应的 `test-failure-diagnostics-*` 工件，其中可包含测试结果和界面截图，保留 7 天。

单实例跨进程测试直接运行 .NET 锁探针，调用与 app 相同的锁实现，不依赖 PowerShell 启动。测试保留 10 秒就绪和退出上限，验证双向互斥、退出后释放及异常退出诊断。

真实 Windows 回收站往返测试默认跳过，因为它会对自动生成的临时文件和空目录树执行回收站删除和恢复（不会访问真实 Mods 文件夹）。目录测试还覆盖原位置撞名和父目录缺失。需要验证时运行：

```powershell
$env:SIMS4_MOD_SIEVE_RUN_RECYCLE_BIN_TEST='1'
.\eng\dotnet.cmd test .\tests\Sims4ModSieve.Desktop.Tests\Sims4ModSieve.Desktop.Tests.csproj `
  -c Release --no-build --no-restore --nologo `
  --filter FullyQualifiedName~WindowsRecycleBinIntegrationTests
.\eng\dotnet.cmd test .\tests\Sims4ModSieve.Desktop.Tests\Sims4ModSieve.Desktop.Tests.csproj `
  -c Release --no-build --no-restore --nologo `
  --filter FullyQualifiedName~EmptyDirectoryPreservesOriginalWhenVolumeRecycleIsDisabled
```

运行桌面版：

```powershell
.\eng\dotnet.cmd run --project .\src\Sims4ModSieve.Desktop\Sims4ModSieve.Desktop.csproj -c Release
```

打包安装版（需要 PowerShell 7）：

```powershell
pwsh -NoProfile -File .\eng\package-installer.ps1
```

产物在 `artifacts/release/`。完整的发布流程见 [安装版发布流程](docs/release/安装版发布流程.md)。

### 命令行（CLI）

CLI 提供扫描、报告和默认 Mods 目录设置，也支持查看已禁用文件、禁用、恢复、移入 Windows 回收站及撤回最近一批删除。文件操作默认预览，确认后加 `--apply`。命令用法和操作日志位置见 [AI 指南](AI-GUIDE.md#文件操作细节)。运行 `Sims4ModSieve.Cli.exe --help` 查看命令，运行 `guide` 查看随程序嵌入的 AI 指南。

`analyze-logs` 可只读查看[游戏报错线索](docs/architecture/架构概览-v4.md#报错日志读取)，包括调用栈经过的脚本 mod。

`Sims4ModSieve.Cli.exe game-index probe --game-root "E:\The Sims 4"` 只读统计游戏本体和资料包。省略 `--game-root` 时检查 注册表、Steam 库文件夹、Steam 和 EA App 的常见安装位置。统计口径见[架构概览](docs/architecture/架构概览-v4.md#7-命令行cli)。

`Sims4ModSieve.Cli.exe game-index build --game-root "E:\The Sims 4"` 建立或复用本机的游戏本体索引快照，输出去重后的键数、库文件大小和耗时。可省略 `--game-root` 来沿用设置或上次读取的位置。安装目录离线时可继续使用该位置的快照。桌面端可在「设置 → 常规 → 游戏本体」管理安装位置和查看快照状态。[游戏本体索引](src/Sims4ModSieve.Caching/README.md#游戏本体索引)

`Sims4ModSieve.Cli.exe tray list` 只读列出「设置 → 常规」中已保存的 Tray 文件夹内的Tray条目、资源编号、出现次数和读取状态。[Tray读取规则](docs/architecture/架构概览-v4.md#tray读取)

`check-health --tray` 在文件健康检查中顺带查 Tray 缺 CC；可用 `--tray-root` 指定目录，否则沿用已保存的 Tray。它只读已有游戏本体索引，不自动建库。[CLI 文件健康检查](docs/architecture/架构概览-v4.md#cli-文件健康检查)

整文件哈希、package 索引和资源内容共用已保存的扫描并发设置；没有可读并发设置时用自动档。标准错误输出各读取阶段的并发决定。存储探测和有限预算规则见[自动并发](docs/architecture/性能优化与缓存架构.md#41-自动并发)。

桌面程序和 CLI 的扫描可复用未变化文件的整文件及 package 资源 SHA-256。桌面程序可在[常规设置的「扫描性能」](docs/design/设置页面方案-v1.md#缓存)查看缓存大小和清除。排查结果时，CLI 加 `--no-cache` 可直接计算。缓存位置和提交规则见[缓存项目说明](src/Sims4ModSieve.Caching/README.md)。

```powershell
.\eng\dotnet.cmd run --project .\src\Sims4ModSieve.Cli\Sims4ModSieve.Cli.csproj -c Release -- `
  scan-duplicates `
  --source "D:\Documents\Electronic Arts\The Sims 4\Mods" `
  --mods-root "D:\Documents\Electronic Arts\The Sims 4\Mods" `
  --extension .package `
  --extension .ts4script `
  --json ".\artifacts\duplicate-report.json" `
  --html ".\artifacts\duplicate-report.html"
```

显式指定 `--source` 时，查重命令省略 `--extension` 会扫描全部文件。省略 `--source` 时，三个命令沿用桌面端重启后的范围，扫描默认 Mods 下支持的 Mod 文件。推荐使用 `--json "<报告文件路径>"`，先查看标准错误的完整摘要，再按需分段读报告；另存时请指定尚不存在的文件。`--json -` 留给较短报告或用户明确要求直接查看的场合。不写 `--json` 时沿用当前目录写文件并显示摘要的行为。有发现或未分析项时仍会输出报告，退出码为 `1`。读取设置、写报告等异常冒到命令顶层时，退出码为 `4`，标准错误给出原因，报告可能尚未生成或只写出一部分。

三个扫描命令和 `check-health` 运行时可按 Ctrl+C 取消。退出码同样为 `1`，标准错误会提示哪项检查已取消。若报告已经开始写入，程序会先写完报告再退出。

三个扫描命令支持按 `--severity`、`--kind` 筛选、用 `--limit` 限制组数、用 `--summary-only` 只输出汇总；`scan-conflicts` 还支持 `--omit-resource-keys`。汇总和退出码始终按完整结果计算，报告带完整性与省略数量字段。参数取值和 HTML 规则以 `--help` 为准，JSON 字段含义见 [AI 指南 · 报告字段](AI-GUIDE.md#报告字段)。

### 项目结构

```text
src/
├─ Sims4ModSieve.Core/       扫描、Hash、重复分组、冲突分析和报告
├─ Sims4ModSieve.Packages/   DBPF 只读读取（基于 LlamaLogic.Packages）
├─ Sims4ModSieve.Caching/    扫描哈希缓存与游戏本体索引快照
├─ Sims4ModSieve.FileOperations/  桌面和 CLI 共用的 Windows 文件操作
├─ Sims4ModSieve.Cli/        命令行入口
└─ Sims4ModSieve.Desktop/    WPF 桌面界面
tests/                       各模块的测试
eng/                         构建、打包和辅助脚本
docs/                        设计与发布文档
```

开发和测试约定见 [AGENTS.md](AGENTS.md)。

## 第三方组件

依赖与许可证见 [THIRD-PARTY-NOTICES.md](./THIRD-PARTY-NOTICES.md)。

## 许可证

[MIT License](./LICENSE)
