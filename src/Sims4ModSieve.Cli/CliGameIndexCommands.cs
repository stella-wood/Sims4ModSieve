using Microsoft.Data.Sqlite;
using Sims4ModSieve.Caching;
using Sims4ModSieve.Core.Settings;
using Sims4ModSieve.Packages;

namespace Sims4ModSieve.Cli;

internal static class CliGameIndexCommands
{
    internal static async Task<int> RunAsync(string command, string? gameRoot, DuplicateSettingsStore settingsStore,
        TextWriter output, CancellationToken cancellationToken)
    {
        if (command == "probe")
        {
            var (root, source) = gameRoot is null ? GamePackageInventory.FindDefaultInstallation() : (gameRoot, "手动指定（--game-root）");
            if (root is null) throw new ArgumentException("在 注册表、Steam 库文件夹、Steam 和 EA App 的常见安装位置未找到游戏。请用 --game-root <安装目录> 指定。");
            if (!GamePackageInventory.IsInstallationAvailable(root))
                throw new ArgumentException($"游戏安装目录不存在、不可访问或缺少 Data 文件夹：{root}");
            return await CliGameIndexProbe.RunAsync(root, source!, output);
        }

        var settings = settingsStore.Load();
        if (settings is { UseGameBaseInfo: false })
        {
            await output.WriteLineAsync(GameIndexStatus.NoInformation);
            return 1;
        }

        var index = new GameResourceIndex(settingsStore.DataDirectory);
        GameIndexStatus status;
        GameIndexBuildResult? result;
        try
        {
            status = index.Inspect(gameRoot ?? settings?.GameRoot,
                gameRoot is not null ? "手动指定（--game-root）" : "设置中的游戏安装位置");
            if (status.IsInstallationAvailable && status.Snapshot is null)
                await output.WriteLineAsync("第一次读取游戏本体，以后不用");
            (status, result) = await index.PrepareAsync(status, LlamaLogicPackageIndexReader.CreateDefault(), cancellationToken);
        }
        catch (SqliteException exception)
        {
            throw new IOException($"游戏本体索引建库失败：{exception.Message}", exception);
        }

        if (status.GameRoot is { } rootPath)
        {
            await output.WriteLineAsync($"游戏安装位置：{rootPath}");
            await output.WriteLineAsync($"位置来源：{status.LocationSource}");
        }
        if (result is null)
        {
            await output.WriteLineAsync(status.OfflineNotice ?? GameIndexStatus.NoInformation);
            if (status.Snapshot is { IsComplete: false }) await WriteIncompleteAsync(output);
            if (status.GameRoot is null) await output.WriteLineAsync("请用 --game-root <安装目录> 指定游戏安装位置。");
            return status.Snapshot is { IsComplete: true } ? 0 : 1;
        }

        await output.WriteLineAsync($"游戏版本：{result.Snapshot.GameVersion ?? "找不到"}");
        await output.WriteLineAsync(result.Reused ? "已使用现有快照" : "已建立快照");
        await output.WriteLineAsync($"去重后的资源键：{result.ResourceCount} 条");
        await output.WriteLineAsync($"库文件大小：{result.DatabaseBytes} 字节");
        var action = result.Reused ? "核对快照" : "建库";
        await output.WriteLineAsync(FormattableString.Invariant($"{action}耗时：{result.Elapsed.TotalSeconds:F3} 秒"));
        if (result.Snapshot.IsComplete) await output.WriteLineAsync("快照完整");
        else await WriteIncompleteAsync(output);
        foreach (var issue in result.Issues)
            await output.WriteLineAsync($"  {issue}");
        return result.Snapshot.IsComplete ? 0 : 1;
    }

    private static Task WriteIncompleteAsync(TextWriter output) =>
        output.WriteLineAsync("快照不完整，未命中时无法判断本体是否有该资源。");
}
