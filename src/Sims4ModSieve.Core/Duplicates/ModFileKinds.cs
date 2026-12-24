using Sims4ModSieve.Core.Conflicts;
using Sims4ModSieve.Core.Scripts;

namespace Sims4ModSieve.Core.Duplicates;

/// <summary>游戏会加载的 Mod 文件类型，不含禁用后缀。</summary>
public static class ModFileKinds
{
    public static IReadOnlyList<string> Extensions { get; } =
        [PackageConflictScanner.PackageExtension, ScriptModuleScanner.ScriptExtension];

    public static bool IsModFile(string path) => Extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);
}
