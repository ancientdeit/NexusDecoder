using NexusDecoder.Core;

namespace NexusDecoder.Core.Tests;

public sealed class NexusPathMapTests
{
    private const string FirstHash = "0000000000000001";
    private const string SecondHash = "0123456789ABCDEF";
    private const string ThirdHash = "ABCD000000001234";

    [Fact]
    public async Task MapsNexusCliListingPreservingSpacesAndLocation()
    {
        const string listing = """
            [info] Startup
            ┌─────────┬──────────────────────────┬────────────────────┐
            │ Folder  │ File                     │ Hash               │
            ├─────────┼──────────────────────────┼────────────────────┤
            │ Game    │ archive\pc\mod\my mod.archive │ 0x0000000000000001 │
            │ AppData │ settings\game profile.json   │ 0x0123456789abcdef │
            │ Game    │ deleted archive               │ <none>             │
            └─────────┴──────────────────────────┴────────────────────┘
            """;

        var result = await Read(".txt", listing,
            [Entry(2, FirstHash), Entry(9, SecondHash), Entry(7, "really-named.zip", needsPath: false)]);

        Assert.Equal(2, result.Paths.Count);
        Assert.Equal("archive/pc/mod/my mod.archive", result.Paths[2]);
        Assert.Equal("AppData/settings/game profile.json", result.Paths[9]);
        Assert.Empty(result.Warnings);
    }

    [Fact]
    public async Task AmbiguousDestinationsRemainUnmapped()
    {
        const string listing = """
            | Folder | File | Hash |
            | Game | archive/pc/mod/original.archive | 0x0000000000000001 |
            | Game | archive/pc/mod/another.archive | 0x0000000000000001 |
            | Game | archive/pc/mod/other.archive | 0x0123456789ABCDEF |
            """;

        var result = await Read(".txt", listing, [Entry(2, FirstHash), Entry(3, SecondHash)]);

        Assert.False(result.Paths.ContainsKey(2));
        Assert.Equal("archive/pc/mod/other.archive", result.Paths[3]);
        Assert.Contains("kilka możliwych ścieżek", Assert.Single(result.Warnings));
    }

    [Fact]
    public async Task IndexedJsonResolvesRepeatedHashWithMultiplePaths()
    {
        const string input = """
            {
              "entries": [
                {"hash":"0x0000000000000001","path":"one/first.bin","index":1},
                {"hash":"0000000000000001","path":"two/second.bin","size":12,"index":4},
                {"hash":"0123456789abcdef","path":"unrelated.bin","size":19}
              ]
            }
            """;

        var result = await Read(".json", input, [Entry(1, FirstHash), Entry(4, FirstHash), Entry(5, SecondHash)]);

        Assert.Equal(2, result.Paths.Count);
        Assert.Equal("one/first.bin", result.Paths[1]);
        Assert.Equal("two/second.bin", result.Paths[4]);
        Assert.False(result.Paths.ContainsKey(5));
        Assert.Empty(result.Warnings);
    }

    [Fact]
    public async Task RejectsIndexedHashThatDoesNotMatchTheArchive()
    {
        const string input = """{"entries":[{"hash":"0000000000000001","path":"file.bin","index":4}]}""";

        var exception = await Assert.ThrowsAsync<InvalidDataException>(() => Read(".json", input, [Entry(4, SecondHash)]));

        Assert.Contains("nie zgadza się", exception.Message);
    }

    [Fact]
    public async Task DoesNotMapAHashLookingNameWithDifferentArchiveContentHash()
    {
        const string input = """{"entries":[{"hash":"0000000000000001","path":"file.bin"}]}""";

        var result = await Read(".json", input, [Entry(4, FirstHash) with { ContentHash = 2 }]);

        Assert.Empty(result.Paths);
        Assert.Contains("hashem zapisanym w archiwum", Assert.Single(result.Warnings));
    }

    [Fact]
    public async Task BlocksTwoMembersFromWritingTheSamePortableDestination()
    {
        const string input = """
            {
              "entries": [
                {"hash":"0000000000000001","path":"same/path.bin"},
                {"hash":"0123456789ABCDEF","path":"Same/Path.bin"},
                {"hash":"ABCD000000001234","path":"remaining.bin"}
              ]
            }
            """;

        var result = await Read(".json", input, [Entry(0, FirstHash), Entry(1, SecondHash), Entry(2, ThirdHash)]);

        Assert.Equal("remaining.bin", Assert.Single(result.Paths).Value);
        Assert.Contains("koliduje", Assert.Single(result.Warnings));
    }

    [Fact]
    public async Task RefusesWrappedListingRows()
    {
        const string listing = """
            | Folder | File | Hash |
            | Game   | archive/pc/mod/too | 0x0000000000000001 |
            |        | -wide.archive      |                    |
            """;

        var exception = await Assert.ThrowsAsync<InvalidDataException>(() => Read(".txt", listing, [Entry(0, FirstHash)]));

        Assert.Contains("zawinięty", exception.Message);
    }

    [Fact]
    public async Task ASecondLocationThatCannotBeResolvedBlocksTheHash()
    {
        const string listing = """
            | Folder | File | Hash |
            | Game   | archive/pc/mod/one.archive | 0x0000000000000001 |
            | OtherCustomLocation | custom.archive | 0x0000000000000001 |
            """;

        var result = await Read(".txt", listing, [Entry(0, FirstHash)]);

        Assert.Empty(result.Paths);
        Assert.Contains("nieobsługiwanej lokalizacji", Assert.Single(result.Warnings));
    }

    [Fact]
    public async Task RejectsPathOutsideTheExtractionRoot()
    {
        const string input = """{"entries":[{"hash":"0000000000000001","path":"../file.bin"}]}""";

        var exception = await Assert.ThrowsAsync<InvalidDataException>(() => Read(".json", input, [Entry(0, FirstHash)]));

        Assert.Contains("niedozwoloną ścieżkę względną", exception.Message);
    }

    private static ArchiveEntry Entry(int index, string name, bool needsPath = true) => new(index, name, 12, needsPath);

    private static async Task<NexusPathMapResult> Read(string extension, string text, IReadOnlyList<ArchiveEntry> entries)
    {
        var temp = Directory.CreateTempSubdirectory("nexus-decoder-path-map-");
        try
        {
            var path = Path.Combine(temp.FullName, "map" + extension);
            await File.WriteAllTextAsync(path, text);
            return await NexusPathMap.ReadAsync(path, entries);
        }
        finally
        {
            temp.Delete(recursive: true);
        }
    }
}
