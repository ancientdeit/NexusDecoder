using System.Drawing;
using System.Windows.Forms;

namespace NexusDecoder.App;

internal sealed partial class MainForm
{
    private static readonly Color Canvas = Color.FromArgb(245, 248, 250);
    private static readonly Color Ink = Color.FromArgb(28, 47, 63);
    private static readonly Color Muted = Color.FromArgb(72, 90, 106);
    private static readonly Color Accent = Color.FromArgb(3, 104, 100);
    private static readonly Color Divider = Color.FromArgb(207, 220, 226);

    private readonly TextBox _gameDirectory = new() { ReadOnly = true };
    private readonly TextBox _archivePath = new() { ReadOnly = true };
    private readonly TextBox _modName = new() { MaxLength = 100 };
    private readonly Button _chooseGame = CreateButton("Wybierz folder…");
    private readonly Button _chooseArchive = CreateButton("Otwórz archiwum…");
    private readonly Button _loadMapping = CreateButton("Wczytaj mapowanie…");
    private readonly Button _preview = CreateButton("Odśwież podgląd");
    private readonly Button _export = CreateButton("Eksportuj pliki…");
    private readonly Button _install = CreateButton("Zainstaluj mod…", primary: true);
    private readonly Button _refreshInstalled = CreateButton("Odśwież listę");
    private readonly Button _remove = CreateButton("Usuń zaznaczony mod…");
    private readonly CheckBox _skipUnmapped = new()
    {
        AutoSize = true, Text = "Pomiń wpisy bez ścieżki", Margin = new(0, 0, 20, 0),
    };
    private readonly DataGridView _entries = CreateGrid("Pliki archiwum NX");
    private readonly DataGridView _installed = CreateGrid("Zainstalowane mody");
    private readonly DataGridView _installedFiles = CreateGrid("Pliki zaznaczonego modu");
    private readonly Label _previewDescription = CreateHint();
    private readonly Label _installedDescription = CreateHint();
    private readonly ToolStripStatusLabel _statusMessage = new() { Spring = true, TextAlign = ContentAlignment.MiddleLeft };
    private readonly ToolStripProgressBar _progress = new() { Style = ProgressBarStyle.Marquee, Visible = false, Width = 113 };
    private readonly TableLayoutPanel _body = CreateStack();

    private const int DestinationColumn = 2;

    private void BuildLayout()
    {
        Text = "NexusDecoder — Cyberpunk 2077";
        AccessibleName = "NexusDecoder";
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new(1080, 735);
        MinimumSize = new(860, 610);
        StartPosition = FormStartPosition.CenterScreen;
        ForeColor = Ink;
        BackColor = Canvas;

        var header = new Panel { Dock = DockStyle.Fill, BackColor = Ink, Padding = new(22, 10, 22, 10) };
        var headerStack = CreateStack();
        headerStack.Controls.Add(new Label
        {
            Text = "NexusDecoder",
            Font = new Font(Font.FontFamily, 21, FontStyle.Bold),
            ForeColor = Color.White,
            AutoSize = true,
            Margin = Padding.Empty,
        });
        headerStack.Controls.Add(new Label
        {
            Text = "Archiwa NX i mody do Cyberpunk 2077",
            ForeColor = Color.FromArgb(209, 224, 232),
            AutoSize = true,
            Margin = new(2, 1, 0, 0),
        });
        header.Controls.Add(headerStack);

        var tabs = new TabControl { Dock = DockStyle.Fill, Margin = Padding.Empty };
        var archiveTab = new TabPage("Archiwa NX") { BackColor = Color.White };
        archiveTab.Controls.Add(BuildArchiveTab());
        var installedTab = new TabPage("Zainstalowane mody") { BackColor = Color.White };
        installedTab.Controls.Add(BuildInstalledTab());
        tabs.TabPages.AddRange([archiveTab, installedTab]);

        _body.Padding = new(20, 12, 20, 12);
        var gameRow = CreateFields();
        AddField(gameRow, "Folder gry", _gameDirectory, _chooseGame);
        gameRow.Margin = new(0, 0, 0, 10);
        _body.RowStyles.Add(new(SizeType.AutoSize));
        _body.RowStyles.Add(new(SizeType.Percent, 100));
        _body.Controls.Add(gameRow, 0, 0);
        _body.Controls.Add(tabs, 0, 1);

        var status = new StatusStrip { SizingGrip = false, BackColor = Color.White, ForeColor = Ink, Dock = DockStyle.Fill };
        status.Items.AddRange([_statusMessage, _progress]);

        var shell = CreateStack();
        shell.RowStyles.Add(new(SizeType.Absolute, 79));
        shell.RowStyles.Add(new(SizeType.Percent, 100));
        shell.RowStyles.Add(new(SizeType.AutoSize));
        shell.Controls.Add(header, 0, 0);
        shell.Controls.Add(_body, 0, 1);
        shell.Controls.Add(status, 0, 2);
        Controls.Add(shell);
    }

    private TableLayoutPanel BuildArchiveTab()
    {
        var layout = CreateStack(new Padding(14));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.Percent, 100));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.AutoSize));

        var fields = CreateFields();
        AddField(fields, "Archiwum NX", _archivePath, _chooseArchive);
        AddField(fields, "Nazwa modu", _modName);
        layout.Controls.Add(fields, 0, 0);

        _previewDescription.Text = "Wybierz archiwum. Możesz je przejrzeć i wyeksportować bez wskazywania folderu gry.";
        layout.Controls.Add(_previewDescription, 0, 1);

        _entries.Columns.AddRange(
            FixedColumn("#", 54), FillColumn("Nazwa w NX", 75), FillColumn("Ścieżka w grze", 110),
            FixedColumn("Rozmiar", 101), FillColumn("Stan", 88));
        _entries.Columns[DestinationColumn].ReadOnly = false;
        layout.Controls.Add(_entries, 0, 2);

        var options = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, Margin = new(0, 8, 0, 0) };
        options.Controls.Add(_skipUnmapped);
        layout.Controls.Add(options, 0, 3);

        var actions = CreateActionRow(_install, _export, _preview, _loadMapping);
        layout.Controls.Add(actions, 0, 4);
        return layout;
    }

    private TableLayoutPanel BuildInstalledTab()
    {
        var layout = CreateStack(new Padding(14));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.Percent, 50));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.Percent, 50));
        layout.RowStyles.Add(new(SizeType.AutoSize));

        _installedDescription.Text = "Wybierz folder gry, aby zobaczyć zarejestrowane mody.";
        layout.Controls.Add(_installedDescription, 0, 0);

        _installed.ReadOnly = true;
        _installed.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        _installed.MultiSelect = false;
        _installed.Columns.AddRange(FillColumn("Mod", 100), FixedColumn("Zainstalowano", 185), FixedColumn("Pliki", 75));
        layout.Controls.Add(_installed, 0, 1);

        var filesHeading = CreateHint();
        filesHeading.Text = "Pliki zaznaczonego modu";
        layout.Controls.Add(filesHeading, 0, 2);

        _installedFiles.ReadOnly = true;
        _installedFiles.Columns.AddRange(FillColumn("Ścieżka w grze", 100), FixedColumn("Przy usunięciu", 220));
        layout.Controls.Add(_installedFiles, 0, 3);

        layout.Controls.Add(CreateActionRow(_remove, _refreshInstalled), 0, 4);
        return layout;
    }

    private static TableLayoutPanel CreateStack(Padding padding = default)
    {
        var panel = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 1, Margin = Padding.Empty, Padding = padding,
        };
        panel.ColumnStyles.Add(new(SizeType.Percent, 100));
        return panel;
    }

    private static TableLayoutPanel CreateFields()
    {
        var fields = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 3, AutoSize = true, Margin = Padding.Empty,
        };
        fields.ColumnStyles.Add(new(SizeType.AutoSize));
        fields.ColumnStyles.Add(new(SizeType.Percent, 100));
        fields.ColumnStyles.Add(new(SizeType.AutoSize));
        return fields;
    }

    private static void AddField(TableLayoutPanel fields, string caption, TextBox input, Button? button = null)
    {
        var row = fields.RowCount++;
        fields.RowStyles.Add(new(SizeType.AutoSize));
        fields.Controls.Add(new Label
        {
            Text = caption, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new(0, 0, 12, 0),
        }, 0, row);
        input.AccessibleName = caption;
        input.Dock = DockStyle.Fill;
        input.Margin = new(0, 4, 8, 4);
        fields.Controls.Add(input, 1, row);
        if (button is not null)
        {
            button.Margin = new(0, 0, 0, 5);
            fields.Controls.Add(button, 2, row);
        }
    }

    private static FlowLayoutPanel CreateActionRow(params Button[] buttons)
    {
        var panel = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill, AutoSize = true, FlowDirection = FlowDirection.RightToLeft,
            WrapContents = true, Margin = new(0, 8, 0, 0),
        };
        panel.Controls.AddRange(buttons);
        return panel;
    }

    private static Label CreateHint() => new()
    {
        AutoSize = true, ForeColor = Muted, Margin = new(0, 8, 0, 8),
    };

    private static Button CreateButton(string label, bool primary = false)
    {
        var button = new Button
        {
            Text = label, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, FlatStyle = FlatStyle.Flat,
            BackColor = primary ? Accent : Color.White, ForeColor = primary ? Color.White : Ink,
            Padding = new(8, 3, 8, 3), Margin = new(6, 0, 0, 0),
        };
        button.FlatAppearance.BorderColor = primary ? Accent : Divider;
        return button;
    }

    private static DataGridView CreateGrid(string name) => new()
    {
        Dock = DockStyle.Fill,
        Margin = Padding.Empty,
        BackgroundColor = Color.White,
        AccessibleName = name,
        BorderStyle = BorderStyle.FixedSingle,
        GridColor = Divider,
        RowHeadersVisible = false,
        AllowUserToAddRows = false,
        AllowUserToDeleteRows = false,
        AllowUserToResizeRows = false,
        AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.None,
        SelectionMode = DataGridViewSelectionMode.CellSelect,
        EditMode = DataGridViewEditMode.EditOnKeystrokeOrF2,
        DefaultCellStyle = new DataGridViewCellStyle { SelectionBackColor = Color.FromArgb(217, 240, 239), SelectionForeColor = Ink },
        AlternatingRowsDefaultCellStyle = new DataGridViewCellStyle { BackColor = Color.FromArgb(248, 251, 252) },
    };

    private static DataGridViewTextBoxColumn FixedColumn(string title, int width) => new()
    {
        HeaderText = title, Width = width, ReadOnly = true, SortMode = DataGridViewColumnSortMode.NotSortable,
    };

    private static DataGridViewTextBoxColumn FillColumn(string title, float weight) => new()
    {
        HeaderText = title, AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill,
        FillWeight = weight, MinimumWidth = 94, ReadOnly = true, SortMode = DataGridViewColumnSortMode.NotSortable,
    };
}
