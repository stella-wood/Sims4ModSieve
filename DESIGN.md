# 设计令牌与组件

界面上用到的颜色、字号、间距、圆角，都在这里有名字。写 XAML 时**只用这里的名字**，不直接写色值和随手的数字。

- 这份管「用什么值」。页面怎么布局、为什么这样设计，见 [UI 设计风格规范](docs/design/UI设计风格规范-v1.md)。
- 令牌名就是 XAML 资源的 `x:Key`。
- 标了「**待迁移**」的令牌，代码里还没有对应资源，页面里仍是写死的值；迁移时把写死的值换成令牌，见文末「迁移」。

## 颜色

### 中性色

| 令牌 | 值 | 用在 | 现在代码里 |
|---|---|---|---|
| `WindowBrush` | `#F6F5F2` | 页面底色 | 已有 |
| `SurfaceBrush` | `#FFFFFF` | 卡片表面 | 已有 |
| `SurfaceSunkenBrush` | `#F3F1ED` | 展开的文件区、卡片里凹下去的区域、结果搜索框底色 | 已有（旧文件区颜色待迁移） |
| `SurfaceMutedBrush` | `#EAE7E2` | 当前 Mods 区等成块的浅灰底 | 待迁移（`#ECEAE7` `#E8E4DE` 并入） |
| `ControlBrush` | `#E4E0DB` | 次按钮底 | 在 `SecondaryButtonStyle` 里写死 |
| `ControlHoverBrush` | `#DAD5CF` | 次按钮悬停 | 同上（`#DED8D0` 并入） |
| `GhostHoverBrush` | `#E2DED8` | Ghost 按钮悬停底 | 在 `GhostButtonStyle` 里写死 |
| `BorderBrush` | `#D5D0CA` | 通用细边框 | 已有 |
| `DividerBrush` | `#D8D3CC` | 分组虚线（1 DIP，透明度 0.78，虚线 `2,4`） | 待迁移 |
| `BorderStrongBrush` | `#C8C1B8` | 需要更明显的边框 | 待迁移 |

### 文字色

| 令牌 | 值 | 用在 | 现在代码里 |
|---|---|---|---|
| `InkBrush` | `#2B2927` | 主文字 | 已有 |
| `MutedBrush` | `#706C67` | 次要文字 | 已有 |
| `FilePathBrush` | `#948F8A` | 文件行里的完整路径（健康检查、冲突检测共用的文件行），比次要文字淡一档，和文件名拉开 | 已有 |
| `SubtleBrush` | `#948C84` | 更弱的说明、未分析状态 | 待迁移（`#A39E98` `#9C9C9C` 并入） |

### 强调色

| 令牌 | 值 | 用在 | 现在代码里 |
|---|---|---|---|
| `AccentBrush` | `#6F5A91` | 主要强调紫、主按钮 | 已有 |
| `AccentHoverBrush` | `#624D89` | 主按钮悬停 | 在 `PrimaryButtonStyle` 里写死 |
| `HoverTextBrush` | `#603B8C` | 文字悬停变色（导航、筛选标签等），新增同类效果都用它 | 已有 |
| `AccentSoftBrush` | `#E6E0ED` | 浅紫底：标签、首页图标底、侧栏选中态 | 已有（`#EEE9F3` 待确认是否并入） |
| `AccentSoftHoverBrush` | `#F5F2F8` | 更浅的紫底：侧栏图标悬停与焦点态 | 已有 |
| `AccentLightBrush` | `#A892C5` | 「选择 / 更改」这类轻量路径操作。只用于这类辅助操作，不当正文、按钮或错误色 | 待迁移（12 处） |

### 状态色

评级的颜色全程序统一，界面和报告共用。

| 令牌 | 值 | 评级 | 现在代码里 |
|---|---|---|---|
| `AbnormalBrush` | `#D33C2E` | 异常 | `ConflictPage.xaml` 局部 `ConflictNeedReviewBrush` |
| `RiskBrush` | `#D99316` | 有隐患 | `ConflictPage.xaml` 局部 `ConflictCanOrganizeBrush` |
| `IncompleteBrush` | 同 `SubtleBrush` | 未分析 | `ConflictPage.xaml` 局部 `ConflictIncompleteBrush` |
| `NoEffectBrush` | `#58966B` | 不影响 | `ConflictPage.xaml` 健康性检查的结果卡圆点 |
| `HealthAbnormalTextBrush` | `#AA4036` | 异常的文件提示 | 健康性检查 |
| `HealthRiskTextBrush` | `#8B5914` | 有隐患的文件提示 | 健康性检查 |
| `HealthNoEffectTextBrush` | `#386B47` | 不影响的文件提示 | 健康性检查 |
| `HealthIncompleteTextBrush` | `#69645F` | 未分析的文件提示 | 健康性检查 |
| `WarningTextBrush` | `#9A6A32` | 「不可访问」这类提示文字 | 待迁移（9 处） |
| `UpdateFailureToastBrush` | `#F8EFED` | 关于页及健康检查错误提示底色 | `App.xaml` 共享资源 |
| `UpdateFailureToastTextBrush` | `#9F4944` | 关于页及健康检查错误提示文字 | `App.xaml` 共享资源 |
| `UpdateReleaseLinkBrush` | `#8068A3` | 「打开发布页」文字 | 关于页局部资源 |

`#F8EFED`、`#F8F3E8`、`#88774E`、`#FBF8FC` 各只出现一两次，迁移时逐个看是并入上面的令牌还是新增，新增要先写进本表。

## 字号

单位是 WPF DIP。只用下面这几档：

| 令牌 | 值 | 用在 |
|---|---|---|
| `FontSizeTiny` | 10 | 技术值、小标签、建议保留 |
| `FontSizeSmall` | 11 | 路径、组编号、统计数字 |
| `FontSizeBody` | 12 | 文件名、「选择 / 更改」、当前 Mods 标题 |
| `FontSizeBodyLarge` | 14 | 对话框正文、首页说明 |
| `FontSizeGroupTitle` | 15 | 组标题、导航 |
| `FontSizeSubtitle` | 16 | 首页副标题 |
| `FontSizeSectionTitle` | 18 | 工作区标题 |
| `FontSizeCardTitle` | 22 | 首页功能卡标题 |
| `FontSizeLarge` | 28 | 设置页、感谢名单的页面大标题 |
| `FontSizeDisplay` | 35 | 首页展示标题 |

现在代码里还零星用了 13、17、19、23、26，迁移时就近并到上面的档位。

设置页右侧分类标题共用 `SettingsTitleTextStyle`，字号使用 `FontSizeLarge`，使用随程序提供的 Noto Sans SC 600 字重标题字形（单字面字体，样式里字重写 Normal）。

字体和字重见 [UI 设计风格规范第 5 节](docs/design/UI设计风格规范-v1.md#5-字体与信息层级)，以已有的文字样式为准：`DisplayTextStyle`、`SectionTitleTextStyle`、`BodyTextStyle`、`DataTextStyle`、`FileNameTextStyle`、`BrandTextStyle`。

## 间距

一把尺子，以 4 为步长，另留 2 和 6 给特别紧凑的地方：

| 令牌 | 值 | 典型用法 |
|---|---|---|
| `Space2XS` | 2 | 文字和紧贴它的小标记 |
| `SpaceXS` | 4 | 行与行的上下间隙 |
| `Space6` | 6 | 小按钮、标签的内边距 |
| `SpaceS` | 8 | 图标和文字、按钮之间 |
| `SpaceM` | 12 | 卡片内的段落之间 |
| `SpaceL` | 16 | 卡片内边距 |
| `SpaceXL` | 20 | 区块之间 |
| `Space2XL` | 24 | 页面里大区块之间 |
| `Space3XL` | 28 | 页面左右边距、缩进一级 |

现在代码里的 Margin / Padding 用了二十多种数字（用得最多的是 8、4、10、12、20、6、18、28、26）。**现有页面的间距大多是 用户逐个看过、调过的，不能为了凑尺子自动改。** 这把尺子只约束新写的界面；老页面的间距要改，先列出位置和建议值给 用户过一遍，她点头的才改，改的 PR 附前后截图。

警告弹窗局部资源 `WarningDialogBodyMinWidth` 为 300 DIP，`WarningDialogIconSize` 为 32 DIP，`WarningDialogIconGap` 为 8 DIP。正文和次级文字分别使用 `WarningDialogBodyFontSize`（14 DIP）和 `WarningDialogSecondaryFontSize`（12 DIP）。

文件操作结果弹窗用 `FileActionWarningWidth`（526 DIP）、`FileActionWarningSingleHeight`（172 DIP）和 `FileActionWarningBatchHeight`（276 DIP）。`FileActionWarningFirstRowInset` 和 `FileActionWarningRowInset` 为右侧留 8 DIP，后续条目额外在上方留 12 DIP。`FileActionWarningReasonGap` 为路径与原因之间的 2 DIP。

常规设置的「扫描性能」卡片沿用 `SettingsGroup`，缓存行使用 `SettingsButton` 和上下留白对应 `SpaceL` 的 `SettingsGroupRowInset`。`SettingsGroupDivider` 共用于游戏文件夹和扫描性能卡片，颜色为 `#ECE9E5`，高 1 DIP。

「AI 排查」页的内容区最大宽度为 `AiContentMaxWidth`（796 DIP），页边距为 `AiContentInset`（36,26,36,12），标题下留白为 `AiTitleGap`（14 DIP）。流程图直接画在页面白底上，不加外框。三幅图按中间高、两侧低的弧线排列，线条和图中文字使用 `MutedBrush`（`#706C67`），在 1100 × 256 的画布中等比缩放。

步骤行与操作行上下留白分别为 `AiStepInset`（10 DIP）和 `AiActionInset`（8 DIP）。提示词用 `FontSizeBodyLarge`、`AiPromptLineHeight`（19 DIP）和 `AiPromptPadding`（横向 14、纵向 10 DIP），下方留白为 `AiPromptGap`（10 DIP）。复制按钮使用 `PrimaryButtonStyle` 和 `AiCopyPadding`（横向 12、纵向 8 DIP），宽度随内容变化，反馈右侧留白为 `AiFeedbackGap`（12 DIP）。

「游戏本体」沿用 `SettingsGroup`、`SettingsGroupRowInset`、`SettingsGroupDivider`、`SettingsPath` 和 `SettingsButton`。`SettingsGroupHeadingGap` 为标题下方 15 DIP，`SettingsRowActionGap` 为操作之间 8 DIP。Sims 4 安装目录路径使用 `GameInstallPathMaxWidth`（232 DIP）限制显示宽度。快照状态沿用扫描并发的 info 图标和热区。开关使用 `GameInfoSwitchWidth`（36 DIP）、`GameInfoSwitchHeight`（20 DIP）、`GameInfoSwitchThumbSize`（14 DIP）、`GameInfoSwitchInset`（3 DIP）、`GameInfoSwitchRadius`（10 DIP）和 `GameInfoSwitchFocusStroke`（1 DIP），打开用 `AccentBrush`，关闭用 `SurfaceSunkenBrush` 与 `BorderBrush`，获得焦点不显示黑边。

基础排查使用 `ConflictResultsListPadding`（左 20、上 6、右 8、下 12 DIP）。健康性检查使用 `HealthResultsListPadding`（左 20、上 6、下 8 DIP），右侧为滚动条保留 12 DIP。卡片标题、组号、计数和圆点使用 `ConflictCardHeaderMargin`、`ConflictCardTitleMargin`、`ConflictCardGroupLabelMargin`、`ConflictCardCountMargin` 和 `ConflictCardDotStyle`。卡尾使用 `ConflictCardDividerStyle`，展开的文件区使用 `ConflictFileSurfaceStyle` 和 `SurfaceSunkenBrush`。

健康板块标题用 `HealthSectionTitleMargin`（上 12、下 8），段间虚线用 `HealthSectionDividerStyle`、`DividerBrush` 和 `HealthSectionDividerMargin`（上 20、下 8）。文件行直接使用共用 `CheckFileRow`，保留基础排查的底色、悬停、等线 14 字体及靠上排列的三个图标。文件名旁的小提示通过 `AnnotationForeground` 使用评级圆点同色系的深色文字，路径颜色保持不变。健康页的 `AnnotationMargin` 使用 `CheckThickness12_0_0_0`，其他页面沿用 `CheckThickness10_0_0_0`。文件名与 Tray 条目名共用 `CheckFileNameTextStyle`。

未分析文件的原因行共用 `ConflictProblemHeaderMargin`、`ConflictProblemGroupLabelStyle` 和 `ConflictProblemReasonStyle`。下方文件区使用 `ConflictProblemFilePadding`。

`ClearCacheButtonStyle` 沿用设置按钮的底色、文字色、`RadiusM` 和悬停色 `SettingsButtonHoverBrush`（`#ECEAE7`）。进度和成功图标使用 `CacheClearIconSize`（12 DIP），与文字的间距使用 `CacheClearIconGap`（4 DIP）。成功勾号使用 `CacheClearCheckBrush`（`#39734F`）。

「检查更新」沿用设置按钮和清除缓存的图标令牌。失败提示使用 `UpdateFailureToastInset`（左右 16、上 32 DIP）和 `UpdateFailureToastPadding`（横向 12、纵向 8 DIP）。关于页更新弹窗使用 `AboutUpdatePopupGap`（距按钮 6 DIP）、`AboutUpdatePopupPadding`（横向 18、纵向 14 DIP）、`AboutUpdatePopupVersionMargin`（上 8、下 16 DIP）、`AboutUpdatePopupRowMargin`（下 8 DIP）、`AboutUpdatePopupBorderThickness`（1 DIP）、`AboutUpdatePopupMaxWidth`（320 DIP）和 `AboutUpdatePopupProgressHeight`（4 DIP）。

## 圆角

| 令牌 | 值 | 用在 |
|---|---|---|
| `RadiusS` | 2 | 小标签、细条 |
| `RadiusM` | 4 | 按钮、输入框，默认用这个 |
| `RadiusL` | 6 | 卡片、对话框 |
| `RadiusPill` | 24 | 胶囊形按钮、圆点外框 |

代码里的 3 并入 4。

## 扫描并发说明图标

设置页局部资源：`ScanConcurrencyInfoSize` = 11（矢量图标），`ScanConcurrencyInfoTargetSize` = 24（键盘和鼠标宿主），`ScanConcurrencyInfoGap` = 左侧 2。颜色使用 `MutedBrush`，图标上沿与标题文字对齐。

「外部禁用」标签用 `AccentSoftBrush` 浅紫底、`AccentBrush` 文字和 `RadiusS`。`ExternalDisabledLabelSize` 为 11，`ExternalDisabledLabelGap` 为左侧 6，`ExternalDisabledLabelPadding` 为左右各 6。

## 结果搜索

- `ResultPathSearch` 收起宽 30 DIP。展开时重复检测高 30、宽 164–260 DIP，冲突检测高 24、宽 144–236 DIP。两端圆角为高度的一半，右侧间距分别为 8 和 4 DIP。
- `SearchIconSize` 为 16 DIP，`SearchIconOffset` 向右、向下各 1 DIP，`SearchClearTarget` 为 24 DIP。放大镜列宽 30 DIP（冲突页 28）。`SearchInputFontSize` 为 12 DIP。输入及清空按钮间距见控件的 `SearchInputMargin`、`SearchClearMargin`，紧凑时右侧输入留白从 4 改为 2 DIP，清空按钮不留上下边距。
- `SearchShadow` 模糊半径 6 DIP、向下偏移 1 DIP、不透明度 0.13。结果计数使用 `SearchResultCountStyle`，字体 11 DIP，`SearchResultCountHeight` 固定为 16 DIP。搜索框展开时，计数行沿用列表缩进，与首组相隔 6 DIP。搜索框收起时取消计数行占位。零组时外边距为左 20、上 5、右 8、下 0 DIP。
- `SearchFileNameHighlightBrush` 为 `#FFE550`，`SearchPathHighlightBrush` 为 `#FFEA85`，路径高亮仅填原行高的 23%–92% 区间。

## 组件

「删除与忽略」标题提示用 `ManagementFeedbackInset`（左 24、右 12 DIP）。骨架条按文件行实际列宽排列，文件名、路径分别占首列约六成、九成。条高 `ManagementSkeletonHeight` 为 8 DIP，两行间隔 `ManagementSkeletonGap` 为 9 DIP。使用 `ComboBoxActiveFillBrush` 和 `RadiusM`，扫光经过时保留底色。

现有的样式就是我们的组件库，都在 `App.xaml`。新页面先找这里有没有，没有再加，加了要写进这张表。

| 组件 | 样式 | 用在 |
|---|---|---|
| 卡片 | `CardStyle` | 首页功能卡、结果组 |
| 主按钮 | `PrimaryButtonStyle` | 每个页面最主要的那一个操作 |
| 次按钮 | `SecondaryButtonStyle` | 其余操作 |
| Ghost 按钮 | `GhostButtonStyle` | 不抢眼的操作 |
| 顶部返回 / 导航 | `HeaderBackButtonStyle`、`HeaderNavButtonStyle`（当前页设 `Tag="True"`） | 顶栏 |
| 纯图标按钮 | `BareIconButtonStyle` | 展开收起、复制等小图标 |
| 无框折叠 | `PlainExpanderStyle` | 结果组展开 |
| 滚动条 | `ResultVerticalScrollBarStyle`、`PageVerticalScrollBarStyle` | 结果区、整页 |

还没有、但页面里已经各自写了一份的，迁移时补成样式：

- 状态圆点 + 标签（冲突页筛选、组标题）
- 轻量路径操作（「选择 / 更改」）
- 文件操作确认窗（`MultiFileConfirmationWindow` 的按钮区）

## 迁移

把写死的值换成令牌，**不改布局、不改交互**。建议顺序：

1. 新建 `src/Sims4ModSieve.Desktop/Themes/Tokens.xaml`（颜色、字号、间距、圆角）和 `Themes/Controls.xaml`（组件样式），`App.xaml` 合并这两个文件，原有 `x:Key` 不变。
2. 颜色：按上表替换，值不变的直接换；并入近似值的会有细微色差，附截图。
3. 字号、圆角：按档位替换。
4. 间距：不在迁移范围里。见「间距」一节，要改先给用户过一遍。

迁移完后，页面 XAML 里不应再出现 `#` 开头的色值。

健康性检查整页使用 `HealthPageMargin`（28,18,28,28）、`HealthToolbarMargin`（下 16）、`HealthItemGap`（左 8）、`HealthPopupPadding`（12）、`HealthChoiceMargin`（上下 4）、`HealthBorderThickness`（1）、`HealthZeroInset`（0）、`HealthToolbarPathWidth`（216）、`HealthIconSize`（16）和 `HealthIconStroke`（1.3）。范围小窗采用白底（`SurfaceBrush`）标准标题栏弹窗，固定项 Mods / Tray 沿用基础排查当前 Mods 块的浅暖灰无框圆角块（`CheckBrushEAE7E2`、`CheckCornerRadius4`），新添加的其他文件夹直接排布在白底上，路径使用 `MutedBrush`；尺寸使用 `HealthScopeWidth`（660）、`HealthScopeHeight`（500）、`HealthScopePadding`（16）、`HealthScopeRowMargin`（下 12，用于标题下边距）、`HealthScopeItemPadding`（12,9）、`HealthScopeFixedItemMargin`（下 6）、`HealthScopeCustomItemPadding`（2,7）、`HealthScopeCustomItemMargin`（上 2）、`HealthScopeCheckMargin`（右 10）、`HealthScopeInfoMargin`（右 10）、`HealthScopePathMargin`（上 2）、`HealthScopeFooterMargin`（上 12）、`HealthScopeActionMinWidth`（72）、`HealthScopeActionPadding`（16,7）、`HealthScopeActionGap`（右 8），及 `HealthScopeCardStyle`、`HealthScopeAddButtonStyle`、`HealthScopeSecondaryActionStyle`、`HealthScopePrimaryActionStyle`、`HealthScopeChangeButtonStyle`、`HealthScopeRemoveButtonStyle`。结果和文件菜单样式由 App 共享；原样式颜色提为 `ConflictSelectionBorderBrush`（#8F8982）、`ConflictSelectionPartialBrush`（#8B847C）、`FileMenuHoverBrush`（#EEEAE4）、`FileMenuDividerBrush`（#E9E5DF），阴影色用 `FileMenuShadowColor`（#2B2927），保持基础排查原外观。

健康检查扫描时，进度条本身位于结果区正中心。状态和计数在进度条上方同一行居中，底部间距用 `HealthProgressStatusInset`（16 DIP），取消文字按钮在进度条下方居中。进度条高度 `HealthProgressHeight` 为 7 DIP，宽度 `HealthProgressWidth` 为 320 DIP。

健康页白底侧栏使用 `HealthSidebarColumn`（56 DIP），右侧用 `HealthSidebarDividerThickness`（1 DIP）和 `BorderBrush` 分隔。侧栏顶部用 `HealthSidebarPadding`（9 DIP）对齐首个板块标题，底部放置与 `HealthSelectionBarHeight`（38 DIP）同高居中的基础排查同款「一键展开／收起」纯图标按钮（`BareIconButtonStyle`，宽 `HealthBulkToggleWidth` 26 DIP、高 `CheckSize24` 24 DIP，图标 `Viewbox` 24×`HealthBulkToggleIconHeight` 20 DIP，描边 `HealthBulkToggleStroke` 1.35 DIP，使用 `CheckExpandAllIcon` 与 `CheckCollapseAllIcon`）。多选复用 `ConflictMultiSelectToggleStyle`，使用 `HealthMultiSelectPadding`（0,3），放置在结果大卡底部操作栏左下角。健康页底栏使用 `HealthSelectionBarStyle`、`HealthSelectionBarHeight`（固定 38 DIP，普通与多选模式不变高）、`HealthSelectionBarPadding`（左 20、上下 5、右 17 DIP）、`HealthSelectionActionHeight`（26 DIP）和 `HealthSelectionActionPadding`（14,3）；基础排查底栏保留原默认样式。健康页筛选弹层设置 `ExpandRight="True"` 向右下展开，选项列宽使用 `HealthFilterMinColumnWidth`（72 DIP）和 `HealthFilterChoiceMargin`（0,4,14,4）。健康页组头的展开箭头用 `HealthGroupChevronInset`（左 4 DIP）调整图形位置，点击区域沿用共用样式。文件行的复选框间距由 `CheckFileRow` 提供。「重新检查」按钮的底色距卡片右边缘 2 DIP。

## 检查页共用组件

基础排查与健康性检查共用 `Themes/CheckResults.xaml` 中的 `CheckFileRow`（文件行）、`CheckGroupHeader`（组头）、`CheckScopeCard`（检查范围卡）、`CheckSelectionBar`（多选底栏）和 `CheckFilterPopup`／`CheckFilterSurfaceStyle`（筛选弹层）。页面只提供内容、命令和事件，基础排查的原始布局值保持不变。

抽取时保留的间距、尺寸和颜色令牌：

| 令牌 | 值 |
|---|---|
| `CheckThickness0_0_11_0` | `0,0,11,0` |
| `CheckThickness0_0_10_0` | `0,0,10,0` |
| `CheckThickness8_1_0_0` | `8,1,0,0` |
| `CheckThickness10_3_0_0` | `10,3,0,0` |
| `CheckThickness8_0_0_0` | `8,0,0,0` |
| `CheckThickness18_0_0_0` | `18,0,0,0` |
| `CheckThickness0` | `0` |
| `CheckThickness20_0_0_12` | `20,0,0,12` |
| `CheckThickness5_1` | `5,1` |
| `CheckThickness12_10_10_10` | `12,10,10,10` |
| `CheckThickness12_4_10_10` | `12,4,10,10` |
| `CheckSize14` | `14` |
| `CheckSize10` | `10` |
| `CheckSize11` | `11` |
| `CheckSize16` | `16` |
| `CheckSize1_2` | `1.2` |
| `CheckCornerRadius2` | `2` |
| `CheckBrush8B769F` | `#8B769F` |
| `CheckBrushA892C5` | `#A892C5` |
| `CheckBrushDED8D0` | `#DED8D0` |
| `CheckBrushE4DFD7` | `#E4DFD7` |
| `CheckBrushE5E0D9` | `#E5E0D9` |
| `CheckBrushE8E4DE` | `#E8E4DE` |
| `CheckBrushEEE9F3` | `#EEE9F3` |
| `CheckThickness0_0_8_0` | `0,0,8,0` |
| `CheckSize24` | `24` |
| `CheckThickness0_16_0_12` | `0,16,0,12` |
| `CheckThickness0_0_0_10` | `0,0,0,10` |
| `CheckThickness0_3_10_0` | `0,3,10,0` |
| `CheckThickness18` | `18` |
| `CheckThickness12_7` | `12,7` |
| `CheckThickness12` | `12` |
| `CheckThickness6_2` | `6,2` |
| `CheckThickness8_2` | `8,2` |
| `CheckSize18` | `18` |
| `CheckSize12` | `12` |
| `CheckCornerRadius4` | `4` |
| `CheckBrush9A6A32` | `#9A6A32` |
| `CheckBrushEAE7E2` | `#EAE7E2` |
| `CheckThickness12_0_0_0` | `12,0,0,0` |
| `CheckThickness20_10_20_10` | `20,10,20,10` |
| `CheckThickness16_8` | `16,8` |
| `CheckThickness0_1_0_0` | `0,1,0,0` |
| `CheckSize32` | `32` |
| `CheckSize48` | `48` |
| `CheckSize54` | `54` |
| `CheckThickness12_10_16_10` | `12,10,16,10` |
| `CheckThickness1` | `1` |
| `CheckColumn14` | `14` |
| `CheckColumn10` | `10` |
| `CheckColumn11` | `11` |
| `CheckColumn16` | `16` |
| `CheckColumn1_2` | `1.2` |
| `CheckColumn24` | `24` |
| `CheckColumn18` | `18` |
| `CheckColumn12` | `12` |
| `CheckColumn32` | `32` |
| `CheckColumn48` | `48` |
| `CheckColumn54` | `54` |

`CheckNoticeInset`（47,6,0,6）使说明与组标题对齐，`CheckFilterColumn`（72）与 `CheckFilterSeparatorMargin`（0,8,0,4）沿用基础排查筛选间距。`CheckSelectionTextStyle` 沿用基础排查小号灰字和 `CheckThickness10_0_0_0`（10,0,0,0）。

Tray 条目使用 `ConflictFileSurfaceStyle` 的外边距，与组下的文件行共用左边界，行内沿用检查组的箭头、标题间距和文件名样式。`HealthTrayTypeIconTemplate` 使用 `CheckSize16`、`CheckSize1_2` 和 `MutedBrush`，房间图标的地面用 `SurfaceSunkenBrush`。`HealthTrayTypeLabelStyle` 用 `CheckBrushEAE7E2` 浅灰底、`CheckCornerRadius2` 和 `CheckThickness5_1`，文字用 `CheckSize10` 和 `MutedBrush`。缺件行的浅灰底色用 `HealthTrayReferenceRowMargin`（46,0,0,2），左边缘距展开箭头的点击区右沿 2 DIP。`CheckThickness12_10_10_10` 使缺件文字与文件名对齐。地块说明沿用文件行缩进，底色用 `SurfaceBrush`。复制编号沿用健康页文字链接样式及 `AccentLightBrush`。

健康页顶栏与大卡共用 `HealthSidebarColumn`（56 DIP），标题使用 `HealthTitleInset`（左 13 DIP）。路径、「更改」与「重新检查」成组靠右，`HealthPathInset`（右 12 DIP）和 `HealthRescanInset`（左 12 DIP）控制组内间距，`HealthRescanPadding` 为左右 16、上下 10 DIP，`HealthStartInset` 为 0,16,0,0。路径用 `TailPathText` 的共用主题模板，标签用 `CheckToolbarPathLabelStyle`。范围弹窗使用白底标准标题栏弹窗与 `CheckScopeCard` 的 `HealthScopeCardStyle`，内容区顶部固定展示「检查范围」标题（`FontSizeSectionTitle`），列表启用 `VirtualizingPanel.ScrollUnit="Pixel"` 按像素滚动；固定项 Mods 与 Tray 以 `CheckBrushEAE7E2` 浅暖灰圆角块贴靠顶部（仅提供「更改」，不显示勾选框与移除按钮），新添加的其他文件夹直接显示在白底上，名称取目录最后一层并保留勾选框、更改与移除按钮，下方留出空白，左下角提供「＋ 添加」，右下角提供「取消」「确定」；基础排查保持原默认 `CheckScopeCard` 样式且不显示逐行更改按钮。空文件夹单行使用 `HealthEmptyDirSurfacePadding`（12,6,10,6）；一行式状态说明动作与 Tray「去设置」链接分别使用 `HealthStatusActionStyle` 与 `HealthInlineLinkStyle`。`CheckFileRow` 在 `Metadata` 为空时折叠该行占位，避免无元数据文件行之间出现额外空白。

板块侧栏使用 `CheckSectionNavigationButtonStyle` 和 `CheckNavigationTargetSize`（40 DIP）、`CheckNavigationGap`（上下 4 DIP）；图标外层用 `CheckNavigationIconBoxStyle`（`Viewbox`，尺寸 `CheckNavigationIconSize` = 20 DIP）等比放大内部 `CheckLineIconStyle`（16 DIP、1.2 DIP 描边）。选中为 `AccentSoftBrush` 底与 `AccentBrush` 图形，无问题板块保留并置灰。

冲突总览已开放卡片的入口统一由共享的 `ConflictOverviewActionStyle`（位于 `Themes/CheckResults.xaml`）固定文案为「进入排查 →」，并配合 `ConflictOverviewActionInset`（-9,0,0,0）抵消按钮左内边距，使入口文字与各自卡片标题对齐。

共用文字动作保留 `CheckEntranceActionPadding`（9,5），文件名关系按钮保留 `CheckFileNameTargetInset`（-10,-5,0,-5）；原始值不变。冲突总览入口文字使用 `AccentHoverBrush`，保留既有色值。

文件行的勾选热区和忙碌锁分开传入：`IsSelectable` 控制文件类型是否可选，`IsSelectionEnabled` 沿用各页现有编辑锁；基础排查的不可选文件仍显示禁用的复选框，健康页排除的目标不显示复选框。
