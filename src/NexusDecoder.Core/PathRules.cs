namespace NexusDecoder.Core;

internal static class PathRules
{
    private static readonly string[] ModDirectories =
    [
        "archive/pc/mod", "mods", "r6/scripts", "r6/tweaks", "r6/config", "red4ext", "bin/x64/plugins", "engine/config",
    ];

    private static readonly HashSet<string> LoaderFiles = new(StringComparer.OrdinalIgnoreCase)
    {
        "bin/x64/dinput8.dll", "bin/x64/dxgi.dll", "bin/x64/version.dll", "bin/x64/winmm.dll",
        // Cyber Engine Tweaks ships these files alongside its loader.
        "bin/x64/global.ini", "bin/x64/LICENSE",
    };

    private static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9", "COM¹", "COM²", "COM³", "LPT¹", "LPT²", "LPT³",
    };

    internal static string NormalizeRelative(string path)
    {
        var normalized = path.Replace('\\', '/');
        foreach (var part in normalized.Split('/'))
        {
            if (part.Length == 0 || part is "." or ".." || part.EndsWith(' ') || part.EndsWith('.') ||
                part.Any(character => char.IsControl(character) || "<>:\"|?*".Contains(character)) ||
                ReservedNames.Contains(part.Split('.', 2)[0].TrimEnd()))
                throw new InvalidDataException($"Niedozwolona ścieżka: {path}");
        }
        return normalized;
    }

    internal static string? SuggestDestination(string archiveName)
    {
        string name;
        try { name = NormalizeRelative(archiveName); }
        catch (InvalidDataException) { return null; }
        if (IsModPath(name)) return name;

        // An author's name or archive title can wrap a normal game-relative mod layout.
        var firstSeparator = name.IndexOf('/');
        return firstSeparator >= 0 && IsModPath(name[(firstSeparator + 1)..]) ? name[(firstSeparator + 1)..] : null;
    }

    internal static string InstallPath(string path)
    {
        var normalized = NormalizeRelative(path);
        if (!IsModPath(normalized)) throw new InvalidDataException($"Ścieżka jest poza obsługiwanymi katalogami modów: {path}");
        return normalized;
    }

    private static bool IsModPath(string path) => LoaderFiles.Contains(path) ||
        ModDirectories.Any(directory => path.StartsWith(directory + "/", StringComparison.OrdinalIgnoreCase));

    internal static string UnderRoot(string root, string relativePath)
    {
        RequireOrdinaryDirectory(root);
        var parts = NormalizeRelative(relativePath).Split('/');
        var current = root;
        for (var index = 0; index < parts.Length; index++)
        {
            current = Path.Combine(current, parts[index]);
            var attributes = GetAttributes(current);
            if (attributes?.HasFlag(FileAttributes.ReparsePoint) == true)
                throw new IOException($"Ścieżka wskazuje na dowiązanie lub punkt ponownej analizy: {current}");
            if (index < parts.Length - 1 && attributes.HasValue && !attributes.Value.HasFlag(FileAttributes.Directory))
                throw new IOException($"Plik blokuje katalog docelowy: {current}");
        }
        return current;
    }

    internal static FileAttributes? GetAttributes(string path)
    {
        try { return File.GetAttributes(path); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    internal static void RequireOrdinaryDirectory(string directory)
    {
        var attributes = GetAttributes(directory);
        if (attributes?.HasFlag(FileAttributes.Directory) != true || attributes.Value.HasFlag(FileAttributes.ReparsePoint))
            throw new IOException($"Wybierz istniejący katalog bez dowiązania: {directory}");
    }

    internal static HashSet<string> ConflictingPaths(IEnumerable<string> paths)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var conflicts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in paths)
        {
            if (!names.Add(path)) conflicts.Add(path);
        }
        foreach (var path in names)
        {
            for (var index = path.IndexOf('/'); index >= 0; index = path.IndexOf('/', index + 1))
            {
                var parent = path[..index];
                if (!names.Contains(parent)) continue;
                conflicts.Add(parent);
                conflicts.Add(path);
            }
        }
        return conflicts;
    }
}
