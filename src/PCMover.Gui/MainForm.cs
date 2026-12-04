using PCMover.Windows;

namespace PCMover.Gui;

/// <summary>Main window: tab "Exportieren" (old PC) and tab "Importieren" (new PC).</summary>
internal sealed class MainForm : Form
{
    private readonly TabControl _tabs;
    private readonly ExportPanel _export = new();
    private readonly ImportPanel _import = new();
    private readonly string? _importFolder;

    public MainForm(string? importFolder)
    {
        _importFolder = importFolder;
        Name = "MainForm";
        Text = $"PCMover 3.0{(WindowsImporter.IsAdministrator() ? " (Administrator)" : "")}";
        AutoScaleMode = AutoScaleMode.Dpi;
        Size = new Size(1000, 720);
        MinimumSize = new Size(820, 560);
        StartPosition = FormStartPosition.CenterScreen;

        _tabs = new TabControl { Name = "Tabs", Dock = DockStyle.Fill };
        var exportTab = new TabPage("Exportieren") { Name = "TabExport", Padding = new Padding(4) };
        exportTab.Controls.Add(_export);
        var importTab = new TabPage("Importieren") { Name = "TabImport", Padding = new Padding(4) };
        importTab.Controls.Add(_import);
        _tabs.TabPages.AddRange([exportTab, importTab]);
        Controls.Add(_tabs);

        Shown += async (_, _) =>
        {
            if (_importFolder is not null)
            {
                _tabs.SelectedIndex = 1;
                await _import.OpenAsync(_importFolder);
            }
            await _export.LoadAsync();
        };
        FormClosing += OnClosing;
    }

    private void OnClosing(object? sender, FormClosingEventArgs e)
    {
        if (!_export.Busy && !_import.Busy)
        {
            return;
        }
        var answer = MessageBox.Show(this,
            "Es läuft noch ein Export oder Import. Abbrechen und schließen?\nAbgebrochene Pakete bleiben als unvollständig markiert und werden nie importiert.",
            "PCMover", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
        if (answer == DialogResult.Yes)
        {
            _export.RunCancellation?.Cancel();
            _import.RunCancellation?.Cancel();
        }
        else
        {
            e.Cancel = true;
        }
    }
}
