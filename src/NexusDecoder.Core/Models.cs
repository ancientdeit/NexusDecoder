namespace NexusDecoder.Core;

public sealed record PlannedFile(int Index, string ArchiveName, string? RelativePath, long Size, bool WillReplace, string? Conflict);

public sealed record InstallPlan(IReadOnlyList<PlannedFile> Files, bool CanInstall);

public sealed record InstalledFile(string RelativePath, string InstalledHash, string? OriginalHash);

public sealed record InstalledMod(Guid Id, string Name, DateTimeOffset InstalledAt, IReadOnlyList<InstalledFile> Files);
