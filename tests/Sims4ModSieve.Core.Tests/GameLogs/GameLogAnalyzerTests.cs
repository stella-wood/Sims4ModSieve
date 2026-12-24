using System.IO.Compression;
using System.Xml.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Sims4ModSieve.Core.GameLogs;

namespace Sims4ModSieve.Core.Tests.GameLogs;

[TestClass]
public sealed class GameLogAnalyzerTests
{
    [TestMethod]
    [DataRow("Exception in Sim Timeline: Exception running Element (ValueError: invalid value)", GameLogKind.Timeline, null, null, null, "ValueError", "invalid value")]
    [DataRow("Exception in Sim Timeline: prior (KeyError: previous) (ValueError: nested (TypeError: detail))", GameLogKind.Timeline, null, null, null, "ValueError", "nested (TypeError: detail)")]
    [DataRow("Exception in Sim Timeline: prior (KeyError: previous) (SyntaxError: unexpected '(')", GameLogKind.Timeline, null, null, null, "SyntaxError", "unexpected '('")]
    [DataRow("Exception when applying action <Sample> for loot loot_Sample(actions=(<A>,)) (ValueError: invalid value)", GameLogKind.Loot, "loot_Sample", null, null, "ValueError", "invalid value")]
    [DataRow("[sample] Error occurred within the tag named 'walkstyle' (value: V) (UnavailablePackSafeResourceError)", GameLogKind.TuningTag, "walkstyle", "V", null, "UnavailablePackSafeResourceError", null)]
    [DataRow("[sample] Exception while finalizing tuning for Buff_Sample. (ValueError: invalid value)", GameLogKind.Tuning, "Buff_Sample", null, null, "ValueError", "invalid value")]
    [DataRow("[sample] Exception while scoring DramaNodes:  (ValueError: invalid value)", GameLogKind.DramaNode, null, null, null, "ValueError", "invalid value")]
    [DataRow("Exception raised while trying to run a test event in test_events.py: (ValueError: invalid value)", GameLogKind.TestEvent, null, null, null, "ValueError", "invalid value")]
    [DataRow("Exception during SI.cancel  running sample_Stand:1234 on None (guaranteed), cancel_reason_msg is something: (ValueError: invalid value (sample))", GameLogKind.InteractionCancel, "sample_Stand", null, "1234", "ValueError", "invalid value (sample)")]
    public void RecognizesGameMessage(string firstLine, GameLogKind kind, string? name, string? value, string? id,
        string exceptionType, string? exceptionMessage)
    {
        using var temp = new TempDirectory();
        WriteLog(temp, "lastException.txt", Report(firstLine));

        var clue = GameLogAnalyzer.Analyze(temp.Path).Clues.Single();

        Assert.AreEqual(kind, clue.Kind);
        Assert.AreEqual(name, clue.Name);
        Assert.AreEqual(value, clue.TagValue);
        Assert.AreEqual(id, clue.Occurrences.Single().InteractionId);
        Assert.AreEqual(exceptionType, clue.ExceptionType);
        Assert.AreEqual(exceptionMessage, clue.ExceptionMessage);
        Assert.IsNull(clue.Note);
        Assert.AreEqual(firstLine.Replace("[sample] ", "", StringComparison.Ordinal), clue.FirstLine);
    }

    [TestMethod]
    public void MergesLongLootAcrossFilesAndRetainsFullOriginals()
    {
        using var temp = new TempDirectory();
        var prefix = "Exception when applying action <Sample> for loot loot_Sample(" + new string('x', 2200);
        var first = prefix + " frozenset({'a', 'b'})) (AttributeError: missing)";
        var second = prefix + " frozenset({'b', 'a'})) (AttributeError: missing)";
        WriteLog(temp, "lastException_1.txt", Report(first, "2026-01-02 13:00:00"));
        WriteLog(temp, "lastException_2.txt",
            Report(second, "2026-01-01 13:00:00"),
            Report(prefix + ") (AttributeError: different)"));

        var report = GameLogAnalyzer.Analyze(temp.Path, currentGameVersion: new Version(1, 127, 0, 0));

        Assert.HasCount(2, report.Clues);
        var clue = report.Clues.Single(item => item.Count == 2);
        CollectionAssert.AreEqual(new[] { "lastException_1.txt", "lastException_2.txt" }, clue.Files.ToArray());
        Assert.AreEqual(new DateTime(2026, 1, 1, 13, 0, 0), clue.FirstSeen);
        Assert.AreEqual(new DateTime(2026, 1, 2, 13, 0, 0), clue.LastSeen);
        Assert.AreEqual("missing", clue.ExceptionMessage);
        StringAssert.EndsWith(clue.FirstLine, "…");
        CollectionAssert.AreEqual(new[] { first, second }, clue.Occurrences.Select(item => item.OriginalText).ToArray());
        Assert.IsTrue(clue.Occurrences.All(item => item is { GameVersion: "1.126.73.1030", IsOlderGameVersion: true }));
        Assert.IsFalse(GameLogAnalyzer.Analyze(temp.Path).Clues.First().Occurrences.First().IsOlderGameVersion);
    }

    [TestMethod]
    public void SkipsUnknownRootChildrenAndKeepsReportsBeforeTruncatedXml()
    {
        using var temp = new TempDirectory();
        WriteLog(temp, "lastException_1.txt", new XElement("BetterExceptions", Report("Ignored")),
            Report("Unsupported wording"), Report("Other unrecognized text"));
        temp.WriteFile("lastException_2.txt",
            "<root>" + Report("Exception in Sim Timeline: (ValueError: partial)") + "<report><desyncdata>unfinished");
        temp.WriteFile("lastException_3.txt", "<!DOCTYPE root [<!ENTITY sample 'text'>]><root/>");
        temp.WriteFile("archive/lastException.txt", "<bad");

        var report = GameLogAnalyzer.Analyze(temp.Path);

        Assert.AreEqual(3, report.GameReportCount);
        Assert.AreEqual(2, report.IncompleteFileCount);
        var complete = report.Files.Single(file => file.Name == "lastException_1.txt");
        Assert.AreEqual(GameLogFileStatus.Read, complete.Status);
        var truncated = report.Files.Single(file => file.Name == "lastException_2.txt");
        Assert.AreEqual(GameLogFileStatus.IncompleteFormat, truncated.Status);
        Assert.AreEqual(1, truncated.ReportCount);
        var unknown = report.Clues.Where(item => item.Kind == GameLogKind.Unknown).ToArray();
        Assert.HasCount(2, unknown);
        Assert.IsTrue(unknown.All(item => item.Count == 1 && item.Note == "报错首行如下"));
        CollectionAssert.AreEqual(new[] { "Unsupported wording", "Other unrecognized text" },
            unknown.Select(item => item.Occurrences.Single().OriginalText).ToArray());
    }

    [TestMethod]
    public void TakesExceptionFromLastTracebackBeforeGameMetadata()
    {
        using var temp = new TempDirectory();
        WriteLog(temp, "lastException.txt", Report("""
            Traceback (most recent call last):
              File "./addon/loader.py", line 1
            KeyError: earlier problem

            During handling of the above exception, another exception occurred:

            Traceback (most recent call last):
              File "./addon/loader.py", line 2
            AttributeError: missing attribute
            rtim=0
            Client Session Time: 123
            Origin Version: 0
            SystemInfo: sample
            """));

        var clue = GameLogAnalyzer.Analyze(temp.Path).Clues.Single();

        Assert.AreEqual("AttributeError", clue.ExceptionType);
        Assert.AreEqual("missing attribute", clue.ExceptionMessage);
    }

    [TestMethod]
    public void MatchesStackSuffixesAndSameNamedArchivesAndKeepsUnmatchedMaskedFrames()
    {
        using var temp = new TempDirectory();
        var mods = temp.CreateDirectory("Mods");
        WriteScript(mods, "first.ts4script", "masked/test/injector.pyc", "addon/utils.pyc");
        WriteScript(mods, "second.ts4script", "ADDON/UTILS.py");
        WriteScript(mods, "SampleMod.ts4script", "root_script.pyc");
        temp.WriteFile("Mods/broken.ts4script", "Invalid ZIP");
        WriteLog(temp, "lastException.txt", Report("""
            Exception in Sim Timeline: Exception running Element (ValueError: invalid value)
              File "T:\InGame\Gameplay\Scripts\Server\sample\masked\test\injector.py", line 1
              File "T:\InGame\Gameplay\Scripts\Server\sims\masked\other\injector.py", line 1
              File ".\build\addon\utils.pyc", line 2
              File "C:\build\samplemod\root_script.py", line 3
              File "D:\build\different\root_script.py", line 4
              File "utils.py", line 5
              File "T:\InGame\Gameplay\Scripts\Server\game\unmatched.py", line 6
            """));

        var report = GameLogAnalyzer.Analyze(temp.Path, mods);

        Assert.AreEqual(3, report.ScriptArchivesRead);
        StringAssert.EndsWith(report.SkippedScriptArchives.Single(), "broken.ts4script");
        var frames = report.Clues.Single().Occurrences.Single().Frames;
        Assert.HasCount(6, frames);
        StringAssert.EndsWith(frames[0].ScriptMods.Single(), "first.ts4script");
        Assert.AreEqual("没在 Mods 里找到", frames[1].Note);
        Assert.HasCount(2, frames[2].ScriptMods);
        Assert.AreEqual("有多个候选", frames[2].Note);
        Assert.AreSame(frames[3], frames.Single(frame => frame.IsClosest));
        StringAssert.EndsWith(frames[3].ScriptMods.Single(), "SampleMod.ts4script");
        Assert.IsEmpty(frames[4].ScriptMods);
        Assert.IsEmpty(frames[5].ScriptMods);
    }

    [TestMethod]
    public void RequiresWholeArchivePathAndAFrameLineNumber()
    {
        using var temp = new TempDirectory();
        var mods = temp.CreateDirectory("Mods");
        WriteScript(mods, "first.ts4script", "mymod/buffs/__init__.pyc", "mymod/shared/utils.pyc");
        WriteScript(mods, "second.ts4script", "other/shared/utils.pyc");
        WriteScript(mods, "mc_cmd_center.ts4script", "mc_utils.pyc");
        WriteLog(temp, "lastException.txt", Report("""
            ValueError: invalid value
              File "E:\Builds\example\mc_cmd_center\mc_utils.py", line 1
              File ".\build\mymod\shared\utils.py", line 2
              File ".\build\prefixmymod\shared\utils.py", line 3
              File "T:\InGame\Gameplay\Scripts\Server\buffs\__init__.py", line 4
              File "mymod/shared/utils.py" mentioned in the error description
            """));

        var frames = GameLogAnalyzer.Analyze(temp.Path, mods).Clues.Single().Occurrences.Single().Frames;

        Assert.HasCount(3, frames);
        StringAssert.EndsWith(frames[0].ScriptMods.Single(), "mc_cmd_center.ts4script");
        StringAssert.EndsWith(frames[1].ScriptMods.Single(), "first.ts4script");
        Assert.IsTrue(frames[1].IsClosest);
        Assert.IsEmpty(frames[2].ScriptMods);
    }

    [TestMethod]
    public void GroupsUiExceptionsByCategoryAndSkipsStackMatching()
    {
        using var temp = new TempDirectory();
        var mods = temp.CreateDirectory("Mods");
        WriteScript(mods, "script.ts4script", "addon/utils.pyc");
        const string data = "TypeError: Error #1009: missing widget\n  File \"addon/utils.py\", line 1";
        WriteLog(temp, "lastUIException_1.txt", Report(data, category: "(AS)example::Widget"),
            Report(data, category: " (AS)example::Widget "), Report(data, category: "(AS)other::Widget"),
            Report(data), Report(data, category: ""), Report(data, category: "  "));

        var report = GameLogAnalyzer.Analyze(temp.Path, mods);

        Assert.IsEmpty(report.Clues);
        Assert.AreEqual(6, report.UiReportCount);
        Assert.HasCount(3, report.UiClues);
        Assert.AreEqual(3, report.UiClues.Single(item => item.CategoryId is null).Count);
        var clue = report.UiClues.Single(item => item.Count == 2);
        Assert.AreEqual("(AS)example::Widget", clue.CategoryId);
        Assert.AreEqual("TypeError", clue.ExceptionType);
        Assert.AreEqual("Error #1009: missing widget", clue.ExceptionMessage);
        Assert.AreEqual("游戏界面报错，常见原因是界面类 mod 与当前游戏版本不配。", clue.Note);
        Assert.IsTrue(clue.Occurrences.All(item => item.Frames.Count == 0));
    }

    [TestMethod]
    public void RedactsUserPathsInExceptionStackAndOriginalText()
    {
        using var temp = new TempDirectory();
        WriteLog(temp, "lastException.txt", Report("""
            Exception in Sim Timeline: (ValueError: C:\Users\Sample Person\folder\file.txt)
              File "c:/users/Another Person/folder/utils.py", line 1
            """));

        var clue = GameLogAnalyzer.Analyze(temp.Path).Clues.Single();
        var occurrence = clue.Occurrences.Single();

        Assert.AreEqual(@"%USERPROFILE%\folder\file.txt", clue.ExceptionMessage);
        Assert.AreEqual(@"%USERPROFILE%\folder/utils.py", occurrence.Frames.Single().Path);
        StringAssert.Contains(occurrence.OriginalText, @"%USERPROFILE%\folder\file.txt");
        Assert.IsFalse(occurrence.OriginalText.Contains("Sample Person", StringComparison.Ordinal));
        Assert.IsFalse(occurrence.OriginalText.Contains("Another Person", StringComparison.Ordinal));
    }

    [TestMethod]
    [DataRow(@"C:\Users\Alice", "%USERPROFILE%")]
    [DataRow(@"'C:\Users\Alice' does not match 'D:\Mods\a.package'", @"'%USERPROFILE%' does not match 'D:\Mods\a.package'")]
    [DataRow(@"C:\Users\Sample Person: denied", "%USERPROFILE%: denied")]
    [DataRow(@"C:\\Users\\Sample Person\\Mods\\a.package", @"%USERPROFILE%\Mods\\a.package")]
    public void RedactsProfileRootsWithoutEatingFollowingText(string text, string expected)
    {
        Assert.AreEqual(expected, GameLogAnalyzer.RedactUserPaths(text));
    }

    [TestMethod]
    public void RedactsCurrentProfileWithAndWithoutTrailingSeparator()
    {
        var profile = Path.TrimEndingDirectorySeparator(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        var archive = Path.Combine(profile, "Mods", "sample.ts4script");

        Assert.AreEqual(@"'%USERPROFILE%' or '%USERPROFILE%\Mods" + Path.DirectorySeparatorChar + "sample.ts4script'",
            GameLogAnalyzer.RedactUserPaths($"'{profile}' or '{archive}'"));
    }

    [TestMethod]
    [Timeout(30_000)]
    public void ReadsStackFrameWithVeryLongPathInLinearTime()
    {
        using var temp = new TempDirectory();
        var mods = temp.CreateDirectory("Mods");
        WriteScript(mods, "first.ts4script", "addon/utils.pyc");
        var folders = string.Concat(Enumerable.Repeat("a/", 1_000_000));
        WriteLog(temp, "lastException.txt", Report($"ValueError: invalid value\n  File \"{folders}addon/utils.py\", line 1"));

        var frame = GameLogAnalyzer.Analyze(temp.Path, mods).Clues.Single().Occurrences.Single().Frames.Single();

        StringAssert.EndsWith(frame.ScriptMods.Single(), "first.ts4script");
    }

    [TestMethod]
    [Timeout(30_000)]
    public void ReadsReportWithDeeplyNestedElementsInLinearTime()
    {
        using var temp = new TempDirectory();
        const int depth = 300_000;
        temp.WriteFile("lastException.txt", "<root><report><extra>" + string.Concat(Enumerable.Repeat("<a>", depth))
            + string.Concat(Enumerable.Repeat("</a>", depth)) + "</extra><desyncdata>Unsupported wording</desyncdata></report></root>");

        var report = GameLogAnalyzer.Analyze(temp.Path);

        Assert.AreEqual(GameLogFileStatus.Read, report.Files.Single().Status);
        Assert.AreEqual("Unsupported wording", report.Clues.Single().FirstLine);
    }

    [TestMethod]
    public void ReadsFirstFieldTextIncludingNestedElementsAndCData()
    {
        using var temp = new TempDirectory();
        temp.WriteFile("lastUIException.txt", "<root><report xmlns:x=\"urn:x\"><x:desyncdata>other</x:desyncdata>"
            + "<extra><desyncdata>nested field</desyncdata></extra>"
            + "<desyncdata>Type<b>Error<i>:</i></b><!-- note --><![CDATA[ a < b]]> <b> </b>end</desyncdata>"
            + "<desyncdata>second</desyncdata><categoryid/></report><report/></root>");

        var occurrences = GameLogAnalyzer.Analyze(temp.Path).UiClues.SelectMany(clue => clue.Occurrences).ToArray();

        CollectionAssert.AreEquivalent(new[] { "TypeError: a < b  end", "" },
            occurrences.Select(item => item.OriginalText).ToArray());
    }

    private static XElement Report(string data, string time = "2026-01-01 13:00:00", string? category = null) =>
        new("report", new XElement("createtime", time),
            new XElement("buildsignature", "Local.Sample.Sample.1.126.73.1030-1.200.000.714.Release"),
            category is null ? null : new XElement("categoryid", category), new XElement("desyncdata", data));

    private static void WriteLog(TempDirectory temp, string fileName, params XElement[] children) =>
        temp.WriteFile(fileName, new XElement("root", children).ToString());

    private static void WriteScript(string mods, string archive, params string[] entries)
    {
        using var stream = File.Create(Path.Combine(mods, archive));
        using var zip = new ZipArchive(stream, ZipArchiveMode.Create);
        foreach (var entry in entries)
            zip.CreateEntry(entry);
    }
}
