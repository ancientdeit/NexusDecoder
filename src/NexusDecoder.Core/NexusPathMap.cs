using System.Collections.Frozen;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace NexusDecoder.Core;

public sealed record NexusPathMapResult(IReadOnlyDictionary<int, string> Paths, IReadOnlyList<string> Warnings);

/// <summary>Resolves hash-only Nexus Mods App archive members against an explicit mapping or a loadout group listing.</summary>
public static partial class NexusPathMap
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    private sealed record JsonManifest(JsonMapping?[]? Entries);
    private sealed record JsonMapping(string? Hash, string? Path, long? Size, int? Index);
    private sealed record Mapping(ulong Hash, string Path, long? Size, int? Index);

    public static async Task<NexusPathMapResult> ReadAsync(
        string path,
        IReadOnlyList<ArchiveEntry> entries,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string text = await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
        var warnings = new List<string>();
        var unresolvedLocations = new HashSet<ulong>();
        var mappings = Path.GetExtension(path).Equals(".json", StringComparison.OrdinalIgnoreCase)
            ? ReadJson(text)
            : ReadGroupListing(text, unresolvedLocations, warnings, cancellationToken);

        var hashEntries = entries.Where(entry => entry.NeedsPath).ToDictionary(entry => entry.Index);
        var paths = new Dictionary<int, string>();
        foreach (var group in mappings.Where(mapping => mapping.Index.HasValue).GroupBy(mapping => mapping.Index!.Value))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var candidates = group.ToArray();
            if (!hashEntries.TryGetValue(group.Key, out var entry) ||
                !TryParseHash(entry.Name, out var hash) ||
                !MatchesArchiveHash(entry, hash) ||
                candidates.Any(candidate => candidate.Hash != hash || !MatchesSize(candidate, entry)))
                throw new InvalidDataException($"Mapowanie indeksu {group.Key} nie zgadza się z hashem lub rozmiarem pliku w archiwum.");

            var destinations = candidates.Select(candidate => candidate.Path).Distinct(StringComparer.Ordinal).ToArray();
            if (destinations.Length != 1)
                throw new InvalidDataException($"Mapowanie indeksu {group.Key} wskazuje kilka różnych ścieżek.");
            paths.Add(group.Key, destinations[0]);
        }

        var byHash = mappings.Where(mapping => !mapping.Index.HasValue).ToLookup(mapping => mapping.Hash);
        foreach (var (index, entry) in hashEntries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (paths.ContainsKey(index) || !TryParseHash(entry.Name, out var hash) || unresolvedLocations.Contains(hash)) continue;
            var matches = byHash[hash];
            if (!MatchesArchiveHash(entry, hash))
            {
                if (matches.Any()) warnings.Add($"Plik {index} ma nazwę {hash:X16}, która nie zgadza się z hashem zapisanym w archiwum NX.");
                continue;
            }
            var destinations = matches.Where(mapping => MatchesSize(mapping, entry))
                .Select(mapping => mapping.Path).Distinct(StringComparer.Ordinal).ToArray();
            if (destinations.Length == 1) paths.Add(index, destinations[0]);
            else if (destinations.Length > 1)
                warnings.Add($"Plik {index} ({hash:X16}) ma kilka możliwych ścieżek. Wybierz ścieżkę w JSON za pomocą pola index.");
        }

        var conflicts = PathRules.ConflictingPaths(paths.Values);
        foreach (var collision in paths.ToLookup(pair => pair.Value, StringComparer.OrdinalIgnoreCase).Where(group => conflicts.Contains(group.Key)))
        {
            warnings.Add($"Ścieżka docelowa '{collision.Key}' dla plików {string.Join(", ", collision.Select(pair => pair.Key))} koliduje z inną ścieżką. Przypisz osobne miejsca docelowe.");
            foreach (var pair in collision) paths.Remove(pair.Key);
        }

        if (paths.Count == 0 && hashEntries.Count > 0 && warnings.Count == 0)
            warnings.Add("Mapowanie nie zawiera ścieżek odpowiadających hashom plików w tym archiwum.");

        return new NexusPathMapResult(paths.ToFrozenDictionary(), warnings.ToArray());
    }

    private static bool MatchesSize(Mapping mapping, ArchiveEntry entry) => mapping.Size is null || mapping.Size == entry.Size;
    private static bool MatchesArchiveHash(ArchiveEntry entry, ulong hash) => entry.ContentHash == 0 || entry.ContentHash == hash;

    private static List<Mapping> ReadJson(string text)
    {
        JsonManifest? manifest;
        try
        {
            manifest = JsonSerializer.Deserialize<JsonManifest>(text, JsonOptions);
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException($"Nieprawidłowy plik mapowania JSON. {exception.Message}", exception);
        }

        if (manifest?.Entries is null)
            throw new InvalidDataException("Mapowanie JSON wymaga tablicy 'entries'.");

        var mappings = new List<Mapping>(manifest.Entries.Length);
        for (var index = 0; index < manifest.Entries.Length; index++)
        {
            var entry = manifest.Entries[index];
            if (entry is null || !TryParseHash(entry.Hash, out var hash))
                throw new InvalidDataException($"Wpis {index} w JSON wymaga 16-cyfrowego hashu XXH3 w zapisie szesnastkowym.");
            if (entry.Index is < 0 || entry.Size is < 0)
                throw new InvalidDataException($"Wpis {index} w JSON zawiera ujemny indeks lub rozmiar.");
            mappings.Add(new Mapping(hash, NormalizePath(entry.Path, $"Wpis {index} w JSON"), entry.Size, entry.Index));
        }

        return mappings;
    }

    private static List<Mapping> ReadGroupListing(string text, HashSet<ulong> unresolvedLocations, List<string> warnings, CancellationToken token)
    {
        using var reader = new StringReader(text);
        var mappings = new List<Mapping>();
        var seenHeader = false;
        int lineNumber = 0;
        while (reader.ReadLine() is { } line)
        {
            token.ThrowIfCancellationRequested();
            lineNumber++;
            var row = AnsiControl().Replace(line, "").Trim();
            if (row.Length < 2 || row[0] is not ('│' or '|') || row[^1] != row[0]) continue;

            var cells = row[1..^1].Split(row[0]);
            var isHeader = cells.Length == 3 && cells[0].Trim() == "Folder" && cells[1].Trim() == "File" && cells[2].Trim() == "Hash";
            if (isHeader)
            {
                if (seenHeader) throw new InvalidDataException("Zaimportuj listę plików jednej grupy Nexus Mods App.");
                seenHeader = true;
                continue;
            }
            if (!seenHeader) continue;

            if (cells.Length != 3 || string.IsNullOrWhiteSpace(cells[0]) || string.IsNullOrWhiteSpace(cells[1]))
                throw InvalidListingRow(lineNumber);
            var folder = cells[0].Trim();
            var hashText = cells[2].Trim();
            if (hashText == "<none>") continue;
            if (!TryParseHash(hashText, out var hash)) throw InvalidListingRow(lineNumber);
            var file = NormalizePath(cells[1].StartsWith(' ') ? cells[1][1..].TrimEnd() : cells[1].TrimEnd(), $"Wiersz {lineNumber} listy grupy");

            switch (folder)
            {
                case "Game":
                    mappings.Add(new Mapping(hash, file, null, null));
                    break;
                case "Saves":
                case "Preferences":
                case "AppData":
                case "AppDataRoaming":
                    mappings.Add(new Mapping(hash, $"{folder}/{file}", null, null));
                    break;
                default:
                    unresolvedLocations.Add(hash);
                    warnings.Add($"Wiersz {lineNumber} listy grupy używa nieobsługiwanej lokalizacji '{folder}'. Wskaż ścieżkę w mapowaniu JSON.");
                    break;
            }
        }

        if (!seenHeader) throw new InvalidDataException("Plik nie zawiera tabeli 'Folder | File | Hash' z listy grupy Nexus Mods App.");

        return mappings;
    }

    private static InvalidDataException InvalidListingRow(int lineNumber)
        => new($"Wiersz {lineNumber} listy grupy jest nieprawidłowy lub zawinięty. Zapisz tabelę z szerszego terminala lub użyj mapowania JSON.");

    private static bool TryParseHash(string? value, out ulong hash)
    {
        var text = value.AsSpan().Trim();
        if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) text = text[2..];
        hash = 0;
        return text.Length == 16 && ulong.TryParse(text, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out hash);
    }

    private static string NormalizePath(string? path, string source)
    {
        if (string.IsNullOrEmpty(path))
            throw new InvalidDataException($"{source} wymaga ścieżki względnej do pliku.");
        try { return PathRules.NormalizeRelative(path); }
        catch (InvalidDataException exception)
        {
            throw new InvalidDataException($"{source} zawiera niedozwoloną ścieżkę względną. {exception.Message}", exception);
        }
    }

    [GeneratedRegex(@"\x1B\[[0-?]*[ -/]*[@-~]", RegexOptions.CultureInvariant)]
    private static partial Regex AnsiControl();
}
