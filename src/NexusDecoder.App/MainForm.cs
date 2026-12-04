using System.Drawing;
using System.Windows.Forms;
using NexusDecoder.Core;

namespace NexusDecoder.App;

internal sealed partial class MainForm : Form
{
    private static readonly string LastGamePathFile = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "NexusDecoder", "last-game-path.txt");

    private readonly Dictionary<int, string> _destinations = [];
    private ArchiveEntry[] _archiveEntries = [];
    private IReadOnlyList<InstalledMod> _installedMods = [];
    private ModManager? _manager;
    private InstallPlan? _plan;
    private bool _busy;

    public MainForm(bool restoreLastGame)
    {
        BuildLayout();
        _chooseGame.Click += async (_, _) => await ChooseGameAsync();
        _chooseArchive.Click += async (_, _) => await ChooseArchiveAsync();
        _loadMapping.Click += async (_, _) => await LoadMappingAsync();
        _preview.Click += async (_, _) => await RunAsync("Sprawdzanie ścieżek i kolizji…", RefreshPreviewAsync);
        _export.Click += async (_, _) => await ExportAsync();
        _install.Click += async (_, _) => await InstallAsync();
        _refreshInstalled.Click += async (_, _) => await RunAsync("Odczytywanie listy modów…", RefreshInstalledAsync);
        _remove.Click += async (_, _) => await RemoveAsync();
        _modName.TextChanged += (_, _) => UpdateControls();
        _skipUnmapped.CheckedChanged += (_, _) => InvalidatePreview();
        _entries.CellEndEdit += (_, args) => SaveDestination(args.RowIndex, args.ColumnIndex);
        _installed.SelectionChanged += (_, _) => ShowInstalledFiles();
        if (restoreLastGame) Shown += async (_, _) => await RestoreGameAsync();

        _statusMessage.Text = "Wybierz archiwum NX lub folder gry.";
        UpdateControls();
    }

    private async Task ChooseGameAsync()
    {
        using var dialog = new FolderBrowserDialog
        {
            Description = "Wybierz główny folder Cyberpunk 2077",
            UseDescriptionForTitle = true,
            ShowNewFolderButton = false,
            SelectedPath = _gameDirectory.Text,
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        await RunAsync("Sprawdzanie instalacji Cyberpunk 2077…", () => OpenGameAsync(dialog.SelectedPath, remember: true));
    }

    private async Task RestoreGameAsync()
    {
        if (!File.Exists(LastGamePathFile)) return;
        try
        {
            var path = File.ReadAllText(LastGamePathFile).Trim();
            if (path.Length == 0) return;
            await RunAsync("Sprawdzanie zapisanego folderu gry…", () => OpenGameAsync(path, remember: false),
                showError: false);
        }
        catch (IOException)
        {
            _statusMessage.Text = "Nie można odczytać zapisanego folderu gry. Wybierz folder ponownie.";
        }
        catch (UnauthorizedAccessException)
        {
            _statusMessage.Text = "Brak dostępu do zapisanego folderu gry. Wybierz folder ponownie.";
        }
    }

    private async Task<string> OpenGameAsync(string path, bool remember)
    {
        path = Path.GetFullPath(path);
        var (manager, mods) = await Task.Run(() =>
        {
            var validatedManager = new ModManager(path);
            return (validatedManager, validatedManager.List());
        });

        _manager = manager;
        _gameDirectory.Text = path;
        ShowInstalledMods(mods);
        InvalidatePreview();
        if (remember) SaveLastGame(path);

        return _archiveEntries.Length == 0
            ? "Rozpoznano instalację Cyberpunk 2077."
            : await RefreshPreviewAsync();
    }

    private static void SaveLastGame(string path)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(LastGamePathFile)!);
            File.WriteAllText(LastGamePathFile, path);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private async Task ChooseArchiveAsync()
    {
        using var dialog = new OpenFileDialog
        {
            Title = "Wybierz archiwum NX",
            Filter = "Archiwa Nexus NX (*.nx)|*.nx|Wszystkie pliki (*.*)|*.*",
            CheckFileExists = true,
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;

        await RunAsync("Odczytywanie archiwum NX…", async () =>
        {
            var entries = await Task.Run(() => NxArchive.Inspect(dialog.FileName));
            _archiveEntries = entries;
            _destinations.Clear();
            _archivePath.Text = dialog.FileName;
            _modName.Text = Path.GetFileNameWithoutExtension(dialog.FileName);
            _skipUnmapped.Checked = false;
            InvalidatePreview();

            return _manager is null ? $"Odczytano {entries.Length} plików." : await RefreshPreviewAsync();
        });
    }

    private async Task LoadMappingAsync()
    {
        using var dialog = new OpenFileDialog
        {
            Title = "Wybierz mapowanie ścieżek",
            Filter = "Mapowania i listy plików (*.json;*.txt)|*.json;*.txt|Mapowania JSON (*.json)|*.json|Listy Nexus Mods App (*.txt)|*.txt",
            CheckFileExists = true,
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;

        await RunAsync("Dopasowywanie wpisów archiwum…", async () =>
        {
            var mapping = await NexusPathMap.ReadAsync(dialog.FileName, _archiveEntries);
            _destinations.Clear();
            var count = 0;
            foreach (var entry in _archiveEntries)
            {
                if (!entry.NeedsPath || !mapping.Paths.TryGetValue(entry.Index, out var path)) continue;
                _destinations[entry.Index] = path;
                count++;
            }
            InvalidatePreview();

            if (mapping.Warnings.Count > 0)
            {
                var details = string.Join(Environment.NewLine, mapping.Warnings.Take(12));
                if (mapping.Warnings.Count > 12)
                    details += Environment.NewLine + $"Pozostałe ostrzeżenia: {mapping.Warnings.Count - 12}.";
                MessageBox.Show(this, details, "Ostrzeżenia mapowania", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            if (_manager is not null) await RefreshPreviewAsync();
            return $"Wczytano {count} dopasowanych ścieżek.";
        });
    }

    private void SaveDestination(int rowIndex, int columnIndex)
    {
        if (columnIndex != DestinationColumn || rowIndex < 0 ||
            _entries.Rows[rowIndex].Tag is not ArchiveEntry { NeedsPath: true } entry)
        {
            return;
        }

        var path = _entries.Rows[rowIndex].Cells[DestinationColumn].Value as string;
        if (string.IsNullOrWhiteSpace(path)) _destinations.Remove(entry.Index);
        else _destinations[entry.Index] = path.Trim();
        _plan = null;
        _previewDescription.Text = "Zmieniono ścieżkę. Odśwież podgląd przed instalacją.";
        _entries.Rows[rowIndex].Cells[4].Value = "Do sprawdzenia";
        UpdateControls();
    }

    private void InvalidatePreview()
    {
        _plan = null;
        ShowEntries();
        UpdateControls();
    }

    private void ShowEntries()
    {
        _entries.Rows.Clear();
        var plannedByIndex = _plan?.Files.ToDictionary(file => file.Index);
        foreach (var entry in _archiveEntries)
        {
            var destination = entry.NeedsPath ? _destinations.GetValueOrDefault(entry.Index) : entry.Name;
            var state = destination is null ? "Wymaga ścieżki" : "Do sprawdzenia";
            string? conflict = null;
            if (plannedByIndex is not null && plannedByIndex.TryGetValue(entry.Index, out var planned))
            {
                destination = planned.RelativePath ?? destination;
                conflict = planned.Conflict;
                state = planned.RelativePath is null && conflict is null && _skipUnmapped.Checked ? "Pominięty (brak ścieżki)"
                    : conflict ?? (planned.WillReplace ? "Zastąpi istniejący plik" : "Nowy plik");
            }
            else if (_plan is not null && destination is null && _skipUnmapped.Checked)
            {
                state = "Pominięty (brak ścieżki)";
            }

            var row = _entries.Rows[_entries.Rows.Add(entry.Index, entry.Name, destination, FormatSize(entry.Size), state)];
            row.Tag = entry;
            row.Cells[DestinationColumn].ReadOnly = !entry.NeedsPath;
            row.Cells[DestinationColumn].ToolTipText = entry.NeedsPath
                ? "Wpisz ścieżkę względem katalogu gry, np. archive/pc/mod/mod.archive."
                : destination;
            row.Cells[4].ToolTipText = state;
            if (conflict is not null) row.Cells[4].Style.ForeColor = Color.FromArgb(150, 37, 46);
        }

        _previewDescription.Text = _archiveEntries.Length == 0
            ? "Wybierz archiwum. Możesz je przejrzeć i wyeksportować bez wskazywania folderu gry."
            : _plan is null
                ? "Wpisy z hashem wymagają mapowania albo ręcznej ścieżki. Podgląd sprawdza kolizje w wybranej grze."
                : _plan.CanInstall
                    ? $"Pliki do instalacji: {_plan.Files.Count(file => file.RelativePath is not null)}. " +
                      $"Do zastąpienia: {_plan.Files.Count(file => file.WillReplace)}. " +
                      $"Pominięte: {_plan.Files.Count(file => file.RelativePath is null)}."
                    : "Podgląd wykazał przeszkody. Sprawdź kolumnę Stan przed instalacją.";
    }

    private async Task<string> RefreshPreviewAsync()
    {
        if (_manager is not { } manager) return "Wybierz folder gry przed sprawdzeniem kolizji.";
        var path = _archivePath.Text;
        var skipUnmapped = _skipUnmapped.Checked;
        var mapping = new Dictionary<int, string>(_destinations);

        _plan = null;
        try
        {
            _plan = await Task.Run(() => manager.Preview(path, mapping, skipUnmapped: skipUnmapped, expectedArchive: _archiveEntries));
        }
        finally
        {
            ShowEntries();
        }
        return _plan.CanInstall ? "Podgląd jest gotowy." : "Instalacja jest zablokowana do wyjaśnienia wpisów w podglądzie.";
    }

    private async Task ExportAsync()
    {
        using var dialog = new FolderBrowserDialog
        {
            Description = "Eksport NX — wybierz folder nadrzędny poza grą",
            UseDescriptionForTitle = true,
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;

        await RunAsync("Eksportowanie plików NX…", async () =>
        {
            var archive = _archivePath.Text;
            var destination = Path.GetFullPath(dialog.SelectedPath);
            if (IsInsideSelectedGame(destination) || IsInsideCyberpunk(destination))
                throw new InvalidOperationException("Wybierz folder eksportu poza instalacją Cyberpunk 2077.");

            var exported = await Task.Run(() => NxArchive.Export(archive, destination));
            return $"Wyeksportowano pliki do {exported}.";
        });
    }

    private bool IsInsideSelectedGame(string path)
    {
        if (_gameDirectory.Text.Length == 0) return false;
        var relative = Path.GetRelativePath(_gameDirectory.Text, path);
        return !Path.IsPathRooted(relative) && relative != ".." &&
            !relative.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal);
    }

    private static bool IsInsideCyberpunk(string path)
    {
        for (DirectoryInfo? directory = new DirectoryInfo(path); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "bin", "x64", "Cyberpunk2077.exe"))) return true;
        }
        return false;
    }

    private async Task InstallAsync()
    {
        if (_manager is not { } manager) return;

        await RunAsync("Sprawdzanie planu instalacji…", async () =>
        {
            await RefreshPreviewAsync();
            if (_plan is not { CanInstall: true } plan) return "Instalacja jest zablokowana. Sprawdź podgląd.";

            var modName = _modName.Text.Trim();
            var replacements = plan.Files.Where(file => file.WillReplace).Select(file => file.RelativePath!).ToArray();
            if (replacements.Length > 0)
            {
                var paths = string.Join(Environment.NewLine, replacements.Take(12));
                if (replacements.Length > 12) paths += Environment.NewLine + "Pozostałe pliki są widoczne w podglądzie.";
                var confirmed = MessageBox.Show(this,
                    $"Instalacja modu „{modName}” zastąpi {replacements.Length} istniejących plików. " +
                    "NexusDecoder zachowa ich kopie do przywrócenia." + Environment.NewLine + Environment.NewLine + paths,
                    "Potwierdź zastąpienie plików", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
                if (confirmed != DialogResult.Yes) return "Anulowano instalację.";
            }

            _statusMessage.Text = "Instalowanie modu i zapisywanie kopii…";
            var archive = _archivePath.Text;
            var mapping = new Dictionary<int, string>(_destinations);
            var skipUnmapped = _skipUnmapped.Checked;
            var installed = await Task.Run(() => manager.Install(modName, archive, mapping,
                replaceExisting: replacements.Length > 0, skipUnmapped: skipUnmapped,
                approvedReplacements: replacements.ToHashSet(StringComparer.OrdinalIgnoreCase), expectedArchive: _archiveEntries));
            ShowInstalledMods([.. _installedMods, installed]);
            InvalidatePreview();
            return $"Zainstalowano mod „{installed.Name}” ({installed.Files.Count} plików).";
        });
    }

    private async Task<string> RefreshInstalledAsync()
    {
        if (_manager is not { } manager) return "Wybierz folder gry.";
        ShowInstalledMods(await Task.Run(manager.List));
        return "Odświeżono listę modów.";
    }

    private async Task RemoveAsync()
    {
        if (_manager is not { } manager || _installed.CurrentRow?.Tag is not InstalledMod selected) return;
        var answer = MessageBox.Show(this,
            $"Usunąć mod „{selected.Name}”? Program usunie jego pliki i przywróci zapisane kopie zastąpionych plików.",
            "Potwierdź usunięcie modu", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
        if (answer != DialogResult.Yes) return;

        await RunAsync("Usuwanie modu i przywracanie plików…", async () =>
        {
            await Task.Run(() => manager.Uninstall(selected.Id));
            ShowInstalledMods(_installedMods.Where(mod => mod.Id != selected.Id).ToArray());
            InvalidatePreview();
            return $"Usunięto mod „{selected.Name}”.";
        });
    }

    private void ShowInstalledMods(IReadOnlyList<InstalledMod> mods)
    {
        _installedMods = mods;
        _installed.Rows.Clear();
        foreach (var mod in mods.OrderByDescending(item => item.InstalledAt))
        {
            var row = _installed.Rows[_installed.Rows.Add(mod.Name, mod.InstalledAt.LocalDateTime.ToString("g"), mod.Files.Count)];
            row.Tag = mod;
        }
        if (_installed.Rows.Count > 0) _installed.CurrentCell = _installed.Rows[0].Cells[0];
        _installedDescription.Text = mods.Count == 0 ? "Brak modów zarejestrowanych dla tej instalacji." : $"Zarejestrowane mody: {mods.Count}.";
        ShowInstalledFiles();
    }

    private void ShowInstalledFiles()
    {
        _installedFiles.Rows.Clear();
        if (_installed.CurrentRow?.Tag is InstalledMod selected)
        {
            foreach (var file in selected.Files)
                _installedFiles.Rows.Add(file.RelativePath, file.OriginalHash is null ? "Usuń plik modu" : "Przywróć kopię");
        }
        UpdateControls();
    }

    private void UpdateControls()
    {
        var hasArchive = _archiveEntries.Length > 0;
        var hasGame = _manager is not null;
        var hasHashEntries = _archiveEntries.Any(entry => entry.NeedsPath);
        _loadMapping.Enabled = !_busy && hasHashEntries;
        _skipUnmapped.Enabled = !_busy && hasHashEntries;
        _preview.Enabled = !_busy && hasArchive && hasGame;
        _export.Enabled = !_busy && hasArchive;
        _install.Enabled = !_busy && _plan is { CanInstall: true } && !string.IsNullOrWhiteSpace(_modName.Text);
        _refreshInstalled.Enabled = !_busy && hasGame;
        _remove.Enabled = !_busy && hasGame && _installed.CurrentRow?.Tag is InstalledMod;
    }

    private async Task RunAsync(string status, Func<Task<string>> operation, bool showError = true)
    {
        if (_busy) return;

        _busy = true;
        _body.Enabled = false;
        _progress.Visible = true;
        UseWaitCursor = true;
        _statusMessage.Text = status;
        try
        {
            _statusMessage.Text = await operation();
        }
        catch (Exception exception)
        {
            _statusMessage.Text = "Nie ukończono operacji. " + exception.Message;
            if (showError)
                MessageBox.Show(this, exception.Message, "NexusDecoder — błąd", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            _progress.Visible = false;
            UseWaitCursor = false;
            _body.Enabled = true;
            _busy = false;
            UpdateControls();
        }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        base.OnFormClosing(e);
        if (_busy && e.CloseReason == CloseReason.UserClosing) e.Cancel = true;
    }

    private static string FormatSize(long size) => size switch
    {
        >= 1024L * 1024 * 1024 => $"{size / (1024d * 1024 * 1024):0.##} GiB",
        >= 1024L * 1024 => $"{size / (1024d * 1024):0.##} MiB",
        >= 1024 => $"{size / 1024d:0.##} KiB",
        _ => $"{size} B",
    };
}
