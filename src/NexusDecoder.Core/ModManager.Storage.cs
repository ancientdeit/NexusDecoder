using System.Text.Json;

namespace NexusDecoder.Core;

public sealed partial class ModManager
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private sealed record Registry(Guid Revision, List<InstalledMod> Mods);
    private sealed record FileChange(string RelativePath, string? BeforeHash, string? AfterHash);
    private sealed record PendingOperation(Guid ModId, bool Removing, IReadOnlyList<FileChange> Files)
    {
        public Guid Revision { get; init; }
        public Guid PreviousRevision { get; init; }
    }

    private string RegistryPath => Path.Combine(_state, "installed.json");
    private string PendingPath => Path.Combine(_state, "pending.json");

    private FileStream Lock()
    {
        Directory.CreateDirectory(_state);
        try { return new FileStream(Path.Combine(_state, "lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException exception)
        {
            throw new IOException("Katalog stanu jest zablokowany. Zamknij inne okno NexusDecoder i spróbuj ponownie.", exception);
        }
    }

    private Registry LoadState()
    {
        if (!File.Exists(RegistryPath)) return new Registry(Guid.Empty, []);
        var registry = ReadJson<Registry>(RegistryPath);
        if (registry.Mods is null || registry.Mods.Any(mod => mod is null || mod.Id == Guid.Empty || mod.Files is null) ||
            registry.Mods.Select(mod => mod.Id).Distinct().Count() != registry.Mods.Count)
            throw new InvalidDataException("Rejestr modów NexusDecoder jest niekompletny.");
        var paths = registry.Mods.SelectMany(mod => mod.Files.Select(file => PathRules.InstallPath(file.RelativePath)));
        if (PathRules.ConflictingPaths(paths).Count != 0)
            throw new InvalidDataException("Rejestr modów NexusDecoder zawiera sprzeczne ścieżki.");
        return registry;
    }

    private void Execute(PendingOperation pending, Registry before, List<InstalledMod> after)
    {
        pending = pending with { Revision = Guid.NewGuid(), PreviousRevision = before.Revision };
        ValidateChanges(pending, rollback: false);
        WriteJson(PendingPath, pending);
        try
        {
            ApplyChanges(pending, rollback: false);
            WriteJson(RegistryPath, new Registry(pending.Revision, after));
        }
        catch (Exception operationError)
        {
            try { Recover(LoadState()); }
            catch (Exception recoveryError)
            {
                throw new IOException($"Operacja i automatyczne cofnięcie zostały przerwane. Kopie pozostały w {_state}.",
                    new AggregateException(operationError, recoveryError));
            }
            throw;
        }
        Finish(pending, committed: true);
    }

    private void Recover(Registry registry)
    {
        if (!File.Exists(PendingPath)) return;
        var pending = ReadJson<PendingOperation>(PendingPath);
        if (pending.ModId == Guid.Empty || pending.Revision == Guid.Empty || pending.Files is null || pending.Files.Count == 0)
            throw new InvalidDataException($"Dziennik operacji jest niekompletny. Zachowaj pliki z {_state}.");
        var committed = registry.Revision == pending.Revision;
        if (!committed)
        {
            if (registry.Revision != pending.PreviousRevision)
                throw new InvalidDataException($"Dziennik operacji i rejestr mają różne wersje. Zachowaj pliki z {_state}.");
            ValidateChanges(pending, rollback: true);
            ApplyChanges(pending, rollback: true);
        }
        Finish(pending, committed);
    }

    private void Finish(PendingOperation pending, bool committed)
    {
        File.Delete(PendingPath);
        if (pending.Removing == committed) TryDelete(ModDirectory(pending.ModId));
        else TryDelete(Path.Combine(ModDirectory(pending.ModId), "staged"));
    }

    private void ValidateChanges(PendingOperation pending, bool rollback)
    {
        var paths = pending.Files.Select(file => PathRules.InstallPath(file.RelativePath));
        if (PathRules.ConflictingPaths(paths).Count != 0) throw new InvalidDataException("Operacja zawiera sprzeczne ścieżki.");
        for (var index = 0; index < pending.Files.Count; index++)
        {
            var change = pending.Files[index];
            var destination = GameFile(change.RelativePath);
            var current = DigestIfPresent(destination);
            var expected = rollback ? change.AfterHash : change.BeforeHash;
            var next = rollback ? change.BeforeHash : change.AfterHash;
            if (rollback && current == next) continue;
            if (current != expected) throw Changed(change.RelativePath);
            if (next is not null) RequireDigest(Source(pending, index, rollback), next);
        }
    }

    private void ApplyChanges(PendingOperation pending, bool rollback)
    {
        for (var index = 0; index < pending.Files.Count; index++)
        {
            var change = pending.Files[index];
            var destination = GameFile(change.RelativePath);
            var expected = rollback ? change.AfterHash : change.BeforeHash;
            var next = rollback ? change.BeforeHash : change.AfterHash;
            var current = DigestIfPresent(destination);
            if ((rollback && current == next) || (current == expected && current == next)) continue;
            if (current != expected) throw Changed(change.RelativePath);
            if (next is null)
            {
                File.Delete(destination);
                continue;
            }

            var parent = Path.GetDirectoryName(destination)!;
            Directory.CreateDirectory(parent);
            var temporary = Path.Combine(parent, $".nexusdecoder-{Guid.NewGuid():N}.tmp");
            try
            {
                var source = Source(pending, index, rollback);
                NxArchive.RequireSpace(parent, new FileInfo(source).Length);
                File.Copy(source, temporary);
                RequireDigest(temporary, next);
                destination = GameFile(change.RelativePath);
                if (DigestIfPresent(destination) != expected) throw Changed(change.RelativePath);
                File.Move(temporary, destination, overwrite: expected is not null);
            }
            finally { File.Delete(temporary); }
        }
    }

    private string Source(PendingOperation pending, int index, bool rollback) => pending.Removing != rollback
        ? OriginalFile(pending.ModId, index)
        : StagedFile(pending.ModId, index);

    private static IOException Changed(string relativePath) => new($"Plik zmienił się podczas operacji: {relativePath}. Sprawdź stan gry i ponów próbę.");

    private static T ReadJson<T>(string path)
    {
        using var stream = File.OpenRead(path);
        return JsonSerializer.Deserialize<T>(stream, JsonOptions) ?? throw new InvalidDataException($"Plik stanu jest pusty: {path}");
    }

    private static void WriteJson<T>(string path, T value)
    {
        var temporary = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, value, JsonOptions);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, path, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }

    private static void TryDelete(string directory)
    {
        try { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
        catch (IOException) { /* Staged data can be removed after the process holding it closes. */ }
        catch (UnauthorizedAccessException) { }
    }
}
