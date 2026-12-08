using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Sims4ModSieve.Core.Tests;
using Sims4ModSieve.Core.Tests.Packages;

namespace Sims4ModSieve.Desktop.Tests;

[TestClass]
public sealed class CliProcessEndToEndTests
{
    [TestMethod]
    public async Task ScanReportDisableRestoreAndAnalyzeLogsAcrossProcesses()
    {
        using var temp = new TempDirectory();
        var mods = temp.CreateDirectory("游戏 Mods");
        var data = temp.CreateDirectory("CLI data");
        temp.WriteFile("CLI data/duplicate-settings.json", """{"ModsRoot":null,"Sources":[],"UseGameBaseInfo":false}""");
        var content = new DbpfFixtureBuilder().AddContent([1, 2, 3], instanceLo: 1).Build();
        var first = temp.WriteBytes("游戏 Mods/原件.package", content);
        var copy = temp.WriteBytes("游戏 Mods/副本.package", content);
        var uniqueContent = new DbpfFixtureBuilder().AddContent([4, 5], instanceLo: 2).Build();
        var unique = temp.WriteBytes("游戏 Mods/其他.package", uniqueContent);

        var config = await RunAsync(temp.Path, data, "config", "set-mods", mods);
        Assert.AreEqual(0, config.ExitCode, config.ToString());
        Assert.IsTrue(File.Exists(Path.Combine(data, "duplicate-settings.json")), config.ToString());

        var reportPath = Path.Combine(temp.Path, "duplicates.json");
        var scan = await RunAsync(temp.Path, data, "scan-duplicates", "--json", reportPath);
        Assert.AreEqual(1, scan.ExitCode, scan.ToString());
        Assert.IsTrue(File.Exists(reportPath), scan.ToString());
        using var report = ParseJson(File.ReadAllText(reportPath), scan);
        var root = report.RootElement;
        Assert.AreEqual("settings", root.GetProperty("sourceOrigin").GetString(), scan.ToString());
        Assert.AreEqual(mods, root.GetProperty("sources")[0].GetProperty("path").GetString(), scan.ToString());
        Assert.AreEqual(0, root.GetProperty("issueCount").GetInt32(), scan.ToString());
        Assert.AreEqual(1, root.GetProperty("groupCount").GetInt32(), scan.ToString());
        var duplicate = root.GetProperty("groups").EnumerateArray().Single();
        Assert.AreEqual("duplicate", duplicate.GetProperty("kind").GetString(), scan.ToString());
        CollectionAssert.AreEquivalent(new[] { first, copy }, duplicate.GetProperty("files").EnumerateArray()
            .Select(file => file.GetProperty("path").GetString()).ToArray(), scan.ToString());
        var hash = Convert.ToHexString(SHA256.HashData(content));
        foreach (var file in duplicate.GetProperty("files").EnumerateArray())
            Assert.AreEqual(hash, file.GetProperty("sha256").GetString(), true, scan.ToString());
        Assert.IsTrue(File.Exists(Path.Combine(data, "cache", "sha256.sqlite3")), scan.ToString());
        var target = duplicate.GetProperty("suggestedDeletePaths").EnumerateArray().Single().GetString()!;
        Assert.IsTrue(target == first || target == copy, scan.ToString());
        var kept = target == first ? copy : first;

        var disable = await RunAsync(temp.Path, data, "disable", "--path", target, "--apply", "--json", "-");
        AssertCompleted(disable, "disable", target);
        Assert.IsFalse(File.Exists(target), disable.ToString());
        Assert.IsTrue(File.Exists(target + ".off"), disable.ToString());
        CollectionAssert.AreEqual(content, File.ReadAllBytes(target + ".off"), disable.ToString());
        Assert.IsTrue(File.Exists(Path.Combine(data, "disabled-mods.json")), disable.ToString());

        var list = await RunAsync(temp.Path, data, "list-disabled", "--json", "-");
        Assert.AreEqual(0, list.ExitCode, list.ToString());
        using var listed = ParseJson(list.Output, list);
        var disabled = listed.RootElement.GetProperty("files").EnumerateArray().Single();
        Assert.AreEqual(target + ".off", disabled.GetProperty("path").GetString(), list.ToString());
        Assert.AreEqual("sieve", disabled.GetProperty("source").GetString(), list.ToString());

        var restore = await RunAsync(temp.Path, data, "restore", "--path", target + ".off", "--apply", "--json", "-");
        AssertCompleted(restore, "restore", target + ".off");
        Assert.IsFalse(File.Exists(target + ".off"), restore.ToString());
        CollectionAssert.AreEqual(content, File.ReadAllBytes(target), restore.ToString());
        CollectionAssert.AreEqual(content, File.ReadAllBytes(kept), restore.ToString());
        CollectionAssert.AreEqual(uniqueContent, File.ReadAllBytes(unique), restore.ToString());
        var restoredList = await RunAsync(temp.Path, data, "list-disabled", "--json", "-");
        Assert.AreEqual(0, restoredList.ExitCode, restoredList.ToString());
        using var restored = ParseJson(restoredList.Output, restoredList);
        Assert.AreEqual(0, restored.RootElement.GetProperty("files").GetArrayLength(), restoredList.ToString());
        var operations = File.ReadAllLines(Path.Combine(data, "cli-file-operations.jsonl"));
        CollectionAssert.AreEqual(new[] { "disable", "restore" }, operations.Select(line =>
        {
            using var operation = ParseJson(line, restore);
            Assert.AreEqual("completed", operation.RootElement.GetProperty("result").GetString(), restore.ToString());
            return operation.RootElement.GetProperty("command").GetString();
        }).ToArray(), restore.ToString());

        var logs = temp.CreateDirectory("游戏 logs");
        const string logContent = """
            <root><report><desyncdata>Exception in Sim Timeline: (ValueError: process sample)
              File "build/addon/utils.py", line 2
            </desyncdata></report></root>
            """;
        var log = temp.WriteFile("游戏 logs/lastException.txt", logContent);
        var script = Path.Combine(mods, "线索.ts4script");
        using (var archive = ZipFile.Open(script, ZipArchiveMode.Create))
            archive.CreateEntry("addon/utils.pyc");
        var scriptContent = File.ReadAllBytes(script);

        var analyze = await RunAsync(temp.Path, data, "analyze-logs", "--logs-root", logs, "--json", "-");
        Assert.AreEqual(0, analyze.ExitCode, analyze.ToString());
        using var analysis = ParseJson(analyze.Output, analyze);
        var analysisRoot = analysis.RootElement;
        Assert.AreEqual(1, analysisRoot.GetProperty("gameReportCount").GetInt32(), analyze.ToString());
        Assert.AreEqual(0, analysisRoot.GetProperty("incompleteFileCount").GetInt32(), analyze.ToString());
        Assert.AreEqual(1, analysisRoot.GetProperty("scriptArchivesRead").GetInt32(), analyze.ToString());
        var clue = analysisRoot.GetProperty("clues").EnumerateArray().Single();
        Assert.AreEqual("timeline", clue.GetProperty("kind").GetString(), analyze.ToString());
        Assert.AreEqual("ValueError", clue.GetProperty("exceptionType").GetString(), analyze.ToString());
        var frame = clue.GetProperty("occurrences")[0].GetProperty("frames").EnumerateArray().Single();
        Assert.AreEqual("build/addon/utils.py", frame.GetProperty("path").GetString(), analyze.ToString());
        StringAssert.EndsWith(frame.GetProperty("scriptMods").EnumerateArray().Single().GetString(), "线索.ts4script", analyze.ToString());
        Assert.IsTrue(frame.GetProperty("isClosest").GetBoolean(), analyze.ToString());
        Assert.AreEqual(logContent, File.ReadAllText(log), analyze.ToString());
        CollectionAssert.AreEqual(scriptContent, File.ReadAllBytes(script), analyze.ToString());
    }

    private static void AssertCompleted(ProcessResult result, string command, string path)
    {
        Assert.AreEqual(0, result.ExitCode, result.ToString());
        using var json = ParseJson(result.Output, result);
        var root = json.RootElement;
        Assert.AreEqual(command, root.GetProperty("command").GetString(), result.ToString());
        Assert.IsTrue(root.GetProperty("apply").GetBoolean(), result.ToString());
        Assert.AreEqual(0, root.GetProperty("errors").GetArrayLength(), result.ToString());
        var file = root.GetProperty("files").EnumerateArray().Single();
        Assert.AreEqual(path, file.GetProperty("path").GetString(), result.ToString());
        Assert.AreEqual("completed", file.GetProperty("status").GetString(), result.ToString());
    }

    private static JsonDocument ParseJson(string text, ProcessResult result)
    {
        try { return JsonDocument.Parse(text); }
        catch (JsonException exception) { throw new AssertFailedException($"Invalid JSON.\n{result}", exception); }
    }

    private static async Task<ProcessResult> RunAsync(string workingDirectory, string dataDirectory, params string[] args)
    {
        var executable = Path.Combine(AppContext.BaseDirectory, "Sims4ModSieve.Cli.exe");
        Assert.IsTrue(File.Exists(executable), $"CLI executable missing from test build output: {executable}");
        var start = new ProcessStartInfo(executable)
        {
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        start.Environment["SIMS4_MOD_SIEVE_DATA_DIR"] = dataDirectory;
        start.Environment["TEMP"] = workingDirectory;
        start.Environment["TMP"] = workingDirectory;
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        try
        {
            await Task.WhenAll(process.WaitForExitAsync(), output, error).WaitAsync(TimeSpan.FromSeconds(60));
        }
        catch (TimeoutException)
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync();
            Assert.Fail($"CLI timed out after 60 seconds.\n{new ProcessResult(args, process.ExitCode, await output, await error)}");
        }
        return new(args, process.ExitCode, await output, await error);
    }

    private sealed record ProcessResult(string[] Arguments, int ExitCode, string Output, string Error)
    {
        public override string ToString() => $"CLI {string.Join(' ', Arguments)}\nExit code: {ExitCode}\nstdout:\n{Output}\nstderr:\n{Error}";
    }
}
