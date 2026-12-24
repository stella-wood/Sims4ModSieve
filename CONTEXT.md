# 词汇表

Sieve 里反复出现、又容易被理解歪的词。写代码、写文档、写 issue 都用这里的叫法；需要新词时先加到这里，不要自己另起名字。

「代码里」一栏是对应的类型或字段，方便搜索。

## 扫描范围

| 词 | 意思 | 代码里 |
|---|---|---|
| 来源 | 玩家让 Sieve 扫的一个文件夹。一次扫描可以有多个来源 | `ScanSource`、`--source` |
| 默认 Mods | 设置里保存的 Mods 文件夹，没指定来源时就扫它 | `ModsRoot` |
| Tray | 游戏保存家庭、地块和房间的文件夹，跟 Mods 分开保存 | `TrayRoot` |
| Tray条目 | Tray 中文件名的 `!` 后编号相同的一组文件，代表一个家庭、地块或房间 | `TrayEntry`、`tray list` |
| 可能缺少 CC 或未安装的资料片 | Tray引用在完整读取的 Mods 和游戏本体索引中均未命中 | `TrayReferenceSupply.PossiblyMissing` |
| 游戏本体 | 安装目录中的基础游戏；游戏本体探测同时统计安装的资料包和更新数据 | `game-index probe` |
| 游戏本体索引 | 本机的资源键快照，覆盖游戏本体、已安装的资料包和更新数据。快照不完整时，查到的资源可确认存在，未命中为未知 | `GameResourceIndex`、`game-index build` |
| 包清单指纹 | 对游戏安装目录内各 package 的相对路径、文件大小和 UTC 修改时间计算的摘要 | `GameIndexSnapshot.PackageFingerprint` |
| 文件发现 | 把来源规范化、去掉重叠目录、跳过程序自身文件，列出要扫的文件。三种扫描共用 | `SourceFileDiscovery` |
| 程序目录保护 | 程序放进 Mods 里时，扫描避开程序自身的文件 | `ApplicationDirectoryGuard` |

## 扫描性能

| 词 | 意思 | 代码里 |
|---|---|---|
| 扫描选项快照 | 开始扫描时固定的并发档位和本次存储画像，供索引、内容阶段共用 | `ConflictScanOptions` |
| 并发决定 | 某阶段的请求档位、策略上限、采用上限、存储分类和回退原因；采用上限不是活跃任务峰值 | `ScanConcurrencyDecision` |
| 缓存代次 | 一组兼容的缓存规则对应的数据。按[版本规则](docs/architecture/性能优化与缓存架构.md#62-版本和键)换代后，旧数据和迟到提交都不能生效 | `generation` |
| 缓存暂存 | 一次扫描尚未成功的哈希记录，提交前对读取不可见 | `SqliteSha256Cache.Scan` |
| 枚举范围 | 本次成功列出条目的目录及其条目，用于判断哪些缓存路径已经消失。见[范围清理](docs/architecture/性能优化与缓存架构.md#67-范围清理与禁用) | `ScanCoverage` |

## 文件身份

| 词 | 意思 | 代码里 |
|---|---|---|
| 文件戳 | 扫描时记下的大小、修改时间、卷序列号和文件 ID。动文件前重新读一遍比对 | `FileStamp` |
| 目录身份 | 扫描时记下的卷序列号和文件 ID，用来确认待回收的最外层目录没有被替换，不用目录大小或修改时间代替 | `HealthIssue.DirectoryIdentity`、`FileIdentity` |
| 整文件哈希 | 整个文件内容的 SHA-256，内容一样哈希就一样 | `sha256` |

## 结果

| 词 | 意思 | 代码里 |
|---|---|---|
| 重复 | 内容完全一样的几个文件（整文件哈希相同） | `duplicate` |
| 建议保留 | 一组重复里默认留下的那份，其余默认勾选 | `DuplicateSelectionService` |
| TGI / 资源编号 | package 里每个资源的编号：类型、组、实例三段。两个 package 有相同 TGI，游戏只会用其中一个 | `ResourceKey` |
| 候选冲突 | 被不止一个 package 共有的 TGI，还没比内容 | `Candidates` |
| 资源覆盖冲突 | 两个 package 有相同 TGI 且内容不同，后加载的那个会盖掉前一个 | `resource_conflict`、`OverrideConflict` |
| 疑似同一 mod | 两个文件互相覆盖的资源多到超过门槛，多半是同一个 mod 的新旧版本 | `suspected_same_mod`、`SuspectedSameMod` |
| 合集包含 | 一个大 package（合集）里完整包含了另一个文件的资源 | `bundle_containment`、`BundleContainment` |
| 脚本撞名 | 两个 `.ts4script` 里有同名的 Python 模块 | `script_collision`、`script_duplicate`（内容相同时） |
| 报错线索 | 按报错类别、认出的名称和异常合并的游戏日志记录 | `GameLogClue`、`analyze-logs` |
| 调用栈经过的脚本 mod | 压缩包目录里的脚本路径与报错调用栈中的路径后缀相符的 mod | `GameLogFrame.ScriptMods` |
| 未分析 | 文件读不了、结构坏了或压缩方式不支持，这次没法判断。不等于没问题 | `incomplete`、`read_incomplete` |
| 健康检查 | 查看文件自身的读取状态、文件结构、未完成项及来源环境；扫描只读，文件操作由玩家手动发起 | `Core/Health/HealthCheckService`、`HealthResultSession` |
| 没有资源的 package | 成功读取完整索引后，资源总数为 0 的 package | `HealthIssueKind.EmptyPackage` |
| 无法加载 | 脚本 Python 版本与游戏不符且模块没有可用回退；只在健康检查报告，不参与关系扫描碰撞 | `HealthIssueKind.ScriptNotLoadable`、`script_not_loadable` |
| 空脚本压缩包 | 成功读取 ZIP 后，总条目数为 0 的 ts4script；README、目录条目也计数 | `HealthIssueKind.EmptyScript` |
| Mod 启用状态 | 游戏设置中的 Mod 总开关和脚本开关 | HealthIssueKind.ModEnablement |
| Resource.cfg | Mods 根目录的 package 加载规则文件 | HealthIssueKind.ResourceConfig |
| package 检测层数 | 健康性检查判断 package 层级过深用的层数，自动识别与手动设置见[设置页面方案](docs/design/设置页面方案-v1.md#健康性检查) | `PackageDepthOverride`、`PackageDepthLimit` |
| 云端文件 | 枚举时带 Windows 按需下载属性的 package 或脚本文件 | HealthIssueKind.OnlineOnlyFile |
| OneDrive 同步范围 | Windows 为当前用户登记的 OneDrive 同步根及其子目录 | `HealthIssueKind.OneDriveSource` |
| 缩略图缓存 | Mods 上一层的 localthumbcache.package；健康页只显示大小和手动清理建议 | `HealthIssueKind.ThumbnailCache` |
| 评级 | 每条结果的轻重：异常、有隐患、不影响、未分析。另有把握：确定、可能 | `severity`、`certainty` |
| v2 文件关系分组 | 把冲突按「两个文件之间是什么关系」分组的规则，见[分组方案 v2](docs/design/冲突检测分组方案-v2.md) | `PackageConflictGroupingBuilder` |
| 结果会话 | 一次扫描的结果，只留在这次运行里，切页面保留，重启就没了 | `DuplicateResultSession`、`ConflictResultSession` |

## 文件操作

| 词 | 意思 | 代码里 |
|---|---|---|
| 禁用 | 文件改名加 `.off`，游戏不再读它；可以恢复 | `ModDisableService` |
| 外部禁用 | 在 Sieve 之外改名禁用、由 Mods 扫描登记的文件 | `DisabledModRecord.IsExternal` |
| 删除 | 移进 Windows 回收站，不直接删；可以撤回 | `FileActionService` |
| 空文件夹 | 整棵目录树没有任何文件的目录，只展示最外层；判定见[产品规则](docs/product/产品需求文档.md#41-健康性检查)，回收限制见[文件操作安全](docs/release/file-operation-safety.md#空文件夹) | `HealthIssueKind.EmptyDirectory`、`FileActionTargetKind.EmptyDirectory` |
| 忽略 | 不改文件，只记下来，以后结果里标成已忽略 | `IgnoredFileRecord` |
| 整组复核 | 冲突页所有卡片与重复页在删除或禁用前，检查所选文件所在完整卡片或组的成员是否存在；缺失时提示刷新结果和选择，不读成员内容。见[性能与缓存架构](docs/architecture/性能优化与缓存架构.md#7-删除禁用前的结果成员存在检查) | — |
