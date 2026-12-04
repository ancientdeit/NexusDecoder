using System.Security.Cryptography;
using System.Text;

namespace NexusDecoder.Core;

public sealed partial class ModManager
{
    private readonly string _game;
    private readonly string _state;

    public ModManager(string gameDirectory, string? stateRoot = null)
    {
        _game = Path.TrimEndingDirectorySeparator(Path.GetFullPath(gameDirectory));
        var executable = PathRules.UnderRoot(_game, "bin/x64/Cyberpunk2077.exe");
        if (!File.Exists(executable)) throw new DirectoryNotFoundException("Wybierz główny katalog Cyberpunk 2077, który zawiera bin/x64/Cyberpunk2077.exe.");
        stateRoot ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NexusDecoder");
        var identity = OperatingSystem.IsWindows() ? _game.ToUpperInvariant() : _game;
        var profile = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
        _state = Path.Combine(Path.GetFullPath(stateRoot), "games", profile);
    }

    public IReadOnlyList<InstalledMod> List()
    {
        using var locked = Lock();
        var registry = LoadState();
        Recover(registry);
        return registry.Mods;
    }

    public InstallPlan Preview(string archivePath, IReadOnlyDictionary<int, string>? destinations = null,
        bool skipUnmapped = false, IReadOnlyList<ArchiveEntry>? expectedArchive = null)
    {
        using var locked = Lock();
        if (File.Exists(PendingPath)) throw new IOException("Wykryto przerwaną operację. Najpierw odśwież listę zainstalowanych modów.");
        return Plan(ReadArchive(archivePath, expectedArchive), destinations, LoadState().Mods, skipUnmapped);
    }

    public InstalledMod Install(string modName, string archivePath, IReadOnlyDictionary<int, string>? destinations = null,
        bool replaceExisting = false, bool skipUnmapped = false, IReadOnlySet<string>? approvedReplacements = null,
        IReadOnlyList<ArchiveEntry>? expectedArchive = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modName);
        using var locked = Lock();
        var registry = LoadState();
        Recover(registry);
        var mods = registry.Mods;
        var entries = ReadArchive(archivePath, expectedArchive);
        var plan = Plan(entries, destinations, mods, skipUnmapped);
        if (!plan.CanInstall) throw new InvalidOperationException(plan.Files.FirstOrDefault(file => file.Conflict is not null)?.Conflict ??
            "Ustal przynajmniej jedną poprawną ścieżkę i rozwiąż konflikty z podglądu.");
        if (plan.Files.Any(file => file.WillReplace && (!replaceExisting ||
            (approvedReplacements is not null && !approvedReplacements.Contains(file.RelativePath!)))))
            throw new InvalidOperationException("Instalacja zastąpi istniejące pliki. Potwierdź zastąpienie po sprawdzeniu podglądu.");

        var files = plan.Files.Where(file => file.RelativePath is not null).ToArray();
        var id = Guid.NewGuid();
        var directory = ModDirectory(id);
        Directory.CreateDirectory(directory);
        try
        {
            var outputs = files.Select((file, index) => (file.Index, Target: StagedFile(id, index)))
                .ToDictionary(output => output.Index, output => output.Target);
            NxArchive.Extract(archivePath, entries, outputs, directory);

            var installedFiles = new List<InstalledFile>(files.Length);
            var changes = new List<FileChange>(files.Length);
            for (var index = 0; index < files.Length; index++)
            {
                var file = files[index];
                var relativePath = file.RelativePath!;
                var destination = GameFile(relativePath);
                var installedHash = Digest(StagedFile(id, index));
                string? originalHash = null;
                if (PathRules.GetAttributes(destination).HasValue)
                {
                    if (!file.WillReplace || !replaceExisting)
                        throw new IOException($"Plik pojawił się po podglądzie: {relativePath}. Sprawdź aktualny podgląd.");
                    var original = OriginalFile(id, index);
                    Directory.CreateDirectory(Path.GetDirectoryName(original)!);
                    NxArchive.RequireSpace(directory, new FileInfo(destination).Length);
                    File.Copy(destination, original);
                    originalHash = Digest(original);
                }
                installedFiles.Add(new InstalledFile(relativePath, installedHash, originalHash));
                changes.Add(new FileChange(relativePath, originalHash, installedHash));
            }

            var mod = new InstalledMod(id, modName.Trim(), DateTimeOffset.UtcNow, installedFiles);
            Execute(new PendingOperation(id, Removing: false, changes), registry, [.. mods, mod]);
            return mod;
        }
        finally
        {
            if (!File.Exists(PendingPath) && !LoadState().Mods.Any(mod => mod.Id == id)) TryDelete(directory);
        }
    }

    public void Uninstall(Guid modId)
    {
        using var locked = Lock();
        var registry = LoadState();
        Recover(registry);
        var mods = registry.Mods;
        var mod = mods.SingleOrDefault(entry => entry.Id == modId) ?? throw new InvalidOperationException("Tego moda nie ma na liście instalacji.");
        var changes = new List<FileChange>(mod.Files.Count);
        for (var index = 0; index < mod.Files.Count; index++)
        {
            var file = mod.Files[index];
            var destination = GameFile(file.RelativePath);
            var current = DigestIfPresent(destination);
            if (current is not null && current != file.InstalledHash)
                throw new IOException($"Plik zmienił się po instalacji: {file.RelativePath}. Zachowaj jego kopię poza grą przed ponowną próbą.");
            if (file.OriginalHash is not null) RequireDigest(OriginalFile(modId, index), file.OriginalHash);
            changes.Add(new FileChange(file.RelativePath, current, file.OriginalHash));
        }

        var staging = Path.Combine(ModDirectory(modId), "staged");
        try
        {
            Directory.CreateDirectory(staging);
            for (var index = 0; index < changes.Count; index++)
            {
                var change = changes[index];
                if (change.BeforeHash is null) continue;
                var destination = GameFile(change.RelativePath);
                NxArchive.RequireSpace(staging, new FileInfo(destination).Length);
                File.Copy(destination, StagedFile(modId, index), overwrite: true);
                RequireDigest(StagedFile(modId, index), change.BeforeHash);
            }
            Execute(new PendingOperation(modId, Removing: true, changes), registry, mods.Where(entry => entry.Id != modId).ToList());
        }
        finally
        {
            if (!File.Exists(PendingPath)) TryDelete(staging);
        }
    }

    private static ArchiveEntry[] ReadArchive(string archivePath, IReadOnlyList<ArchiveEntry>? expected)
    {
        var entries = NxArchive.Inspect(archivePath);
        if (expected is not null && !entries.SequenceEqual(expected))
            throw new IOException("Archiwum zmieniło się od otwarcia. Otwórz je ponownie przed przypisaniem ścieżek.");
        return entries;
    }

    private InstallPlan Plan(ArchiveEntry[] entries, IReadOnlyDictionary<int, string>? destinations, List<InstalledMod> mods, bool skipUnmapped)
    {
        if (destinations is not null && destinations.Keys.Any(index => index < 0 || index >= entries.Length))
            throw new InvalidDataException("Mapa ścieżek odwołuje się do pliku spoza archiwum.");

        var owned = mods.SelectMany(mod => mod.Files.Select(file => (file.RelativePath, mod.Name)))
            .ToDictionary(file => file.RelativePath, file => file.Name, StringComparer.OrdinalIgnoreCase);
        var files = new List<PlannedFile>(entries.Length);
        foreach (var entry in entries)
        {
            var relativePath = destinations is not null && destinations.TryGetValue(entry.Index, out var custom)
                ? custom : PathRules.SuggestDestination(entry.Name);
            if (string.IsNullOrWhiteSpace(relativePath))
            {
                files.Add(new PlannedFile(entry.Index, entry.Name, null, entry.Size, false,
                    skipUnmapped ? null : "Brak ścieżki instalacji. Wczytaj mapę, wpisz ścieżkę lub pomiń plik."));
                continue;
            }

            var willReplace = false;
            string? conflict = null;
            try
            {
                relativePath = PathRules.InstallPath(relativePath);
                var destination = GameFile(relativePath);
                if (owned.TryGetValue(relativePath, out var owner)) conflict = $"Ścieżka należy do zainstalowanego moda {owner}: {relativePath}";
                else if (Directory.Exists(destination)) conflict = $"Pod tą ścieżką istnieje katalog: {relativePath}";
                else willReplace = File.Exists(destination);
            }
            catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                conflict = exception.Message;
            }
            files.Add(new PlannedFile(entry.Index, entry.Name, relativePath, entry.Size, willReplace, conflict));
        }

        var conflictingPaths = PathRules.ConflictingPaths(owned.Keys.Concat(files
            .Where(file => file.Conflict is null && file.RelativePath is not null).Select(file => file.RelativePath!)));
        if (conflictingPaths.Count != 0)
        {
            for (var index = 0; index < files.Count; index++)
            {
                var file = files[index];
                if (file.RelativePath is not null && conflictingPaths.Contains(file.RelativePath))
                    files[index] = file with { Conflict = $"Kilka wpisów wskazuje ten sam plik lub katalog: {file.RelativePath}" };
            }
        }
        return new InstallPlan(files, files.Any(file => file.RelativePath is not null) && files.All(file => file.Conflict is null));
    }

    private string GameFile(string relativePath) => PathRules.UnderRoot(_game, PathRules.InstallPath(relativePath));

    private string ModDirectory(Guid id) => Path.Combine(_state, "mods", id.ToString("N"));
    private string StagedFile(Guid id, int index) => Path.Combine(ModDirectory(id), "staged", index.ToString());
    private string OriginalFile(Guid id, int index) => Path.Combine(ModDirectory(id), "originals", index.ToString());

    private static string Digest(string file)
    {
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    private static string? DigestIfPresent(string file) => PathRules.GetAttributes(file) is null ? null : Digest(file);

    private static void RequireDigest(string file, string expected)
    {
        if (DigestIfPresent(file) != expected) throw new IOException($"Brak prawidłowej kopii odzyskiwania: {file}");
    }
}
