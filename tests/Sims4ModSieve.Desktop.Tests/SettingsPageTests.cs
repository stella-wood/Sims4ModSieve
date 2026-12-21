using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Data.Sqlite;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Sims4ModSieve.Caching;
using Sims4ModSieve.Core.Duplicates;
using Sims4ModSieve.Core.Packages;
using Sims4ModSieve.Core.Tests.Packages;
using Sims4ModSieve.Desktop.Services;
using Sims4ModSieve.Desktop.ViewModels;
using Sims4ModSieve.Packages;
using ResourceKey = Sims4ModSieve.Core.Packages.ResourceKey;
using static Sims4ModSieve.Desktop.Tests.ConflictPageRenderTests;
using static Sims4ModSieve.Desktop.Tests.SettingsViewModelTests;

namespace Sims4ModSieve.Desktop.Tests;

[TestClass]
public sealed class SettingsPageTests
{
    [TestMethod]
    public Task PackageDepthSupportsTypingAndArrowButtons() => WpfTestHost.RunAsync(async () =>
    {
        using var files = new Scenario();
        var mods = files.Folder("Mods");
        File.WriteAllText(Path.Combine(mods, "Resource.cfg"), "PackedFile */*/*.package");
        files.Store.Save(new(mods, []));
        var model = files.Model(new Picker(files.Folder("OtherMods")));
        var window = new MainWindow(model) { Width = 1180, Height = 780 };
        WpfTestHost.ShowOffScreen(window);
        try
        {
            var detected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            model.PropertyChanged += (_, _) => { if (model.PackageDepth == 2) detected.TrySetResult(); };
            model.OpenSettingsCommand.Execute(null);
            await detected.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await WpfTestHost.LayoutAsync(window);
            var page = Descendants<SettingsPage>(window).Single();
            var input = (TextBox)page.FindName("PackageDepthInput");
            Assert.AreEqual("2", input.Text);
            SaveReview(window, "package-depth.png");
            var up = (Button)page.FindName("IncreasePackageDepth");
            var down = (Button)page.FindName("DecreasePackageDepth");
            foreach (var button in new[] { up, down })
                Assert.IsNotNull(button.InputHitTest(new Point(2, 2)));
            void Press(Key key) => input.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,
                PresentationSource.FromVisual(input), 0, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
            input.SetCurrentValue(TextBox.TextProperty, "-1");
            Press(Key.Enter);
            Assert.AreEqual("2", input.Text);
            input.SetCurrentValue(TextBox.TextProperty, "7");
            Press(Key.Enter);
            await model.PendingSettingChange;
            Assert.AreEqual(7, files.Store.Load()!.PackageDepthOverride);
            Press(Key.Up);
            Press(Key.Down);
            await model.PendingSettingChange;
            Assert.AreEqual("7", input.Text);
            up.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await model.PendingSettingChange;
            Assert.AreEqual("8", input.Text);
            down.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await model.PendingSettingChange;
            Assert.AreEqual(7, files.Model().PackageDepth);
            input.SetCurrentValue(TextBox.TextProperty, "11");
            Press(Key.Enter);
            await model.PendingSettingChange;
            Assert.AreEqual("10", input.Text);
            up.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Press(Key.Up);
            await model.PendingSettingChange;
            Assert.AreEqual(10, files.Model().PackageDepth);
            SaveReview(window, "package-depth-max.png");
            input.SetCurrentValue(TextBox.TextProperty, "0");
            down.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await model.PendingSettingChange;
            Assert.AreEqual(0, files.Store.Load()!.PackageDepthOverride);
            model.ChangeDefaultModsRootCommand.Execute(null);
            await model.PendingSettingChange;
            Assert.IsNull(files.Store.Load()!.PackageDepthOverride);
            Assert.AreEqual(5, model.PackageDepth);
        }
        finally { window.Close(); }
    });

    [TestMethod]
    public Task AiNavigationAndCopyUseTheDisplayedPrompt() => WpfTestHost.RunAsync(async () =>
    {
        using var files = new Scenario();
        string? copied = null;
        const string directory = @"C:\Program Files\Sims 4 Mod Sieve";
        var model = files.Model(support: new SettingsSupportService(files.Root,
            applicationDirectory: directory + Path.DirectorySeparatorChar, copyText: value => copied = value));
        var window = new MainWindow(model) { Width = 1180, Height = 780 };
        WpfTestHost.ShowOffScreen(window);
        try
        {
            model.OpenSettingsCommand.Execute(null);
            await WpfTestHost.LayoutAsync(window);
            var page = Descendants<SettingsPage>(window).Single();
            var nav = (RadioButton)page.FindName("AiSectionButton");
            var items = ((Panel)nav.Parent).Children;
            var index = items.IndexOf(nav);
            Assert.AreEqual("AI 排查", System.Windows.Automation.AutomationProperties.GetName(nav));
            Assert.AreSame(page.FindName("DiagnosticsSectionButton"), items[index - 1]);
            Assert.AreSame(page.FindName("CreditsSectionButton"), items[index + 1]);
            nav.IsChecked = true;
            await WpfTestHost.LayoutAsync(window);
            var prompt = (TextBox)page.FindName("AiPromptText");
            Assert.IsTrue(prompt.IsVisible && prompt.IsReadOnly);
            var content = (StackPanel)page.FindName("AiContent");
            var diagram = (Viewbox)page.FindName("AiStepsDiagram");
            Assert.IsTrue(diagram.IsVisible);
            CollectionAssert.AreEquivalent(new[] { "复制", "Ctrl+V", "确认" },
                Descendants<TextBlock>(diagram).Select(text => text.Text).Distinct().ToArray());
            Assert.IsFalse(Descendants<TextBlock>(content).Any(text =>
                text.Text is "复制提示词" or "发送给 AI 助手" or "AI 查完给出结果"));
            Assert.AreEqual($"""
                我电脑上装了 Sims 4 Mod Sieve（模拟人生 4 的 Mod 排查工具），安装目录是：
                {directory}

                请先阅读这个目录下的 AI-GUIDE.md（读不到就运行目录里的 Sims4ModSieve.Cli.exe guide），按里面的说明帮我排查 Mods。删除、禁用或移动任何文件前，先告诉我要动哪些，等我同意再执行。

                我遇到的问题是：
                """, prompt.Text);
            SaveReview(window, "ai-normal.png");
            window.Width = window.MinWidth;
            await WpfTestHost.LayoutAsync(window);
            SaveReview(window, "ai-narrow.png");
            Assert.IsTrue(diagram.IsVisible);
            var copy = Descendants<Button>(page).Single(button => button.Command == model.CopyAiPromptCommand);
            var open = Descendants<Button>(page).Single(button => button.Command == model.OpenAiFolderCommand);
            foreach (var button in new[] { open, copy })
            {
                Assert.IsTrue(button.IsVisible && button.IsEnabled);
                var center = new Point(button.ActualWidth / 2, button.ActualHeight / 2);
                var hit = page.InputHitTest(button.TranslatePoint(center, page)) as DependencyObject;
                while (hit is not null && !ReferenceEquals(hit, button)) hit = VisualTreeHelper.GetParent(hit);
                Assert.AreSame(button, hit);
            }
            ((IInvokeProvider)new ButtonAutomationPeer(copy).GetPattern(PatternInterface.Invoke)).Invoke();
            await WpfTestHost.LayoutAsync(window);
            Assert.AreEqual(prompt.Text, copied);
            Assert.AreEqual("复制成功", Descendants<TextBlock>(copy).Single().Text);
            Assert.AreEqual(string.Empty, model.AiFeedback);
            SaveReview(window, "ai-copied.png");
            for (var i = 0; i < 100 && model.IsAiPromptCopied; i++) await Task.Delay(25);
            await WpfTestHost.LayoutAsync(window);
            Assert.AreEqual("复制", Descendants<TextBlock>(copy).Single().Text);
        }
        finally { window.Close(); }
    });

    [TestMethod]
    public Task GameIndexCardUpdatesAfterHealthCheckReplacesAnOlderSnapshot() => WpfTestHost.RunAsync(async () =>
    {
        using var files = new Scenario();
        var game = files.Folder("Game");
        var data = files.Folder("Game", "Data");
        File.WriteAllBytes(Path.Combine(data, "base.package"), new DbpfFixtureBuilder().AddResource().Build());
        files.Store.Update(settings => settings with { GameRoot = game, ModsRoot = files.Folder("Mods"), TrayRoot = files.Folder("Tray") });
        var snapshot = new GameResourceIndex(files.Store.DataDirectory);
        await snapshot.RefreshAsync(game, LlamaLogicPackageIndexReader.CreateDefault());
        using (var connection = new SqliteConnection($"Data Source={Path.Combine(files.Store.DataDirectory, "cache", "game-index.sqlite3")};Pooling=False"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "DROP INDEX resource_keys_instance; PRAGMA user_version = 3;";
            command.ExecuteNonQuery();
        }

        var model = files.Model();
        var window = new MainWindow(model);
        WpfTestHost.ShowOffScreen(window);
        try
        {
            model.OpenSettingsCommand.Execute(null);
            await WpfTestHost.LayoutAsync(window);
            var status = (Button)Descendants<SettingsPage>(window).Single().FindName("GameSnapshotInfo");
            StringAssert.Contains((string)status.ToolTip, "快照不完整");
            StringAssert.Contains((string)status.ToolTip, "下次健康检查将复查");

            model.OpenConflictCommand.Execute(null);
            model.OpenConflictSectionCommand.Execute("health");
            await model.StartHealthScanCommand.ExecuteAsync();
            model.OpenSettingsCommand.Execute(null);
            await WpfTestHost.LayoutAsync(window);
            Assert.IsFalse(((string)status.ToolTip).Contains("快照不完整", StringComparison.Ordinal));
        }
        finally { window.Close(); }
    });

    [TestMethod]
    public Task GameIndexCardShowsTheHealthCheckSnapshotWhenReadyAndOffline() => WpfTestHost.RunAsync(async () =>
    {
        using var files = new Scenario();
        var unavailable = Path.Combine(files.Root, "游戏安装路径很长时只显示部分路径", "Unavailable");
        var invalid = files.Folder("Not the game");
        var root = files.Folder("Game");
        var gameData = files.Folder("Game", "Data");
        File.WriteAllBytes(Path.Combine(gameData, "base.package"), new DbpfFixtureBuilder().AddResource().Build());
        var exePath = Path.Combine(files.Folder("Game", "Game", "Bin"), "TS4_x64.exe");
        File.Copy(typeof(SettingsPageTests).Assembly.Location, exePath);
        var version = System.Diagnostics.FileVersionInfo.GetVersionInfo(exePath).FileVersion;
        files.Store.Update(current => current with { GameRoot = unavailable, ModsRoot = files.Folder("Mods"), TrayRoot = files.Folder("Tray") });
        var reader = new WaitingIndexReader();
        var picker = new Picker(null, invalid, root);
        string? defaultRoot = root;
        var openedFolders = new List<string>();
        var support = new SettingsSupportService(files.Root, files.Folder("Documents"), openTarget: openedFolders.Add,
            findDefaultGameFolder: () => defaultRoot);
        var model = files.Model(picker, support: support, gameIndexReader: reader);
        var window = new MainWindow(model) { Width = 1180, Height = 780 };
        WpfTestHost.ShowOffScreen(window);
        try
        {
            Assert.IsFalse(reader.Started.Task.IsCompleted);
            model.OpenSettingsCommand.Execute(null);
            await WpfTestHost.LayoutAsync(window);
            var page = Descendants<SettingsPage>(window).Single();
            var toggle = (ToggleButton)page.FindName("UseGameInfoSwitch");
            var choose = (Button)page.FindName("ChooseGameLocationButton");
            var status = (Button)page.FindName("GameSnapshotInfo");
            var path = (TextBlock)page.FindName("GameInstallPath");
            var open = (Button)page.FindName("OpenGameLocationButton");
            Assert.IsNull(page.FindName("FindModsButton"));
            Assert.IsNull(page.FindName("FindTrayButton"));
            Assert.IsNull(page.FindName("FindGameLocationButton"));
            Assert.IsNull(page.FindName("GameFolderCandidate"));
            var visibleTexts = Descendants<TextBlock>(page).Where(text => text.IsVisible).Select(text => text.Text).ToArray();
            CollectionAssert.Contains(visibleTexts, "Sims 4 安装目录");
            CollectionAssert.DoesNotContain(visibleTexts, "游戏安装位置");
            CollectionAssert.DoesNotContain(visibleTexts, "各检测共用的默认位置");
            CollectionAssert.DoesNotContain(visibleTexts, "用于检查Tray缺少的 CC 或资料片");
            Assert.AreEqual(true, toggle.IsChecked);
            Assert.AreEqual("使用游戏本体信息", new ToggleButtonAutomationPeer(toggle).GetName());
            Assert.AreEqual(TextTrimming.CharacterEllipsis, path.TextTrimming);
            Assert.AreEqual(unavailable, path.ToolTip);
            Assert.AreEqual(GameIndexStatus.NoInformation, status.ToolTip);
            Assert.IsFalse(reader.Started.Task.IsCompleted);

            AssertHitRectangle(toggle);
            AssertHitRectangle(choose);
            AssertHitRectangle(status);
            AssertHitRectangle(open);
            Assert.IsNull(page.FindName("ReadGameIndexButton"));
            status.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.IsNull(page.FindName("GameSnapshotPopup"));
            Assert.IsFalse(reader.Started.Task.IsCompleted);
            SaveReview(window, "game-index-folders.png");
            await ((Sims4ModSieve.Desktop.Infrastructure.AsyncRelayCommand)choose.Command).ExecuteAsync();
            Assert.AreEqual(unavailable, files.Store.Load()!.GameRoot);
            await ((Sims4ModSieve.Desktop.Infrastructure.AsyncRelayCommand)choose.Command).ExecuteAsync();
            Assert.AreEqual(unavailable, files.Store.Load()!.GameRoot);
            StringAssert.Contains(model.GameIndexFeedback, "Data");
            await ((Sims4ModSieve.Desktop.Infrastructure.AsyncRelayCommand)choose.Command).ExecuteAsync();
            Assert.AreEqual(root, files.Store.Load()!.GameRoot);
            Assert.AreEqual(root, path.ToolTip);
            Assert.IsFalse(reader.Started.Task.IsCompleted);

            open.Command.Execute(null);
            CollectionAssert.AreEqual(new[] { root }, openedFolders.ToArray());

            model.OpenConflictCommand.Execute(null);
            model.OpenConflictSectionCommand.Execute("health");
            var reading = model.StartHealthScanCommand.ExecuteAsync();
            await reader.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await WpfTestHost.LayoutAsync(window);
            Assert.IsTrue(Descendants<TextBlock>(window).Any(text => text.IsVisible && text.Text == "第一次读取游戏本体信息，请耐心等待…"));
            Assert.IsTrue(model.CancelHealthScanCommand.CanExecute(null));
            Assert.IsFalse(model.CanEditGameIndexSettings);
            SaveReview(window, "game-index-reading.png");
            reader.Release.TrySetResult();
            await reading;
            model.OpenSettingsCommand.Execute(null);
            await WpfTestHost.LayoutAsync(window);
            StringAssert.Contains((string)status.ToolTip, $"版本 {version} · 读取于 ");
            SaveReview(window, "game-index-ready.png");

            Directory.Move(root, Path.Combine(files.Root, "Offline"));
            model.OpenConflictCommand.Execute(null);
            model.OpenConflictSectionCommand.Execute("health");
            await model.StartHealthScanCommand.ExecuteAsync();
            model.OpenSettingsCommand.Execute(null);
            await WpfTestHost.LayoutAsync(window);
            StringAssert.Contains((string)status.ToolTip, $"用的是上次读取的游戏本体信息（版本 {version}）");
            Assert.AreEqual(string.Empty, model.GameIndexFeedback);
            Assert.AreEqual(1, reader.ReadCount);
            SaveReview(window, "game-index-offline.png");

            var provider = (IToggleProvider)new ToggleButtonAutomationPeer(toggle).GetPattern(PatternInterface.Toggle)!;
            provider.Toggle();
            await model.PendingSettingChange;
            await WpfTestHost.LayoutAsync(window);
            Assert.IsFalse(files.Store.Load()!.UseGameBaseInfo);
            Assert.AreEqual(GameIndexStatus.NoInformation, status.ToolTip);
            provider.Toggle();
            await model.PendingSettingChange;
            await WpfTestHost.LayoutAsync(window);
            Assert.IsTrue(files.Store.Load()!.UseGameBaseInfo);
            StringAssert.Contains((string)status.ToolTip, "上次读取");
        }
        finally
        {
            reader.Release.TrySetResult();
            window.Close();
        }
    });

    [TestMethod]
    public Task ClosingDuringGameIndexRebuildCancelsAndRetainsThePreviousSnapshot() => WpfTestHost.RunAsync(async () =>
    {
        using var files = new Scenario();
        var root = files.Folder("Game");
        var package = Path.Combine(files.Folder("Game", "Data"), "game.package");
        var before = new ResourceKey(1, 0, 1);
        var replacement = new ResourceKey(2, 0, 2);
        File.WriteAllBytes(package, new DbpfFixtureBuilder().AddResource(type: before.Type, instanceLo: (uint)before.Instance).Build());
        files.Store.Update(current => current with { GameRoot = root, ModsRoot = files.Folder("Mods"), TrayRoot = files.Folder("Tray") });
        var index = new GameResourceIndex(files.Store.DataDirectory);
        var original = await index.RefreshAsync(root, LlamaLogicPackageIndexReader.CreateDefault());
        File.Copy(typeof(SettingsPageTests).Assembly.Location, Path.Combine(files.Folder("Game", "Game", "Bin"), "TS4_x64.exe"));
        File.WriteAllBytes(package, new DbpfFixtureBuilder().AddResource(type: replacement.Type, instanceLo: (uint)replacement.Instance)
            .AddResource(type: replacement.Type, instanceLo: 3).Build());

        var reader = new WaitingIndexReader();
        var model = files.Model(gameIndexReader: reader);
        var window = new MainWindow(model);
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        window.Closed += (_, _) => closed.TrySetResult();
        WpfTestHost.ShowOffScreen(window);
        try
        {
            model.OpenConflictCommand.Execute(null);
            model.OpenConflictSectionCommand.Execute("health");
            var reading = model.StartHealthScanCommand.ExecuteAsync();
            await reader.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
            window.Close();
            await reading;
            await closed.Task.WaitAsync(TimeSpan.FromSeconds(10));
            var matches = index.FindPresent([before, replacement]);
            Assert.IsNotNull(matches);
            Assert.AreEqual(original.Snapshot, matches.Snapshot);
            Assert.IsTrue(matches.PresentKeys.SetEquals([before]));
        }
        finally
        {
            reader.Release.TrySetResult();
            if (!closed.Task.IsCompleted) window.Close();
        }
    });

    [TestMethod]
    public Task CachePageDisablesClearDuringScanAndRefreshesSizeOnlyAfterConfirmation() => WpfTestHost.RunAsync(async () =>
    {
        using var files = new Scenario();
        var mods = files.Folder("Mods");
        using (var seed = new SqliteSha256Cache(SqliteSha256Cache.DatabasePath(files.Root)).BeginScan())
        {
            for (var i = 0; i < 256; i++)
                Assert.IsTrue(seed.Stage(Path.Combine(mods, $"{i}.package"), new(1, DateTime.UnixEpoch), new('A', 64)));
            Assert.IsTrue(seed.Commit());
        }
        var waiting = new WaitingRun();
        var model = files.Model(run: waiting, dialogs: new FileActionDialogService(), scanCacheDirectory: files.Root);
        var window = new MainWindow(model) { Width = 1180, Height = 780 };
        WpfTestHost.ShowOffScreen(window);
        try
        {
            model.OpenSettingsCommand.Execute(null);
            var page = Descendants<SettingsPage>(window).Single();
            await WpfTestHost.LayoutAsync(window);
            var clear = (Button)page.FindName("ClearCacheButton");
            var size = (TextBlock)page.FindName("CacheSizeText");
            var performance = (Border)page.FindName("ScanPerformanceGroup");
            Assert.IsTrue(model.IsFoldersSettings);
            Assert.IsFalse(Descendants<RadioButton>(page).Any(category => new RadioButtonAutomationPeer(category).GetName() == "缓存"));
            CollectionAssert.Contains(Descendants<Button>(performance).ToArray(), clear);
            Assert.IsFalse(Descendants<TextBlock>(performance).Any(text => text.Text.Contains("下次扫描会慢")));
            Assert.IsTrue(clear.IsVisible && clear.IsEnabled);
            AssertHitRectangle(clear);
            var before = size.Text;
            Assert.AreEqual(CurrentCacheLabel(), before);
            SaveReview(window, "cache-settings.png");

            model.Sources.Add(new(mods));
            var scan = model.StartScanCommand.ExecuteAsync();
            await waiting.Started.Task;
            Assert.IsFalse(clear.IsEnabled);
            model.CancelScanCommand.Execute(null);
            await scan;
            Assert.IsTrue(clear.IsEnabled);

            await RespondToClearAsync("CancelButton");
            Assert.AreEqual(before, size.Text);
            Assert.AreEqual(string.Empty, model.CacheFeedback);
            Assert.AreEqual("清除缓存", new ButtonAutomationPeer(clear).GetName());
            var succeeded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            model.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(model.CacheClearStatus) && model.CacheClearStatus == CacheClearState.Cleared)
                    succeeded.TrySetResult();
            };
            var clearing = RespondToClearAsync("ConfirmButton");
            Assert.AreEqual(CacheClearState.Clearing, model.CacheClearStatus, model.CacheFeedback);
            await WpfTestHost.LayoutAsync(window);
            Assert.AreEqual("正在清除缓存", new ButtonAutomationPeer(clear).GetName());
            Assert.IsFalse(clear.IsEnabled);
            var spinner = (UIElement)clear.Template.FindName("ClearSpinner", clear);
            Assert.IsTrue(spinner.IsVisible);
            Assert.AreEqual(SystemParameters.ClientAreaAnimation, ((RotateTransform)spinner.RenderTransform).HasAnimatedProperties);
            SaveReview(window, "cache-settings-clearing.png");

            await succeeded.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await WpfTestHost.LayoutAsync(window);
            Assert.AreNotEqual(before, size.Text);
            Assert.AreEqual(CurrentCacheLabel(), size.Text);
            Assert.AreEqual(string.Empty, model.CacheFeedback);
            Assert.AreEqual("缓存已清除", new ButtonAutomationPeer(clear).GetName());
            Assert.IsTrue(Descendants<TextBlock>(clear).Any(text => text.IsVisible && text.Text == "缓存已清除"));
            Assert.IsFalse(clear.IsEnabled);
            Assert.IsFalse(model.IsBusy);
            Assert.IsFalse(spinner.IsVisible);
            await Task.Delay(TimeSpan.FromMilliseconds(170));
            Assert.AreEqual(CacheClearState.Cleared, model.CacheClearStatus);
            SaveReview(window, "cache-settings-cleared.png");

            await clearing;
            Assert.AreEqual("清除缓存", new ButtonAutomationPeer(clear).GetName());
            Assert.IsTrue(clear.IsEnabled);

            string CurrentCacheLabel() =>
                $"缓存（{DuplicateGroupViewModel.FormatBytes(SqliteSha256Cache.GetSize(files.Root)!.Value).Replace(" ", string.Empty)}）";

            async Task RespondToClearAsync(string buttonName)
            {
                var response = window.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
                {
                    var dialog = Application.Current.Windows.OfType<MultiFileConfirmationWindow>().Single();
                    ((Button)dialog.FindName(buttonName)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }));
                await model.ClearCacheCommand.ExecuteAsync();
                await response;
                await WpfTestHost.LayoutAsync(window);
            }
        }
        finally
        {
            model.CancelScanCommand.Execute(null);
            window.Close();
        }
    });

    [TestMethod]
    public Task ScanConcurrencyInfoHasAccessibleKeyboardTooltipAndNoDescriptionLine() => WpfTestHost.RunAsync(async () =>
    {
        using var files = new Scenario();
        var model = files.Model();
        var window = new MainWindow(model) { Width = 1180, Height = 780 };
        WpfTestHost.ShowOffScreen(window);
        try
        {
            model.OpenSettingsCommand.Execute(null);
            await WpfTestHost.LayoutAsync(window);
            var page = Descendants<SettingsPage>(window).Single();
            var label = (TextBlock)page.FindName("HashConcurrencyLabel");
            var info = (Button)page.FindName("ScanConcurrencyInfo");
            var picker = (ComboBox)page.FindName("HashConcurrencyPicker");
            Assert.AreEqual("扫描并发", label.Text);
            Assert.IsFalse(Descendants<TextBlock>(page).Any(text => Equals(text.Text, info.ToolTip)));
            Assert.AreEqual("扫描并发说明", new ButtonAutomationPeer(info).GetName());
            Assert.AreEqual("固态硬盘默认4（package 索引和资源比较最高 8），机械硬盘默认1，未知默认2", info.ToolTip);
            Assert.AreEqual(true, ToolTipService.GetShowsToolTipOnKeyboardFocus(info));
            Assert.IsTrue(info.Focusable && KeyboardNavigation.GetIsTabStop(info));
            info.BringIntoView();
            await WpfTestHost.LayoutAsync(window);
            AssertHitRectangle(info);
            WpfTestHost.PlaceOnScreen(window);
            Assert.IsTrue(picker.Focus());
            Assert.IsTrue(picker.MoveFocus(new TraversalRequest(FocusNavigationDirection.Previous)));
            Assert.IsTrue(info.IsKeyboardFocused, "下拉框前一个键盘焦点应为说明图标");
            SaveReview(window, "scan-concurrency-info.png");
        }
        finally { window.Close(); }
    });

    [TestMethod]
    public Task ClosingWaitsForBackgroundSaveAndPreservesConcurrentChanges() => WpfTestHost.RunAsync(async () =>
    {
        using var files = new Scenario();
        var tray = files.Folder("Tray");
        var model = files.Model();
        var window = new MainWindow(model);
        WpfTestHost.ShowOffScreen(window);
        using var release = new ManualResetEventSlim();
        var locked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        window.Closed += (_, _) => closed.SetResult();
        var writer = Task.Run(() => files.Store.Update(settings =>
        {
            locked.SetResult();
            Assert.IsTrue(release.Wait(TimeSpan.FromSeconds(10)));
            return settings with { TrayRoot = tray };
        }));
        try
        {
            await locked.Task.WaitAsync(TimeSpan.FromSeconds(10));
            model.DuplicateHashConcurrency = DuplicateHashConcurrency.Four;
            Assert.IsTrue(model.IsSavingSettings);
            Assert.IsFalse(model.IsBusy);
            Assert.IsTrue(model.ChangeModsRootCommand.CanExecute(null));
            window.Close();
            Assert.IsFalse(closed.Task.IsCompleted);
        }
        finally
        {
            release.Set();
            await writer;
            await model.PendingSettingChange.WaitAsync(TimeSpan.FromSeconds(10));
        }
        await closed.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var saved = files.Store.Load()!;
        Assert.AreEqual(tray, saved.TrayRoot);
        Assert.AreEqual(DuplicateHashConcurrency.Four, saved.HashConcurrency);
    });

    [TestMethod]
    public Task TogglingGameBaseInfoKeepsPageInteractiveWithoutBusyFlashAndSerializesRapidToggles() => WpfTestHost.RunAsync(async () =>
    {
        using var files = new Scenario();
        files.Store.Save(new(files.Folder("Mods"), []));
        var model = files.Model();
        var window = new MainWindow(model) { Width = 1180, Height = 780 };
        WpfTestHost.ShowOffScreen(window);
        using var release = new ManualResetEventSlim();
        var locked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var writer = Task.Run(() => files.Store.Update(settings =>
        {
            locked.SetResult();
            Assert.IsTrue(release.Wait(TimeSpan.FromSeconds(10)));
            return settings;
        }));
        var busyTriggered = false;
        model.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(model.IsBusy) && model.IsBusy) busyTriggered = true;
        };
        try
        {
            model.OpenSettingsCommand.Execute(null);
            await WpfTestHost.LayoutAsync(window);
            var page = Descendants<SettingsPage>(window).Single();
            var toggle = (ToggleButton)page.FindName("UseGameInfoSwitch");
            var changeMods = (Button)page.FindName("ChangeDefaultModsButton");
            var provider = (IToggleProvider)new ToggleButtonAutomationPeer(toggle).GetPattern(PatternInterface.Toggle)!;

            await locked.Task.WaitAsync(TimeSpan.FromSeconds(10));
            toggle.Focus();
            provider.Toggle();
            await WpfTestHost.LayoutAsync(window);
            SaveReview(window, "game-info-switch-off-focused.png");
            Assert.IsTrue(model.IsSavingSettings);
            Assert.IsFalse(model.IsBusy);
            Assert.IsTrue(toggle.IsEnabled);
            Assert.IsTrue(changeMods.IsEnabled);

            provider.Toggle();
            release.Set();
            await writer;
            await model.PendingSettingChange.WaitAsync(TimeSpan.FromSeconds(10));
            await WpfTestHost.LayoutAsync(window);

            Assert.IsFalse(busyTriggered);
            Assert.IsFalse(model.IsSavingSettings);
            Assert.IsTrue(model.UseGameBaseInfo);
            Assert.IsTrue(files.Store.Load()!.UseGameBaseInfo);
        }
        finally
        {
            release.Set();
            await writer;
            window.Close();
        }
    });

    [TestMethod]
    public Task HashConcurrencyPickerSavesSelectionAndRestoresItAfterWriteFailure() => WpfTestHost.RunAsync(async () =>
    {
        using var files = new Scenario();
        files.Store.Save(new(files.Folder("Mods"), []));
        var model = files.Model();
        var window = new MainWindow(model) { Width = 1180, Height = 780 };
        WpfTestHost.ShowOffScreen(window);
        try
        {
            model.OpenSettingsCommand.Execute(null);
            await WpfTestHost.LayoutAsync(window);
            var picker = (ComboBox)Descendants<SettingsPage>(window).Single().FindName("HashConcurrencyPicker");
            Assert.IsTrue(picker.IsVisible && picker.IsEnabled);
            Assert.AreEqual(DuplicateHashConcurrency.Auto, picker.SelectedValue);
            var toggle = (ToggleButton)picker.Template.FindName("DropDownToggle", picker);
            AssertHitRectangle(toggle);
            var popup = (Popup)picker.Template.FindName("PART_Popup", picker);
            var expandCollapse = (IExpandCollapseProvider)new ComboBoxAutomationPeer(picker).GetPattern(PatternInterface.ExpandCollapse)!;
            expandCollapse.Expand();
            await WpfTestHost.LayoutAsync(window);
            Assert.IsTrue(popup.IsOpen);
            Assert.AreEqual(5, picker.Items.Count);
            picker.SetCurrentValue(Selector.SelectedValueProperty, DuplicateHashConcurrency.Four);
            await model.PendingSettingChange.WaitAsync(TimeSpan.FromSeconds(10));
            expandCollapse.Collapse();
            Assert.IsFalse(popup.IsOpen);
            Assert.AreEqual(DuplicateHashConcurrency.Four, files.Store.Load()!.HashConcurrency);
            SaveReview(window, "hash-concurrency.png");

            var path = Path.Combine(files.Root, "Sims4ModSieve", "duplicate-settings.json");
            using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                picker.SetCurrentValue(Selector.SelectedValueProperty, DuplicateHashConcurrency.Eight);
                await model.PendingSettingChange.WaitAsync(TimeSpan.FromSeconds(10));
                await WpfTestHost.LayoutAsync(window);
                Assert.AreEqual(DuplicateHashConcurrency.Four, picker.SelectedValue);
                Assert.AreEqual(DuplicateHashConcurrency.Four, model.DuplicateHashConcurrency);
                StringAssert.Contains(model.SettingsFeedback, "未保存");
            }
        }
        finally
        {
            window.Close();
        }
    });

    [TestMethod]
    public Task OuterScrollBarShowsOnPageScrollAndHidesAfterIdle() => WpfTestHost.RunAsync(async () =>
    {
        using var files = new Scenario();
        var support = new SettingsSupportService(files.Root);
        Directory.CreateDirectory(support.LogDirectory);
        File.WriteAllText(Path.Combine(support.LogDirectory, "application-error.log"),
            string.Join("\n", Enumerable.Range(1, 80).Select(index => $"测试日志第 {index} 行")));
        var model = files.Model(support: support);
        var window = new MainWindow(model) { Width = 1180, Height = 640, IsHitTestVisible = false };
        WpfTestHost.ShowOffScreen(window);
        model.OpenSettingsCommand.Execute(null);
        model.SelectSettingsSectionCommand.Execute("diagnostics");
        await model.RefreshDiagnosticsAsync();
        await WpfTestHost.LayoutAsync(window);
        var page = Descendants<SettingsPage>(window).Single();
        var scroll = (ScrollViewer)page.FindName("SettingsContentScroll");
        var bar = (ScrollBar)scroll.Template.FindName("PART_VerticalScrollBar", scroll);
        Assert.IsTrue(bar.IsVisible);
        Assert.IsTrue(bar.Opacity <= 0, "外层滑块默认隐藏，但保留滚动条热区。");
        scroll.ScrollToEnd();
        await WpfTestHost.LayoutAsync(window);
        Assert.IsGreaterThan(0, scroll.VerticalOffset);
        Assert.IsTrue(bar.Opacity > 0, "整页滚动时应显示滑块。");
        for (var attempt = 0; attempt < 100 && bar.Opacity > 0; attempt++) await Task.Delay(20);
        Assert.IsTrue(bar.Opacity <= 0, "停止操作后应淡出。");
        var summary = (TextBox)page.FindName("DiagnosticLogSummary");
        var innerBar = Descendants<ScrollBar>(summary).Single(control => control.IsVisible);
        var offset = scroll.VerticalOffset;
        ScrollBar.PageDownCommand.Execute(null, innerBar);
        await WpfTestHost.LayoutAsync(window);
        Assert.IsGreaterThan(0, summary.VerticalOffset);
        Assert.AreEqual(offset, scroll.VerticalOffset);
        Assert.IsTrue(bar.Opacity <= 0, "文本框内滚动不应显示外层滑块。");
        scroll.ScrollToTop();
        await WpfTestHost.LayoutAsync(window);
        Assert.IsTrue(bar.Opacity > 0, "再次整页滚动时应重新显示滑块。");
        window.Close();
    });

    [TestMethod]
    public Task SettingsPageAndTextFramesScrollIndependently() => WpfTestHost.RunAsync(async () =>
    {
        using var files = new Scenario();
        var support = new SettingsSupportService(files.Root);
        var text = string.Join("\n", Enumerable.Range(1, 80).Select(index => $"测试日志第 {index} 行"));
        await support.WriteScanTimingAsync(text);
        File.WriteAllText(Path.Combine(support.LogDirectory, "application-error.log"), text);
        var model = files.Model(support: support);
        var window = new MainWindow(model) { Width = 1180, Height = 780 };
        WpfTestHost.ShowOffScreen(window);
        model.OpenSettingsCommand.Execute(null);
        model.SelectSettingsSectionCommand.Execute("diagnostics");
        await model.RefreshDiagnosticsAsync();
        await WpfTestHost.LayoutAsync(window);
        var page = Descendants<SettingsPage>(window).Single();
        var scroll = (ScrollViewer)page.FindName("SettingsContentScroll");
        var outerBar = (ScrollBar)scroll.Template.FindName("PART_VerticalScrollBar", scroll);
        Assert.IsTrue(outerBar.IsVisible);
        var thumb = Descendants<Thumb>(outerBar).Single();
        AssertHitRectangle(thumb);
        var timing = (TextBox)page.FindName("ScanTimingSummary");
        var errors = (TextBox)page.FindName("DiagnosticLogSummary");
        var outerOffset = scroll.VerticalOffset;
        ScrollBar.PageDownCommand.Execute(null, outerBar);
        await WpfTestHost.LayoutAsync(window);
        Assert.IsGreaterThan(outerOffset, scroll.VerticalOffset);
        Assert.AreEqual(0d, timing.VerticalOffset);
        Assert.AreEqual(0d, errors.VerticalOffset);
        foreach (var summary in new[] { timing, errors })
        {
            summary.BringIntoView();
            await WpfTestHost.LayoutAsync(window);
            outerOffset = scroll.VerticalOffset;
            var innerBar = Descendants<ScrollBar>(summary).Single(bar => bar.IsVisible);
            ScrollBar.PageDownCommand.Execute(null, innerBar);
            await WpfTestHost.LayoutAsync(window);
            Assert.IsGreaterThan(0, summary.VerticalOffset);
            Assert.AreEqual(outerOffset, scroll.VerticalOffset);
        }
        ScrollBar.PageUpCommand.Execute(null, outerBar);
        await WpfTestHost.LayoutAsync(window);
        Assert.IsLessThan(outerOffset, scroll.VerticalOffset);
        window.Close();
    });

    [TestMethod]
    public Task AboutDocumentsToggleSwitchAndScrollWithKeyboardAndClick() => WpfTestHost.RunAsync(async () =>
    {
        using var files = new Scenario();
        var support = new SettingsSupportService(files.Root);
        var model = files.Model(support: support);
        var window = new MainWindow(model) { Width = 1180, Height = 780 };
        WpfTestHost.ShowOffScreen(window);
        model.OpenSettingsCommand.Execute(null);
        model.SelectSettingsSectionCommand.Execute("about");
        await WpfTestHost.LayoutAsync(window);
        var page = Descendants<SettingsPage>(window).Single();
        var license = (Button)page.FindName("LicenseButton");
        var notices = (Button)page.FindName("ThirdPartyNoticesButton");
        var frame = (Border)page.FindName("LicenseFrame");
        var summary = (TextBox)page.FindName("LicenseSummary");
        Assert.IsFalse(frame.IsVisible);
        AssertHitRectangle(license);
        AssertHitRectangle(notices);

        PressSpace(license);
        await WpfTestHost.LayoutAsync(window);
        Assert.IsTrue(frame.IsVisible);
        Assert.AreEqual(support.OpenLicenseDocument("LICENSE"), summary.Text);
        SaveReview(window, "about-license-expanded.png");
        PressSpace(license);
        await WpfTestHost.LayoutAsync(window);
        Assert.IsFalse(frame.IsVisible);
        Assert.IsFalse(model.HasLicenseText);

        async Task InvokeAsync(Button button)
        {
            button.BringIntoView();
            await WpfTestHost.LayoutAsync(window);
            ((IInvokeProvider)new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke)).Invoke();
            await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);
            await WpfTestHost.LayoutAsync(window);
        }
        await InvokeAsync(notices);
        Assert.IsTrue(frame.IsVisible && summary.IsReadOnly);
        Assert.AreEqual(support.OpenLicenseDocument("THIRD-PARTY-NOTICES.md"), summary.Text);
        summary.BringIntoView();
        summary.Focus();
        await WpfTestHost.LayoutAsync(window);
        var scrollbar = Descendants<ScrollBar>(summary).Single(bar => bar.IsVisible);
        ScrollBar.PageDownCommand.Execute(null, scrollbar);
        await WpfTestHost.LayoutAsync(window);
        Assert.IsGreaterThan(0, summary.VerticalOffset);
        summary.SelectAll();
        Assert.AreEqual(summary.Text, summary.SelectedText);
        summary.Select(0, 0);
        SaveReview(window, "about-notices-scrolled.png");
        await InvokeAsync(notices);
        Assert.IsFalse(frame.IsVisible);
        Assert.AreEqual(string.Empty, summary.Text);

        await InvokeAsync(license);
        await InvokeAsync(notices);
        Assert.IsTrue(frame.IsVisible);
        Assert.AreEqual(support.OpenLicenseDocument("THIRD-PARTY-NOTICES.md"), summary.Text);
        await InvokeAsync(license);
        Assert.AreEqual(support.OpenLicenseDocument("LICENSE"), summary.Text);
        model.GoHomeCommand.Execute(null);
        model.OpenSettingsCommand.Execute(null);
        await WpfTestHost.LayoutAsync(window);
        Assert.IsTrue(frame.IsVisible && model.IsAboutSettings);
        await InvokeAsync(license);
        Assert.IsFalse(frame.IsVisible);
        SaveReview(window, "about-documents-collapsed.png");
        window.Close();
    });

    [TestMethod]
    public Task DiagnosticHeaderActionsOpenLogDirectoryAndRefreshBothPanels() => WpfTestHost.RunAsync(async () =>
    {
        using var files = new Scenario();
        var targets = new List<string>();
        var support = new SettingsSupportService(files.Root, openTarget: targets.Add);
        var logs = files.Folder("Sims4ModSieve");
        var model = files.Model(support: support);
        var window = new MainWindow(model) { Width = 1180, Height = 780 };
        WpfTestHost.ShowOffScreen(window);
        model.OpenSettingsCommand.Execute(null);
        model.SelectSettingsSectionCommand.Execute("diagnostics");
        await model.RefreshDiagnosticsAsync();
        var page = Descendants<SettingsPage>(window).Single();
        var timing = (TextBox)page.FindName("ScanTimingSummary");
        var errors = (TextBox)page.FindName("DiagnosticLogSummary");
        async Task InvokeAsync(string name)
        {
            var button = (Button)page.FindName(name);
            button.BringIntoView();
            await WpfTestHost.LayoutAsync(window);
            Assert.IsTrue(button.IsVisible && button.IsEnabled);
            foreach (var x in new[] { 0.05, 0.5, 0.95 })
            foreach (var y in new[] { 0.05, 0.5, 0.95 })
            {
                var hit = page.InputHitTest(button.TranslatePoint(new Point(button.ActualWidth * x, button.ActualHeight * y), page)) as DependencyObject;
                while (hit is not null && !ReferenceEquals(hit, button)) hit = VisualTreeHelper.GetParent(hit);
                Assert.AreSame(button, hit);
            }
            ((IInvokeProvider)new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke)).Invoke();
            await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);
        }
        await InvokeAsync("OpenScanTimingFolderButton");
        await InvokeAsync("OpenDiagnosticLogFolderButton");
        CollectionAssert.AreEqual(new[] { logs, logs }, targets);
        foreach (var name in new[] { "RefreshScanTimingButton", "RefreshDiagnosticLogsButton" })
        {
            await support.WriteScanTimingAsync(name);
            File.WriteAllText(Path.Combine(logs, "application-error.log"), "测试错误：" + name);
            await InvokeAsync(name);
            for (var attempt = 0; attempt < 100 && (timing.Text != name || !errors.Text.Contains(name, StringComparison.Ordinal)); attempt++)
                await Task.Delay(10);
            Assert.AreEqual(name, timing.Text);
            StringAssert.Contains(errors.Text, "测试错误：" + name);
        }
        Assert.IsFalse(Descendants<Button>(page).Any(button => Equals(button.Content, "打开日志文件夹")));
        window.Close();
    });

    [TestMethod]
    public Task ErrorLogFrameRefreshesScrollsAndCopiesRedactedDiagnostics() => WpfTestHost.RunAsync(async () =>
    {
        using var files = new Scenario();
        string? copied = null;
        var support = new SettingsSupportService(files.Root, copyText: value => copied = value);
        var model = files.Model(support: support);
        var window = new MainWindow(model) { Width = 1180, Height = 780 };
        WpfTestHost.ShowOffScreen(window);
        model.OpenSettingsCommand.Execute(null);
        model.SelectSettingsSectionCommand.Execute("diagnostics");
        await model.RefreshDiagnosticsAsync();
        var page = Descendants<SettingsPage>(window).Single();
        var summary = (TextBox)page.FindName("DiagnosticLogSummary");
        var frame = (Border)page.FindName("DiagnosticLogFrame");
        var button = (Button)page.FindName("CopyDiagnosticsButton");
        async Task CopyFromIconAsync()
        {
            button.BringIntoView();
            await WpfTestHost.LayoutAsync(window);
            Assert.IsTrue(button.IsVisible && button.IsEnabled);
            foreach (var x in new[] { 0.05, 0.5, 0.95 })
            foreach (var y in new[] { 0.05, 0.5, 0.95 })
            {
                var hit = page.InputHitTest(button.TranslatePoint(new Point(button.ActualWidth * x, button.ActualHeight * y), page)) as DependencyObject;
                while (hit is not null && !ReferenceEquals(hit, button)) hit = VisualTreeHelper.GetParent(hit);
                Assert.AreSame(button, hit);
            }
            copied = null;
            ((IInvokeProvider)new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke)).Invoke();
            for (var attempt = 0; attempt < 100 && copied is null; attempt++)
                await Task.Delay(10);
            Assert.AreEqual(support.BuildDiagnosticText(model.DiagnosticLogs), copied);
            StringAssert.Contains(model.DiagnosticsFeedback, "诊断信息已复制");
        }
        Assert.IsTrue(model.HasNoDiagnosticErrors);
        await WpfTestHost.LayoutAsync(window);
        Assert.AreEqual("暂时没有错误记录", summary.Text);
        await CopyFromIconAsync();
        SaveReview(window, "error-logs-applied-empty.png");

        var logs = files.Folder("Sims4ModSieve");
        var applicationLog = Path.Combine(logs, "application-error.log");
        var startupLog = Path.Combine(logs, "startup-error.log");
        var raw = "[2026-10-18T17:42:08+08:00] 扫描失败\nSystem.IO.IOException: 文件正由另一进程使用。\n" +
            @"文件：C:\Users\SecretUiName\Documents\Mods\demo.package" + "\n" +
            string.Join("\n", Enumerable.Range(1, 40).Select(index => $"   at Demo.Scanner.ReadResource{index}(String path)"));
        File.WriteAllText(applicationLog, raw);
        File.WriteAllText(startupLog, "System.InvalidOperationException: 演示启动异常。\n   at Demo.App.OnStartup()");
        await model.RefreshDiagnosticsCommand.ExecuteAsync();
        await WpfTestHost.LayoutAsync(window);
        Assert.IsFalse(model.HasNoDiagnosticErrors);
        Assert.IsTrue(summary.IsVisible && summary.IsReadOnly);
        Assert.AreEqual(model.DiagnosticText, summary.Text);
        StringAssert.Contains(summary.Text, "[application-error.log · 运行错误]");
        StringAssert.Contains(summary.Text, "[startup-error.log · 启动错误]");
        Assert.IsFalse(summary.Text.Contains("SecretUiName", StringComparison.Ordinal));
        Assert.IsFalse(Descendants<Expander>(page).Any());
        SaveReview(window, "error-logs-applied-filled.png");
        var position = button.TranslatePoint(new Point(), frame);
        var scrollbar = Descendants<ScrollBar>(summary).Single(bar => bar.IsVisible);
        ScrollBar.PageDownCommand.Execute(null, scrollbar);
        await WpfTestHost.LayoutAsync(window);
        Assert.IsGreaterThan(0, summary.VerticalOffset);
        Assert.AreEqual(position, button.TranslatePoint(new Point(), frame));
        await CopyFromIconAsync();
        Assert.AreEqual(summary.Text, copied);
        Assert.AreEqual(raw, File.ReadAllText(applicationLog));

        using (File.Open(applicationLog, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            await model.RefreshDiagnosticsCommand.ExecuteAsync();
            await WpfTestHost.LayoutAsync(window);
            Assert.IsFalse(model.HasNoDiagnosticErrors);
            StringAssert.Contains(summary.Text, "无法读取此日志");
            StringAssert.Contains(summary.Text, "演示启动异常");
            await CopyFromIconAsync();
        }
        File.WriteAllText(applicationLog, string.Empty);
        File.Delete(startupLog);
        await model.RefreshDiagnosticsCommand.ExecuteAsync();
        await WpfTestHost.LayoutAsync(window);
        Assert.IsTrue(model.HasNoDiagnosticErrors);
        Assert.AreEqual("暂时没有错误记录", summary.Text);
        await CopyFromIconAsync();
        window.Close();
    });

    [TestMethod]
    public Task SettingsControlsSupportKeyboardAndRectangularHitTargets() => WpfTestHost.RunAsync(async () =>
    {
        using var files = new Scenario();
        var mods = files.Folder("我的游戏与自定义内容", "这是用于验证中文长路径可读性和省略显示的文件夹", "Mods");
        var tray = files.Folder("Tray与家庭存档", "Tray");
        files.Folder("Documents", "Electronic Arts", "The Sims 4", "Mods");
        files.Store.Save(new(mods, []));
        var picker = new Picker(null, tray);
        var targets = new List<string>();
        string? copied = null;
        var support = new SettingsSupportService(files.Root, files.Folder("Documents"), openTarget: targets.Add, copyText: value => copied = value);
        var model = files.Model(picker, support: support, scanCacheDirectory: files.Root);
        var window = new MainWindow(model);
        WpfTestHost.ShowOffScreen(window);
        var page = Descendants<SettingsPage>(window).Single();
        var settingNavigation = Descendants<Button>(window).Single(button => Equals(button.Content, "设置"));
        await WpfTestHost.LayoutAsync(window);
        PressSpace(settingNavigation);
        Assert.IsTrue(model.IsSettingsVisible);
        foreach (var (width, height) in new[] { (1180, 780), (920, 640) })
        {
            window.Width = width;
            window.Height = height;
            model.SelectSettingsSectionCommand.Execute("folders");
            await WpfTestHost.LayoutAsync(window);
            foreach (var label in new[] { "首页", "重复检测", "冲突检测", "设置" })
                Assert.AreEqual(1, Descendants<Button>(window).Count(button => button.IsVisible && Equals(button.Content, label)));
            foreach (var radio in Descendants<RadioButton>(page)) AssertHitRectangle(radio);
            foreach (var button in Descendants<Button>(page).Where(button => button.IsVisible)) AssertHitRectangle(button);
            var modsText = Descendants<TextBlock>(page).Single(text => text.IsVisible && text.Text == mods);
            Assert.AreEqual(mods, modsText.ToolTip);
            SaveReview(window, $"folders-{width}x{height}.png");
            foreach (var radio in Descendants<RadioButton>(page))
            {
                PressSpace(radio);
                Assert.AreEqual(radio.CommandParameter, model.SettingsSection);
                await WpfTestHost.LayoutAsync(window);
            }
            PressSpace((RadioButton)page.FindName("AboutSectionButton"));
            await WpfTestHost.LayoutAsync(window);
            Assert.IsTrue(model.IsAboutSettings);
            PressSpace((Button)page.FindName("LicenseButton"));
            Assert.IsTrue(model.HasLicenseText);
            Assert.AreEqual(support.OpenLicenseDocument("LICENSE"), model.LicenseText);
            SaveReview(window, $"about-{width}x{height}.png");
            PressSpace((Button)page.FindName("LicenseButton"));
            Assert.IsFalse(model.HasLicenseText);
        }
        model.SelectSettingsSectionCommand.Execute("folders");
        await WpfTestHost.LayoutAsync(window);
        PressSpace((Button)page.FindName("ChangeDefaultModsButton"));
        await model.PendingSettingChange;
        Assert.AreEqual(mods, model.ModsRoot);
        PressSpace((Button)page.FindName("ChangeTrayButton"));
        await model.PendingSettingChange;
        Assert.AreEqual(tray, model.TrayRoot);
        await WpfTestHost.LayoutAsync(window);
        PressSpace((Button)page.FindName("OpenTrayButton"));
        CollectionAssert.AreEqual(new[] { tray }, targets);
        SaveReview(window, "folders-tray-configured-920x640.png");
        Assert.IsNull(page.FindName("FindModsButton"));
        Assert.IsNull(page.FindName("FindTrayButton"));
        Directory.Delete(mods);
        model.GoHomeCommand.Execute(null);
        model.OpenSettingsCommand.Execute(null);
        await WpfTestHost.LayoutAsync(window);
        await model.AvailabilityRefresh;
        Assert.IsTrue(model.HasModsRootAvailabilityWarning);
        SaveReview(window, "folders-missing-920x640.png");
        model.SelectSettingsSectionCommand.Execute("diagnostics");
        await model.RefreshDiagnosticsCommand.ExecuteAsync();
        await WpfTestHost.LayoutAsync(window);
        Assert.IsTrue(model.HasNoDiagnosticErrors);
        SaveReview(window, "diagnostics-empty-920x640.png");
        var logs = files.Folder("Sims4ModSieve");
        File.WriteAllText(Path.Combine(logs, "application-error.log"), @"测试错误 C:\Users\SecretUiName\Documents\Mods\test.package");
        await model.RefreshDiagnosticsCommand.ExecuteAsync();
        await WpfTestHost.LayoutAsync(window);
        var logContent = (TextBox)page.FindName("DiagnosticLogSummary");
        Assert.IsTrue(logContent.IsVisible);
        Assert.IsFalse(logContent.Text.Contains("SecretUiName", StringComparison.Ordinal));
        SaveReview(window, "diagnostics-filled-920x640.png");
        await model.CopyDiagnosticsCommand.ExecuteAsync();
        Assert.IsNotNull(copied);
        StringAssert.Contains(copied, "<用户>");
        Assert.IsFalse(copied.Contains("SecretUiName", StringComparison.Ordinal));
        var nativeReview = Environment.GetEnvironmentVariable("SIMS4_SETTINGS_NATIVE_REVIEW");
        if (nativeReview is "1" or "clipboard")
        {
            var nativeSupport = new SettingsSupportService(files.Root);
            nativeSupport.CopyDiagnosticText(model.DiagnosticLogs);
            Assert.AreEqual(nativeSupport.BuildDiagnosticText(model.DiagnosticLogs), Clipboard.GetText());
        }
        if (nativeReview is "1" or "folders")
        {
            new SettingsSupportService(files.Root).OpenFolder(logs);
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application")!)!;
            var opened = false;
            try
            {
                for (var attempt = 0; attempt < 50 && !opened; attempt++)
                {
                    await Task.Delay(100);
                    foreach (dynamic explorer in shell.Windows())
                    {
                        if (Uri.TryCreate((string)explorer.LocationURL, UriKind.Absolute, out Uri? location)
                            && location.IsFile && string.Equals(Path.TrimEndingDirectorySeparator(location.LocalPath), logs, StringComparison.OrdinalIgnoreCase))
                        {
                            opened = true;
                            explorer.Quit();
                            break;
                        }
                    }
                }
                Assert.IsTrue(opened, "Explorer did not open the temporary log directory.");
            }
            finally { System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shell); }
        }
        Assert.AreEqual(tray, files.Model().TrayRoot);
        window.Close();
    });

    private static void PressSpace(ButtonBase button)
    {
        button.BringIntoView();
        button.Focus();
        Assert.IsTrue(button.IsKeyboardFocused, button.Name);
        var source = PresentationSource.FromVisual(button)!;
        button.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Space) { RoutedEvent = Keyboard.KeyDownEvent });
        button.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Space) { RoutedEvent = Keyboard.KeyUpEvent });
    }

    private static void AssertHitRectangle(FrameworkElement control)
    {
        control.BringIntoView();
        control.UpdateLayout();
        foreach (var x in new[] { 0.01, 0.5, 0.99 })
        foreach (var y in new[] { 0.01, 0.5, 0.99 })
        {
            var hit = control.InputHitTest(new Point(control.ActualWidth * x, control.ActualHeight * y)) as DependencyObject;
            Assert.IsNotNull(hit, control.Name);
            while (hit is not null && !ReferenceEquals(hit, control)) hit = VisualTreeHelper.GetParent(hit);
            Assert.AreSame(control, hit, control.Name);
        }
    }

    private sealed class WaitingIndexReader : IPackageIndexReader
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int ReadCount { get; private set; }

        public async Task<PackageReadResult> ReadIndexAsync(string packagePath, CancellationToken cancellationToken = default)
        {
            ReadCount++;
            Started.TrySetResult();
            await Release.Task.WaitAsync(cancellationToken);
            return await LlamaLogicPackageIndexReader.CreateDefault().ReadIndexAsync(packagePath, cancellationToken);
        }
    }

    private static void SaveReview(Window window, string name)
    {
        var directory = Environment.GetEnvironmentVariable("SIMS4_SETTINGS_REVIEW_DIR");
        if (string.IsNullOrWhiteSpace(directory)) return;
        Directory.CreateDirectory(directory);
        window.UpdateLayout();
        var content = (FrameworkElement)window.Content;
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(content.ActualWidth), (int)Math.Ceiling(content.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(content);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(Path.Combine(directory, name));
        encoder.Save(stream);
    }
}
