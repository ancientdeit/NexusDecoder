using System.IO.Hashing;
using System.Runtime.InteropServices;
using System.Text.Json;
using NexusMods.Archives.Nx.FileProviders;
using NexusMods.Archives.Nx.Headers.Native;
using NexusMods.Archives.Nx.Interfaces;
using NexusMods.Archives.Nx.Packing.Unpack;
using NexusMods.Archives.Nx.Structs;

namespace NexusDecoder.Core;

public sealed record ArchiveEntry(int Index, string Name, long Size, bool NeedsPath)
{
    public ulong ContentHash { get; init; }
}

public static class NxArchive
{
    public static ArchiveEntry[] Inspect(string path)
    {
        using var stream = Open(path);
        return ReadEntries(new NxUnpacker(new FromStreamProvider(stream)));
    }

    /// <summary>Extracts into a fresh subfolder of the chosen directory and returns its path.</summary>
    public static string Export(string path, string directory)
    {
        var parent = Path.GetFullPath(directory);
        PathRules.RequireOrdinaryDirectory(parent);
        var exportName = $"NexusDecoder-{Guid.NewGuid():N}";
        var staging = Path.Combine(parent, "." + exportName + ".staging");
        var destination = Path.Combine(parent, exportName);
        Directory.CreateDirectory(staging);
        try
        {
            using var stream = Open(path);
            var unpacker = new NxUnpacker(new FromStreamProvider(stream));
            var entries = ReadEntries(unpacker);
            var names = new List<string>(entries.Length);
            foreach (var entry in entries)
            {
                try { names.Add(PathRules.NormalizeRelative(entry.Name)); }
                catch (InvalidDataException) { break; }
            }
            const string indexFile = "_nexusdecoder-index.json";
            if (names.Count != entries.Length || PathRules.ConflictingPaths(names.Append(indexFile)).Count != 0)
                names = entries.Select(entry => $"files/{entry.Index:D8}.bin").ToList();

            var outputs = entries.ToDictionary(entry => entry.Index, entry => PathRules.UnderRoot(staging, names[entry.Index]));
            Extract(unpacker, entries, outputs, staging);
            var index = entries.Select(entry => new { entry.Index, entry.Name, entry.Size, ExportedPath = names[entry.Index] });
            File.WriteAllText(Path.Combine(staging, indexFile), JsonSerializer.Serialize(index, new JsonSerializerOptions { WriteIndented = true }));
            Directory.Move(staging, destination);
            return destination;
        }
        finally
        {
            if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
        }
    }

    internal static void Extract(string archivePath, ArchiveEntry[] expected, IReadOnlyDictionary<int, string> outputs, string staging)
    {
        using var stream = Open(archivePath);
        var unpacker = new NxUnpacker(new FromStreamProvider(stream));
        var entries = ReadEntries(unpacker);
        if (!entries.SequenceEqual(expected)) throw new IOException("Archiwum zmieniło się po utworzeniu podglądu. Wczytaj je ponownie.");
        Extract(unpacker, entries, outputs, staging);
    }

    private static FileStream Open(string path)
    {
        var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            Span<byte> bytes = stackalloc byte[Marshal.SizeOf<NativeFileHeader>()];
            stream.ReadExactly(bytes);
            var header = MemoryMarshal.Read<NativeFileHeader>(bytes);
            if (!header.IsValidMagicHeader() || header.HeaderPageBytes < 4096 || header.HeaderPageBytes > stream.Length)
                throw new InvalidDataException("Plik nie jest poprawnym lub kompletnym archiwum NX.");
            stream.Position = 0;
            return stream;
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    private static ArchiveEntry[] ReadEntries(NxUnpacker unpacker)
    {
        var raw = unpacker.GetFileEntriesRaw();
        var entries = new ArchiveEntry[raw.Length];
        for (var index = 0; index < raw.Length; index++)
        {
            var name = unpacker.GetFilePath(raw[index]);
            entries[index] = new ArchiveEntry(index, name, checked((long)raw[index].DecompressedSize), PathRules.SuggestDestination(name) is null)
            {
                ContentHash = raw[index].Hash,
            };
        }
        return entries;
    }

    private static void Extract(NxUnpacker unpacker, ArchiveEntry[] entries, IReadOnlyDictionary<int, string> outputs, string staging)
    {
        RequireSpace(staging, outputs.Keys.Sum(index => entries[index].Size));
        var raw = unpacker.GetFileEntriesRaw();
        var providers = new List<IOutputDataProvider>(outputs.Count);
        try
        {
            foreach (var (index, destination) in outputs)
            {
                var parent = Path.GetDirectoryName(destination)!;
                Directory.CreateDirectory(parent);
                if (entries[index].Size == 0)
                {
                    using var empty = new FileStream(destination, FileMode.CreateNew);
                    continue;
                }
                providers.Add(new OutputFileProvider(parent, Path.GetFileName(destination), raw[index]));
            }
            if (providers.Count != 0) unpacker.ExtractFiles(providers.ToArray(), new UnpackerSettings());
        }
        finally
        {
            foreach (var provider in providers) provider.Dispose();
        }

        foreach (var (index, destination) in outputs)
        {
            using var input = File.OpenRead(destination);
            var hasher = new XxHash3();
            hasher.Append(input);
            if (input.Length != entries[index].Size || hasher.GetCurrentHashAsUInt64() != raw[index].Hash)
                throw new InvalidDataException($"Archiwum zawiera uszkodzone dane: {entries[index].Name}");
        }
    }

    internal static void RequireSpace(string directory, long bytes)
    {
        var root = Path.GetPathRoot(directory);
        if (root is null || root.StartsWith("\\\\", StringComparison.Ordinal)) return;
        var drive = new DriveInfo(root);
        if (drive.IsReady && drive.AvailableFreeSpace < bytes)
            throw new IOException($"Za mało wolnego miejsca na {directory}. Potrzeba {bytes:N0} bajtów.");
    }
}
