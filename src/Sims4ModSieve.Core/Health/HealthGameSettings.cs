using System.Text;

namespace Sims4ModSieve.Core.Health;

internal enum ResourceConfig { NoFinding, Missing, NoPackageRule, Unavailable }
internal enum ModEnablement { NoFinding, ModsDisabled, ScriptsDisabled, Unavailable }

public static class HealthGameSettings
{
    public static HealthEnvironmentSnapshot Read(string modsRoot, IReadOnlyList<string> roots, bool available)
    {
        long? cacheSize = null;
        var cacheUnavailable = false;
        if (Path.GetDirectoryName(modsRoot) is { } parent)
        {
            try
            {
                var cachePath = Path.Combine(parent, "localthumbcache.package");
                if ((File.GetAttributes(cachePath) & FileAttributes.Directory) != 0) cacheUnavailable = true;
                else cacheSize = new FileInfo(cachePath).Length;
            }
            catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException) { }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            { cacheUnavailable = true; }
        }
        return new(roots, available, cacheSize, cacheUnavailable)
        {
            Config = ReadConfig(Path.Combine(modsRoot, "Resource.cfg")),
            Enablement = Path.GetDirectoryName(modsRoot) is { } folder
                ? ReadOptions(Path.Combine(folder, "Options.ini")) : ModEnablement.NoFinding,
        };
    }

    private static ModEnablement ReadOptions(string path)
    {
        var text = ReadText(path, out var missing);
        if (text is null) return missing ? ModEnablement.NoFinding : ModEnablement.Unavailable;
        var inOptions = false;
        string? disabled = null, scripts = null;
        foreach (var raw in text.AsSpan().EnumerateLines())
        {
            var line = raw.Trim();
            if (line.StartsWith("["))
            {
                inOptions = line.Equals("[options]", StringComparison.OrdinalIgnoreCase);
                continue;
            }
            var split = line.IndexOf('=');
            if (!inOptions || split <= 0) continue;
            var key = line[..split].Trim();
            if (key.Equals("modsdisabled", StringComparison.OrdinalIgnoreCase)) disabled = line[(split + 1)..].Trim().ToString();
            if (key.Equals("scriptmodsenabled", StringComparison.OrdinalIgnoreCase)) scripts = line[(split + 1)..].Trim().ToString();
        }
        if (disabled == "1") return ModEnablement.ModsDisabled;
        return disabled == "0" && scripts == "0" ? ModEnablement.ScriptsDisabled : ModEnablement.NoFinding;
    }

    private static ResourceConfig ReadConfig(string path)
    {
        var text = ReadText(path, out var missing);
        if (text is null) return missing ? ResourceConfig.Missing : ResourceConfig.Unavailable;
        foreach (var raw in text.AsSpan().EnumerateLines())
        {
            var line = raw.Trim();
            var split = line.IndexOfAny(' ', '\t');
            if (split <= 0 || !line[..split].Equals("PackedFile", StringComparison.OrdinalIgnoreCase)) continue;
            var pattern = line[split..].Trim();
            var comment = pattern.IndexOfAny('#', ';');
            if (comment >= 0) pattern = pattern[..comment].TrimEnd();
            var slashComment = pattern.IndexOf("//", StringComparison.Ordinal);
            if (slashComment >= 0) pattern = pattern[..slashComment].TrimEnd();
            if (pattern.Length >= 2 && pattern[0] == '"' && pattern[^1] == '"') pattern = pattern[1..^1];
            var name = pattern[(pattern.LastIndexOfAny('/', '\\') + 1)..];
            if (name.Length > ".package".Length && name.EndsWith(".package", StringComparison.OrdinalIgnoreCase)
                && !pattern.ContainsAny("<>\"|".AsSpan()))
                return ResourceConfig.NoFinding;
        }
        return ResourceConfig.NoPackageRule;
    }

    private static string? ReadText(string path, out bool missing)
    {
        missing = false;
        const int limit = 1024 * 1024;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var length = stream.Length;
            if (length > limit) return null;
            var bytes = new byte[length];
            stream.ReadExactly(bytes);
            if (stream.ReadByte() != -1 || bytes.AsSpan().Contains((byte)0)) return null;
            return new UTF8Encoding(false, true).GetString(bytes).TrimStart('\uFEFF');
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        { missing = true; return null; }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or System.Security.SecurityException or DecoderFallbackException)
        { return null; }
    }
}
