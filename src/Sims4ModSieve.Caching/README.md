# 扫描哈希缓存

桌面程序和 CLI 的扫描使用 `%LOCALAPPDATA%\Sims4ModSieve\cache\sha256.sqlite3` 缓存整文件和 package 资源内容的 SHA-256。`CachingStableFileHasher` 在缓存命中前后核对文件戳，未命中时将最近取得的戳交给 `StableFileHasher` 作为首次核对的起点。底层读取内容后再取戳比对，重试时重新取戳，只暂存成功结果和返回的文件戳。资源命中、合批与有限预算规则见[缓存架构](../../docs/architecture/性能优化与缓存架构.md#64-三种装饰器的读写契约)。CLI 的 `--no-cache` 跳过两类缓存的读写。

```csharp
using var cache = CachingStableFileHasher.Open(dataDirectory);
var report = await cache.RunAsync(hasher => ScanAsync(hasher, cancellationToken), cancellationToken);
cache.Commit(cancellationToken);
```

`dataDirectory` 是工具的本地数据目录，测试传临时目录。冲突扫描向 `RunAsync` 传入原资源读取器，扫描回调同时接收整文件和资源哈希读取器。扫描正常结束后提交暂存的成功哈希，即使报告有读取问题或未完成分析。桌面窗口关闭时取消进行中的扫描。

- 文件版本由完整路径、大小、UTC 修改时间 ticks、身份是否存在及卷序列号 / FileIdLow / FileIdHigh 组成。身份为 null 与各字段为零的真实身份不同，UInt64 用定长十六进制保存。
- 路径使用完整路径并去尾分隔符，最长 32768 个 UTF-16 字符。无文件身份时按 `Ordinal` 精确比较路径，有身份时按 `OrdinalIgnoreCase` 比较。SQLite 排序规则和命中后的路径核对都使用对应的 .NET 比较规则。硬链接仍按路径分别存储，缓存不跟随重解析点。
- 数据库保存 32 字节 SHA-256 和记录校验值。校验值覆盖文件版本、摘要，以及资源记录的目标、限制和实际输出长度。读取前限制 BLOB 长度，异常记录视为故障。
- 缓存失效条件见[版本和键](../../docs/architecture/性能优化与缓存架构.md#62-版本和键)。
- 每个 `Scan` 复用一条关闭连接池的独立连接，查询只读已提交记录，写入先存入 SQLite TEMP 表。同一个 `Scan` 的并发调用串行使用连接，无需跨源文件 IO 持有写事务。TEMP 可由 SQLite 写到临时文件。扫描外的单次查询可用 `cache.GetSha256`。
- `Commit` 在一个短事务内发布两类哈希，同时移除各表已暂存路径的旧文件版本。同一 package 版本未被请求的资源记录可继续命中。身份模式切换时只清理拼写完全相同的路径。`Dispose`、提交前取消或写入失败不改变已提交数据。进程被杀后临时表消失，主数据库依靠 WAL 恢复。
- 桌面和 CLI 将实际枚举覆盖范围传给缓存会话。删除已消失路径、累计删除数与发布两类哈希在同一事务中完成。范围和整理规则见[缓存架构](../../docs/architecture/性能优化与缓存架构.md#67-范围清理与禁用)。
- 提交前最后检查取消；取消与已完成的原子提交同时发生时，允许保留整批有效数据。取消抛出 `OperationCanceledException`，不伪装成存储故障。
- 打开时检查缓存规则和代次，查询时验证每条命中记录。SQLite 操作失败或命中记录损坏时，本存储对象停用，读取返回 null、暂存和提交返回 false，`IsAvailable` 为 false。锁等待上限为 1 秒。

缓存打开失败或发现损坏时静默回退到实时读取。扫描期间停用缓存时，已消费命中的读取步骤在发布结果前绕过缓存重跑一次。坏库保留原样。后续扩展见[性能与缓存架构第 6 节](../../docs/architecture/性能优化与缓存架构.md#6-缓存设计)，暂存选择见[决策 0010](../../docs/decisions/0010-缓存存储先用连接临时表暂存.md)。

依赖固定为 `Microsoft.Data.Sqlite 10.0.15`，实际解析的 SQLitePCLRaw 为 2.1.13、原生 SQLite 为 3.53.3。版本与许可证见[第三方说明](../../THIRD-PARTY-NOTICES.md)。

## 游戏本体索引

`GameResourceIndex` 使用独立的 `%LOCALAPPDATA%\Sims4ModSieve\cache\game-index.sqlite3`。资源表只保存去重后的 Type、Group、Instance，跳过标记为删除的条目。快照记录安装位置、游戏版本、包清单指纹和完整状态，并分别保存清单问题和 package 读取失败列表。包清单指纹按相对路径排序，用路径、大小、UTC 修改时间计算 SHA-256。只读取 package 目录表。

`RefreshAsync` 核对安装位置、版本、包清单指纹和清单问题。信息一致时复用快照，包括问题未变的不完整快照。文件指纹不变时沿用已确认的格式问题，只复查上次出现访问失败、读取中变化或索引读取失败的包。任一检查项变化，或旧的不完整快照缺少问题列表时，整份重建。游戏版本暂时读不到时，沿用上次已知版本进行复用判断。建库使用同目录下的临时库，结束时重新核对版本和包清单，关闭连接后替换旧库。遇到文件共享冲突时短暂重试，重试前再次核对安装信息。致命失败或提交前取消会保留原库。同一缓存目录只允许一个建库进程。

`FindPresent` 通过资源键主键按批查库，返回命中键和同一快照的元数据。没有快照、快照损坏或格式不兼容时返回 `null`。有 package 读失败或目录未完整枚举时，快照仍可确认已命中的键，未命中为未知。查询已保存的快照时无需连接游戏磁盘。

`FindPresentInstances` 使用 Instance 及可选的 Type 批量查找，忽略 Group。新快照通过 Instance、Type 索引查询，旧快照只扫描一次资源表。

`FindTrayGameMatches` 供桌面健康检查和 CLI 共用：只查询传入快照的引用，核对查询返回的快照未改变后，返回命中和 `TrayGameInfo`。CLI 的 `check-health --tray` 只读此快照，不调用 `PrepareAsync`。[CLI 文件健康检查](../../docs/architecture/架构概览-v4.md#cli-文件健康检查)

旧快照可能漏读三位数资料包。`ReadSnapshot` 将旧快照统一视为不完整，按资源键和按 Instance 的查询都只能确认已命中的资源。

桌面启动不读安装目录的 package。`game-index build` 按需建库或核对现有快照。`Inspect` 先用指定位置，再用上次读取的位置，最后依次查注册表、Steam 库文件夹、Steam 和 EA App 常见位置；读取时间取发布后的 SQLite 文件写入时间。`PrepareAsync` 在安装目录离线时直接返回该位置的旧快照，保留原库。切换到另一个安装位置时，状态只使用与该位置匹配的快照。关闭「使用游戏本体信息」时，建库命令保留现有快照。

桌面健康检查开启「使用游戏本体信息」时，先使用已保存的安装位置。未保存时沿用设置页的默认目录查找，找到有效目录后保存。无快照、快照不完整或游戏版本变化时调用 `PrepareAsync`，完整快照可直接复用。复查失败时保留原库，当前 Tray 检测显示不可用。

真实安装的建库测量在 `GameResourceIndexTests.MeasureRealGameIndexBuild` 中。设置 `SIMS4_MOD_SIEVE_REAL_GAME_ROOT` 后按该方法名过滤运行，测试在临时目录建库并输出键数、大小和耗时。
