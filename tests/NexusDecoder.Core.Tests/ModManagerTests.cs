using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using NexusDecoder.Core;
using NexusMods.Archives.Nx.Packing;

namespace NexusDecoder.Core.Tests;

public sealed class ModManagerTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"nexusdecoder-test-{Guid.NewGuid():N}");
    private readonly string _game;
    private readonly string _state;
    private readonly ModManager _manager;

    public ModManagerTests()
    {
        _game = Path.Combine(_root, "Cyberpunk");
        _state = Path.Combine(_root, "state");
        WriteGameFile("bin/x64/Cyberpunk2077.exe", "fixture");
        _manager = new ModManager(_game, _state);
    }

    [Fact]
    public void InstallsRealNxAndUninstallsAfterReopeningTheRegistry()
    {
        var archive = Archive(("Cyberpunk 2077/archive/pc/mod/mod.archive", "mod payload"), ("r6/scripts/empty.reds", ""));
        var plan = _manager.Preview(archive);
        Assert.True(plan.CanInstall);
        Assert.False(File.Exists(GamePath("archive/pc/mod/mod.archive")));

        var mod = _manager.Install("Próba", archive);
        Assert.Equal("mod payload", File.ReadAllText(GamePath("archive/pc/mod/mod.archive")));
        Assert.Empty(File.ReadAllBytes(GamePath("r6/scripts/empty.reds")));
        var reopened = new ModManager(_game, _state);
        Assert.Equal(mod.Id, Assert.Single(reopened.List()).Id);

        reopened.Uninstall(mod.Id);
        Assert.False(File.Exists(GamePath("archive/pc/mod/mod.archive")));
        Assert.False(File.Exists(GamePath("r6/scripts/empty.reds")));
        Assert.Empty(reopened.List());
    }

    [Fact]
    public void ReplacementsRequireApprovalAndUninstallRestoresOriginalBytes()
    {
        const string relativePath = "archive/pc/mod/collision.archive";
        WriteGameFile(relativePath, "original bytes");
        var archive = Archive((relativePath, "replacement"));
        Assert.True(Assert.Single(_manager.Preview(archive).Files).WillReplace);
        Assert.Throws<InvalidOperationException>(() => _manager.Install("Blocked", archive));
        Assert.Throws<InvalidOperationException>(() => _manager.Install("Blocked", archive,
            replaceExisting: true, approvedReplacements: new HashSet<string>()));
        Assert.Equal("original bytes", File.ReadAllText(GamePath(relativePath)));

        var mod = _manager.Install("Allowed", archive, replaceExisting: true,
            approvedReplacements: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { relativePath });
        Assert.Equal("replacement", File.ReadAllText(GamePath(relativePath)));
        Assert.False(_manager.Preview(archive).CanInstall);

        _manager.Uninstall(mod.Id);
        Assert.Equal("original bytes", File.ReadAllText(GamePath(relativePath)));
    }

    [Fact]
    public void InstallsAndRollsBackTheCyberEngineTweaksLayout()
    {
        const string configuration = "bin/x64/global.ini";
        const string license = "bin/x64/LICENSE";
        const string loader = "bin/x64/version.dll";
        const string plugin = "bin/x64/plugins/cyber_engine_tweaks.asi";
        WriteGameFile(configuration, "original configuration");
        var archive = Archive(($"Game/{configuration}", "CET configuration"), ($"Game/{license}", "CET license"),
            ($"Game/{loader}", "loader bytes"), ($"Game/{plugin}", "plugin bytes"));
        var plan = _manager.Preview(archive);
        Assert.True(plan.CanInstall);
        Assert.Equal(configuration, Assert.Single(plan.Files, file => file.WillReplace).RelativePath);

        var mod = _manager.Install("Cyber Engine Tweaks", archive, replaceExisting: true,
            approvedReplacements: new HashSet<string> { configuration });
        Assert.Equal("CET configuration", File.ReadAllText(GamePath(configuration)));
        Assert.Equal("CET license", File.ReadAllText(GamePath(license)));
        Assert.Equal(4, mod.Files.Count);

        _manager.Uninstall(mod.Id);
        Assert.Equal("original configuration", File.ReadAllText(GamePath(configuration)));
        Assert.False(File.Exists(GamePath(license)));
        Assert.False(File.Exists(GamePath(loader)));
        Assert.False(File.Exists(GamePath(plugin)));
    }

    [Fact]
    public void UninstallKeepsFileModifiedByAnotherToolAndLeavesRegistryIntact()
    {
        const string relativePath = "r6/config/settings.xml";
        var archive = Archive((relativePath, "from archive"));
        var mod = _manager.Install("Configuration", archive);
        WriteGameFile(relativePath, "manually changed");
        Assert.Throws<IOException>(() => _manager.Uninstall(mod.Id));
        Assert.Equal("manually changed", File.ReadAllText(GamePath(relativePath)));
        Assert.Single(_manager.List());
    }

    [Fact]
    public void HashEntriesNeedPathsButRawExportIsIndependentOfTheGame()
    {
        var archive = Archive(("1234567890ABCDEF", "first digest blob"), ("AAAAAAAAAAAAAAAA", "second digest blob"));
        var entry = NxArchive.Inspect(archive).Single(entry => entry.Name == "1234567890ABCDEF");
        Assert.True(entry.NeedsPath);
        var map = new Dictionary<int, string> { [entry.Index] = "archive/pc/mod/known.archive" };
        Assert.False(_manager.Preview(archive, map).CanInstall);
        Assert.True(_manager.Preview(archive, map, skipUnmapped: true).CanInstall);
        var mod = _manager.Install("Recovered", archive, map, skipUnmapped: true);
        Assert.Single(mod.Files);
        Assert.Equal("first digest blob", File.ReadAllText(GamePath("archive/pc/mod/known.archive")));

        var output = NxArchive.Export(archive, _root);
        Assert.Equal("first digest blob", File.ReadAllText(Path.Combine(output, "1234567890ABCDEF")));
        Assert.True(File.Exists(Path.Combine(output, "_nexusdecoder-index.json")));
    }

    [Theory]
    [InlineData("archive/pc/content/base.archive")]
    [InlineData("archive/pc/ep1/expansion.archive")]
    [InlineData("bin/x64/Cyberpunk2077.exe")]
    [InlineData("archive/pc/mod/../content/base.archive")]
    [InlineData("C:/outside.dll")]
    [InlineData("r6/config/con.ini")]
    [InlineData("mods/stream:alternate")]
    public void BlocksDestinationsOutsideTheSafeGameLayout(string destination)
    {
        var archive = Archive(("any", "payload"));
        var plan = _manager.Preview(archive, new Dictionary<int, string> { [0] = destination });
        Assert.False(plan.CanInstall);
        Assert.NotNull(Assert.Single(plan.Files).Conflict);
    }

    [Fact]
    public void RawExportOfTraversalEntryRenamesItInsideTheNewFolder()
    {
        var archive = Archive(("../unsafe.txt", "recovered bytes"));
        var output = NxArchive.Export(archive, _root);
        Assert.Equal("recovered bytes", File.ReadAllText(Path.Combine(output, "files", "00000000.bin")));
        Assert.False(File.Exists(Path.Combine(_root, "unsafe.txt")));
    }

    [Fact]
    public void BlocksPathsThroughLinkedModDirectories()
    {
        if (OperatingSystem.IsWindows()) return; // Windows test agents may lack symlink creation permission.
        var outside = Directory.CreateDirectory(Path.Combine(_root, "outside"));
        Directory.CreateDirectory(GamePath("archive/pc"));
        Directory.CreateSymbolicLink(GamePath("archive/pc/mod"), outside.FullName);
        var archive = Archive(("archive/pc/mod/escape.archive", "payload"));
        Assert.False(_manager.Preview(archive).CanInstall);
        Assert.Empty(outside.EnumerateFiles());
    }

    [Fact]
    public void RecoversAnInterruptedInstallWithoutDeletingAnUnrelatedFile()
    {
        const string relativePath = "archive/pc/mod/pending.archive";
        const string payload = "partially installed by the interrupted operation";
        WriteGameFile(relativePath, payload);
        WriteGameFile("archive/pc/mod/unrelated.archive", "unrelated");
        Assert.Empty(_manager.List());

        var profile = Assert.Single(Directory.GetDirectories(Path.Combine(_state, "games")));
        File.WriteAllText(Path.Combine(profile, "pending.json"), JsonSerializer.Serialize(new
        {
            ModId = Guid.NewGuid(), Removing = false, Revision = Guid.NewGuid(), PreviousRevision = Guid.Empty,
            Files = new[] { new { RelativePath = relativePath, BeforeHash = (string?)null,
                AfterHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload))) } },
        }));

        Assert.Empty(new ModManager(_game, _state).List());
        Assert.False(File.Exists(GamePath(relativePath)));
        Assert.True(File.Exists(GamePath("archive/pc/mod/unrelated.archive")));
        Assert.False(File.Exists(Path.Combine(profile, "pending.json")));
    }

    private string Archive(params (string Path, string Contents)[] files)
    {
        var path = Path.Combine(_root, $"{Guid.NewGuid():N}.nx");
        using var output = File.Create(path);
        var builder = new NxPackerBuilder().WithOutput(output);
        var streams = files.Select(file => new MemoryStream(Encoding.UTF8.GetBytes(file.Contents))).ToArray();
        try
        {
            for (var index = 0; index < files.Length; index++)
                builder.AddFile(streams[index], new AddFileParams { RelativePath = files[index].Path });
            builder.Build();
        }
        finally
        {
            foreach (var stream in streams) stream.Dispose();
        }
        return path;
    }

    private string GamePath(string relativePath) => Path.Combine(_game, relativePath);

    private void WriteGameFile(string path, string content)
    {
        var destination = GamePath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        File.WriteAllText(destination, content);
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);
}
