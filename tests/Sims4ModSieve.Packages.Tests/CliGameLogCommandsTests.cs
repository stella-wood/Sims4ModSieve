using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Sims4ModSieve.Cli;
using Sims4ModSieve.Core.GameLogs;
using Sims4ModSieve.Core.Settings;
using Sims4ModSieve.Core.Tests;
using Sims4ModSieve.Core.Tests.Packages;

namespace Sims4ModSieve.Packages.Tests;

[TestClass]
public sealed class CliGameLogCommandsTests
{
    [TestMethod]
    public async Task WritesRedactedJsonAndReportsPartialReadOnStandardError()
    {
        using var temp = new TempDirectory();
        var logs = temp.CreateDirectory("game");
        var mods = temp.CreateDirectory("game", "Mods");
        const string truncated = """
            <root><report><desyncdata>[developer] Exception in Sim Timeline: (ValueError: C:\Users\Sample Player\file.txt)
              File "C:\Users\Sample Player\missing\utils.py", line 1
            </desyncdata></report><report>
            """;
        var log = temp.WriteFile("game/lastException.txt", truncated);
        var settings = new DuplicateSettingsStore(temp.Path);
        using var output = new StringWriter();
        using var error = new StringWriter();

        var exit = await CliCommands.RunAsync(["analyze-logs", "--logs-root", logs, "--json", "-"], settings, output, error);

        Assert.AreEqual(1, exit);
        StringAssert.Contains(error.ToString(), "格式没认全");
        var expectedMods = GameLogAnalyzer.RedactUserPaths(mods);
        StringAssert.Contains(error.ToString(), $"Mods：{expectedMods} ·");
        Assert.IsFalse(output.ToString().Contains("Sample Player", StringComparison.Ordinal));
        using var document = JsonDocument.Parse(output.ToString());
        var report = document.RootElement;
        Assert.AreEqual(expectedMods, report.GetProperty("modsRoot").GetString());
        Assert.AreEqual(1, report.GetProperty("gameReportCount").GetInt32());
        Assert.AreEqual(1, report.GetProperty("incompleteFileCount").GetInt32());
        Assert.AreEqual(JsonValueKind.Null, report.GetProperty("notice").ValueKind);
        Assert.AreEqual(JsonValueKind.Null, report.GetProperty("currentGameVersion").ValueKind);
        var clue = report.GetProperty("clues")[0];
        StringAssert.StartsWith(clue.GetProperty("firstLine").GetString(), "Exception in Sim Timeline");
        StringAssert.Contains(clue.GetProperty("occurrences")[0].GetProperty("originalText").GetString(),
            @"%USERPROFILE%\missing\utils.py");
        Assert.AreEqual(truncated, File.ReadAllText(log));
    }

    [TestMethod]
    public async Task ShowsHelpAndRequiresLogDirectory()
    {
        using var temp = new TempDirectory();
        var settings = new DuplicateSettingsStore(temp.Path);
        using var output = new StringWriter();
        using var error = new StringWriter();

        Assert.AreEqual(0, await CliCommands.RunAsync(["analyze-logs", "--help"], settings, output, error));
        StringAssert.Contains(output.ToString(), "analyze-logs --logs-root");
        Assert.AreEqual(2, await CliCommands.RunAsync(["analyze-logs"], settings, output, error));
        StringAssert.Contains(error.ToString(), "请用 --logs-root");
    }

    [TestMethod]
    public async Task ShowsSavedModsNoticeInJsonAndStandardError()
    {
        using var temp = new TempDirectory();
        var logs = temp.CreateDirectory("game");
        var mods = temp.CreateDirectory("saved", "Mods");
        var settings = new DuplicateSettingsStore(temp.Path);
        settings.Save(new DuplicateSettings(mods, []));
        using var output = new StringWriter();
        using var error = new StringWriter();

        var exit = await CliCommands.RunAsync(["analyze-logs", "--logs-root", logs, "--json", "-"], settings, output, error);

        Assert.AreEqual(0, exit);
        using var document = JsonDocument.Parse(output.ToString());
        var report = document.RootElement;
        StringAssert.Contains(report.GetProperty("notice").GetString(), "已保存的设置");
        StringAssert.Contains(error.ToString(), report.GetProperty("notice").GetString());
        Assert.AreEqual(GameLogAnalyzer.RedactUserPaths(mods), report.GetProperty("modsRoot").GetString());
    }

    [TestMethod]
    public async Task ShowsBothUnrecognizedMessagesAndCombinesCaseVariantsOfFrames()
    {
        using var temp = new TempDirectory();
        var logs = temp.CreateDirectory("game");
        temp.WriteFile("game/lastException.txt", """
            <root>
            <report><desyncdata>First unrecognized message</desyncdata></report>
            <report><desyncdata>Second unrecognized message</desyncdata></report>
            <report><desyncdata>Exception in Sim Timeline: (ValueError: sample)
              File "addon/Utils.py", line 1
            </desyncdata></report>
            <report><desyncdata>Exception in Sim Timeline: (ValueError: sample)
              File "ADDON/utils.py", line 1
            </desyncdata></report>
            </root>
            """);
        temp.WriteFile("game/lastUIException.txt", """
            <root><report><categoryid> </categoryid><desyncdata>TypeError: sample</desyncdata></report></root>
            """);
        using var output = new StringWriter();
        using var error = new StringWriter();

        var exit = await CliCommands.RunAsync(["analyze-logs", "--logs-root", logs],
            new DuplicateSettingsStore(temp.Path), output, error);

        Assert.AreEqual(0, exit);
        var text = output.ToString();
        StringAssert.Contains(text, "First unrecognized message");
        StringAssert.Contains(text, "Second unrecognized message");
        Assert.AreEqual(1, text.Split('\n').Count(line => line.Contains("addon/utils.py", StringComparison.OrdinalIgnoreCase)));
        Assert.IsFalse(text.Contains("categoryid：", StringComparison.Ordinal));
        Assert.IsFalse(text.Contains("没认出出事的调参", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task LabelsOlderReportsUsingAnExistingVersionedSnapshotWithoutRebuilding()
    {
        using var temp = new TempDirectory();
        var settings = new DuplicateSettingsStore(temp.Path);
        temp.WriteBytes("install/Data/base.package", new DbpfFixtureBuilder().AddResource(type: 0x034AEECB).Build());
        var exe = Path.Combine(temp.CreateDirectory("install", "Game", "Bin"), "TS4_x64.exe");
        File.Copy(typeof(CliGameLogCommandsTests).Assembly.Location, exe);
        var install = Path.Combine(temp.Path, "install");
        var logs = temp.CreateDirectory("game");
        temp.WriteFile("game/lastException.txt", """
            <root><report>
            <buildsignature>Local.Sample.Sample.0.0.0.0-1.200.000.714.Release</buildsignature>
            <desyncdata>Exception in Sim Timeline: (ValueError: example)</desyncdata>
            </report></root>
            """);
        using var output = new StringWriter();
        using var error = new StringWriter();
        var build = await CliCommands.RunAsync(["game-index", "build", "--game-root", install], settings, output, error);
        Assert.AreEqual(0, build, error.ToString());
        var database = Path.Combine(settings.DataDirectory, "cache", "game-index.sqlite3");
        var lastWrite = File.GetLastWriteTimeUtc(database);
        output.GetStringBuilder().Clear();

        var exit = await CliCommands.RunAsync(["analyze-logs", "--logs-root", logs], settings, output, error);

        Assert.AreEqual(0, exit, error.ToString());
        StringAssert.Contains(output.ToString(), "0.0.0.0 · 更新前的旧报错");
        Assert.AreEqual(lastWrite, File.GetLastWriteTimeUtc(database));
    }
}
