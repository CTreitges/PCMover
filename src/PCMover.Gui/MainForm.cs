using PCMover.Core.Presentation;
using PCMover.Windows;

namespace PCMover.Gui;

/// <summary>Main window: tab "Exportieren" (old PC) and tab "Importieren" (new PC).</summary>
internal sealed class MainForm : Form
{
    private readonly TabControl _tabs;
    private readonly ExportPanel _export = new();
    private readonly ImportPanel _import = new();
    private readonly string? _importFolder;
    private readonly CloseGate _closeGate = new();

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
        _export.RunEnded += OnRunEnded;
        _import.RunEnded += OnRunEnded;
    }

    private bool Busy => _export.Busy || _import.Busy;

    private void OnClosing(object? sender, FormClosingEventArgs e)
    {
        switch (_closeGate.OnClosing(Busy))
        {
            case CloseDecision.Close:
                return;
            case CloseDecision.Wait:
                // A run started after "Ja" (the other tab was free again) is canceled too.
                CancelRuns();
                e.Cancel = true;
                return;
            case CloseDecision.Ignore:
                e.Cancel = true;
                return;
        }
        var answer = MessageBox.Show(this,
            "Es läuft noch ein Export oder Import. Abbrechen und schließen?\nPCMover schließt, sobald alle Programme sauber abgebrochen sind. " +
            "Abgebrochene Pakete bleiben als unvollständig markiert und werden nie importiert.",
            "PCMover", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
        if (answer != DialogResult.Yes)
        {
            _closeGate.Declined();
            e.Cancel = true;
            return;
        }
        // Cancel and keep the window until the runs have ended (logs and report written), see CloseGate.
        CancelRuns();
        if (_closeGate.Confirm(Busy) == CloseDecision.Wait)
        {
            e.Cancel = true;
            Text += " – wird abgebrochen …";
        }
    }

    private void CancelRuns()
    {
        _export.RunCancellation?.Cancel();
        _import.RunCancellation?.Cancel();
    }

    private void OnRunEnded(object? sender, EventArgs e)
    {
        if (!IsDisposed && IsHandleCreated && _closeGate.RunEnded(Busy))
        {
            BeginInvoke(Close);
        }
    }
}
