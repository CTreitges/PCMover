using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using PCMover.Core.Jobs;
using PCMover.Core.Logging;
using PCMover.Core.Model;
using PCMover.Core.Packaging;
using PCMover.Core.Presentation;
using PCMover.Core.Progress;
using PCMover.Core.Safety;
using PCMover.Windows;

namespace PCMover.Gui;

/// <summary>
/// Tab "Importieren": choose the package folder, see every package with traffic light and content, import with
/// conflict dialog per installed program, admin check before the start, report at the end.
/// </summary>
internal sealed class ImportPanel : UserControl
{
    private readonly TextBox _folder;
    private readonly Button _load;
    private readonly Button _import;
    private readonly CheckBox _winget;
    private readonly CheckBox _fallback;
    private readonly CheckBox _external;
    private readonly ListView _list;
    private readonly Label _status;
    private readonly QueueView _queue;
    private readonly TextBox _report;
    private readonly string _backupRoot = new ImportOptions().BackupRoot;
    private List<PackageRow> _packages = [];
    private List<ProgramInfo> _installed = [];

    public ImportPanel()
    {
        Dock = DockStyle.Fill;

        var bar = Ui.Bar();
        _folder = new TextBox { Name = "TxtImportFolder", AccessibleName = "Paketordner", Width = 460, Margin = new Padding(3, 5, 3, 3) };
        var browse = Ui.Button("BtnBrowseImport", "…", (_, _) => Browse());
        _load = Ui.Button("BtnLoad", "Pakete laden", async (_, _) => await LoadAsync());
        _winget = new CheckBox { Name = "ChkWinget", Text = "winget verwenden", Checked = true, AutoSize = true, Margin = new Padding(3, 7, 3, 3) };
        _fallback = new CheckBox { Name = "ChkFallback", Text = "Ohne winget: Datei-Klon versuchen", Checked = true, AutoSize = true, Margin = new Padding(3, 7, 3, 3) };
        _external = new CheckBox { Name = "ChkExternal", Text = "Dienste/Aufgaben mit Befehlen außerhalb des Programms erlauben", AutoSize = true, Margin = new Padding(3, 7, 3, 3) };
        _import = Ui.Button("BtnImport", "Importieren", async (_, _) => await ImportAsync());
        _import.Font = new Font(_import.Font, FontStyle.Bold);
        _import.Enabled = false;
        bar.Controls.AddRange([Ui.Label("Paketordner:"), _folder, browse, _load]);
        var optionBar = Ui.Bar();
        optionBar.Controls.AddRange([_winget, _fallback, _external, _import]);

        _list = new ListView
        {
            Name = "LstPackages",
            AccessibleName = "Pakete",
            View = View.Details,
            CheckBoxes = true,
            FullRowSelect = true,
            Dock = DockStyle.Fill,
            SmallImageList = Ui.LightIcons(16),
        };
        _list.Columns.Add("Programm", 240);
        _list.Columns.Add("Ampel", 60);
        _list.Columns.Add("Status", 300);
        _list.Columns.Add("Version", 90);
        _list.Columns.Add("winget-ID", 150);
        _list.Columns.Add("Inhalt", 420);
        _list.ItemCheck += (_, e) =>
        {
            if (e.NewValue == CheckState.Checked && _list.Items[e.Index].Tag is PackageRow { CanImport: false })
            {
                e.NewValue = CheckState.Unchecked;
            }
        };
        _status = new Label { Name = "LblImportStatus", Dock = DockStyle.Bottom, Height = 24, TextAlign = ContentAlignment.MiddleLeft, Text = "Paketordner wählen und „Pakete laden“ drücken." };

        _queue = new QueueView("Import");
        _report = new TextBox
        {
            Name = "TxtReport",
            AccessibleName = "Import-Bericht",
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Both,
            WordWrap = false,
            Dock = DockStyle.Fill,
            Font = new Font(FontFamily.GenericMonospace, 9),
        };
        var lower = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Vertical };
        var queueBox = new GroupBox { Text = "Import-Warteschlange", Dock = DockStyle.Fill, Padding = new Padding(6) };
        queueBox.Controls.Add(_queue);
        var reportBox = new GroupBox { Text = "Bericht", Dock = DockStyle.Fill, Padding = new Padding(6) };
        reportBox.Controls.Add(_report);
        lower.Panel1.Controls.Add(queueBox);
        lower.Panel2.Controls.Add(reportBox);

        var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, FixedPanel = FixedPanel.Panel2 };
        split.Panel1.Controls.Add(_list);
        split.Panel1.Controls.Add(_status);
        split.Panel2.Controls.Add(lower);
        Ui.KeepLowerHeight(split, 280);
        Ui.KeepLeftShare(lower, 0.55);
        Controls.Add(split);
        Controls.Add(optionBar);
        Controls.Add(bar);
    }

    public bool Busy => _queue.Running;

    public CancellationTokenSource? RunCancellation { get; private set; }

    /// <summary>After every run, when Busy is false again (the main window closes then if the user asked to).</summary>
    public event EventHandler? RunEnded;

    /// <summary>Opens a folder from the command line (restart as admin keeps the chosen folder).</summary>
    public async Task OpenAsync(string folder)
    {
        _folder.Text = folder;
        await LoadAsync();
    }

    private void Browse()
    {
        using var dialog = new FolderBrowserDialog { Description = "Ordner mit den exportierten Paketen", SelectedPath = _folder.Text, UseDescriptionForTitle = true };
        if (dialog.ShowDialog(this) == DialogResult.OK)
        {
            _folder.Text = dialog.SelectedPath;
            _ = LoadAsync();
        }
    }

    private async Task LoadAsync()
    {
        var folder = _folder.Text.Trim();
        _load.Enabled = false;
        _import.Enabled = false;
        _status.Text = "Pakete werden gelesen und mit den installierten Programmen verglichen …";
        try
        {
            (_packages, _installed) = await Task.Run(async () =>
            {
                var rows = PackageFinder.Find(folder).Select(PackageRow.Read).ToList();
                var installed = await ProgramScanner.ScanAsync(CancellationToken.None);
                foreach (var row in rows.Where(r => r.Manifest is not null))
                {
                    row.Installed = ProgramScanner.Find(installed, row.Manifest!.ProgramName, row.Manifest.WingetId);
                }
                return (rows, installed);
            });
            FillList();
            _status.Text = _packages.Count == 0
                ? $"Keine Pakete in {folder} gefunden."
                : $"{_packages.Count} Pakete, {_packages.Count(p => p.CanImport)} importierbar, {_packages.Count(p => p.Installed is not null)} schon installiert (Rückfrage beim Import)";
            _import.Enabled = _packages.Any(p => p.CanImport);
        }
        catch (Exception ex)
        {
            _status.Text = $"Pakete konnten nicht gelesen werden: {ex.Message}";
        }
        finally
        {
            _load.Enabled = true;
        }
    }

    private void FillList()
    {
        _list.BeginUpdate();
        _list.Items.Clear();
        foreach (var row in _packages)
        {
            var m = row.Manifest;
            var item = new ListViewItem(m?.ProgramName ?? row.Found.Name, (m?.Rating ?? Portability.Red).ToString()) { Tag = row };
            item.SubItems.Add(m is null ? "–" : ProgressText.Light(m.Rating));
            item.SubItems.Add(row.StatusText);
            item.SubItems.Add(m?.DisplayVersion ?? "");
            item.SubItems.Add(m?.WingetId ?? (m is null ? "" : "– (Datei-Klon)"));
            item.SubItems.Add(row.Content);
            item.Checked = row.CanImport;
            if (!row.CanImport)
            {
                item.ForeColor = Color.Gray;
            }
            _list.Items.Add(item);
        }
        _list.EndUpdate();
    }

    private async Task ImportAsync()
    {
        var selected = _list.Items.Cast<ListViewItem>().Where(i => i.Checked).Select(i => (PackageRow)i.Tag!).Where(r => r.CanImport).ToList();
        if (selected.Count == 0)
        {
            Ui.ShowError(this, "Bitte mindestens ein importierbares Paket anhaken.");
            return;
        }
        if (!WindowsImporter.IsAdministrator() && !ConfirmWithoutAdmin(selected))
        {
            return;
        }

        SetInputs(enabled: false);
        _report.Clear();
        using var run = new CancellationTokenSource();
        // One wrap for both questions, so that only one dialog is open. A question whose turn comes after the cancel is not
        // asked (also not one already sent to the UI thread).
        var ask = SerialPrompt.Wrap<(PackageManifest Manifest, OccupiedFolder? Occupied), ConflictChoice>(question => this.OnUiAsync(() =>
        {
            run.Token.ThrowIfCancellationRequested();
            return AskConflict(question.Manifest, question.Occupied);
        }), () => run.Token);
        var options = new ImportOptions
        {
            ResolveConflict = manifest => ask((manifest, null)),
            ResolveOccupiedFolder = (manifest, occupied) => ask((manifest, occupied)),
            UseWinget = _winget.Checked,
            FallbackToCopy = _fallback.Checked,
            AllowExternalCommands = _external.Checked,
            BackupRoot = _backupRoot,
            InstalledPrograms = _installed,
        };
        var outcomes = new List<ImportOutcome>();
        try
        {
            var queue = new JobQueue<string>(JobQueue<int>.DefaultParallelism);
            var items = await Task.Run(() => JobNames.MakeUnique([.. selected.Select(r => new JobItem<string>(r.Manifest!.ProgramName, PackageFinder.Size(r.Found.Folder), r.Found.Folder))]));
            RunCancellation = run;
            _queue.Start([.. items.Select(i => i.Name)], queue.Cancel, RunCancellation.Cancel);
            _status.Text = $"Import läuft: {items.Count} Programme. Sicherungen nach {_backupRoot}";
            var watch = Stopwatch.StartNew();
            var results = await queue.RunAsync(items, async (folder, ctx) =>
            {
                using var log = new OperationLog(Path.Combine(_backupRoot, "logs", $"{PackageWriter.SafeFolderName(ctx.Name)}_import_log.txt"));
                var outcome = await WindowsImporter.ImportAsync(folder, options, ctx, log);
                lock (outcomes)
                {
                    outcomes.Add(outcome);
                }
            }, new Progress<QueueProgress>(_queue.Apply), RunCancellation.Token);

            var done = results.Count(r => r.State == JobState.Completed);
            _queue.Finish($"Import beendet in {ProgressText.Duration(watch.Elapsed)}: {done} von {results.Count} fertig");
            var report = Report(results, outcomes);
            _report.Text = report;
            _status.Text = $"Import beendet. Bericht rechts{SaveReport(report)}, Protokolle in {Path.Combine(_backupRoot, "logs")}";
        }
        catch (Exception ex)
        {
            _queue.Finish("Import abgebrochen");
            Ui.ShowError(this, $"Import fehlgeschlagen: {ex.Message}");
        }
        finally
        {
            RunCancellation?.Dispose();
            RunCancellation = null;
            SetInputs(enabled: true);
            RunEnded?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>The report also as a file, so it outlives the window; a failed write must not turn the import into an error.</summary>
    private string SaveReport(string report)
    {
        try
        {
            return $" und in {ReportFile.Write(Path.Combine(_backupRoot, "logs"), report, DateTime.Now)}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return $" (Bericht konnte nicht gespeichert werden: {ex.Message})";
        }
    }

    private ConflictChoice AskConflict(PackageManifest manifest, OccupiedFolder? occupied)
    {
        var owner = FindForm() ?? (IWin32Window)this;
        if (occupied is not null)
        {
            return ConflictDialog.Ask(owner, manifest, occupied, _backupRoot);
        }
        var installed = ProgramScanner.Find(_installed, manifest.ProgramName, manifest.WingetId);
        return ConflictDialog.Ask(owner, manifest, installed?.Name ?? manifest.ProgramName, _backupRoot);
    }

    /// <summary>Before the start: which parts need admin; offer a restart as admin (runas), continue or stop.</summary>
    private bool ConfirmWithoutAdmin(List<PackageRow> selected)
    {
        var needs = selected
            .Select(r => (r.Manifest!.ProgramName, Parts: AdminNeeds.Parts(r.Manifest, ConflictChoice.Install, WindowsRoots.Resolve, r.Manifest.RegistryRoots)))
            .Where(x => x.Parts.Count > 0)
            .ToList();
        if (needs.Count == 0)
        {
            return true;
        }
        var text = new StringBuilder("PCMover läuft ohne Administratorrechte. Diese Programme brauchen sie:\n\n");
        foreach (var (name, parts) in needs)
        {
            text.AppendLine($"• {name}: {string.Join(", ", parts)}");
        }
        text.Append("\nJa = als Administrator neu starten, Nein = trotzdem starten (diese Programme schlagen mit Meldung fehl), Abbrechen = nichts tun.");
        var answer = MessageBox.Show(this, text.ToString(), "Administratorrechte nötig", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Warning);
        if (answer == DialogResult.Yes)
        {
            RestartAsAdmin(_folder.Text.Trim());
            return false;
        }
        return answer == DialogResult.No;
    }

    private void RestartAsAdmin(string folder)
    {
        try
        {
            var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = true, Verb = "runas" };
            start.ArgumentList.Add("--import");
            start.ArgumentList.Add(Path.TrimEndingDirectorySeparator(folder));
            Process.Start(start);
            Application.Exit();
        }
        catch (Win32Exception)
        {
            Ui.ShowError(this, "Neustart als Administrator wurde abgelehnt.");
        }
    }

    private static string Report(IReadOnlyList<JobResult> results, List<ImportOutcome> outcomes)
    {
        var text = new StringBuilder();
        foreach (var result in results)
        {
            var o = outcomes.FirstOrDefault(x => x.Program.Equals(result.Name, StringComparison.OrdinalIgnoreCase));
            if (result.State != JobState.Completed || o is null)
            {
                text.AppendLine($"{result.Name}: {(result.State == JobState.Canceled ? "abgebrochen" : $"FEHLER – {result.Error}")}");
                continue;
            }
            var choice = o.Choice switch
            {
                ConflictChoice.Skip => "übersprungen",
                ConflictChoice.SettingsOnly => "nur Einstellungen",
                ConflictChoice.Replace => "ersetzt",
                _ => "installiert",
            };
            text.AppendLine($"{o.Program}: {choice}{(o.InstalledByWinget ? " (per winget)" : "")}, {o.FilesRestored} Dateien, {o.RegistryKeys} Registry-Schlüssel");
            if (o.BackupDirectory.Length > 0)
            {
                text.AppendLine($"    Sicherung in {o.BackupDirectory} ({o.FilesBackedUp} Dateien)");
            }
            foreach (var key in o.BlockedRegistryKeys)
            {
                text.AppendLine($"    gesperrt: {key}");
            }
            foreach (var note in o.Notes)
            {
                text.AppendLine($"    Hinweis: {note}");
            }
        }
        return text.ToString();
    }

    private void SetInputs(bool enabled)
    {
        _import.Enabled = enabled;
        _load.Enabled = enabled;
        _folder.Enabled = enabled;
        _list.Enabled = enabled;
        _winget.Enabled = enabled;
        _fallback.Enabled = enabled;
        _external.Enabled = enabled;
    }

    /// <summary>A package as listed: manifest if it loads, otherwise the reason it is refused.</summary>
    private sealed class PackageRow
    {
        public required FoundPackage Found { get; init; }
        public PackageManifest? Manifest { get; init; }
        public string? Error { get; init; }
        public long Size { get; init; }
        public ProgramInfo? Installed { get; set; }

        public bool CanImport => Manifest is not null && Error is null && Manifest.Rating != Portability.Red;

        public string StatusText =>
            Error is not null ? $"Abgelehnt: {Error}"
            : Manifest!.Rating == Portability.Red ? "Abgelehnt: rot markiert"
            : Installed is not null ? $"Schon installiert ({Installed.Name}) – Rückfrage beim Import"
            : "Bereit";

        /// <summary>Counts only; paths and keys from the package are shown after the import check, not here.</summary>
        public string Content => Manifest is null ? "" :
            $"{Manifest.Files.Count} Dateien ({ProgressText.Size(Size)}), Registry {(Manifest.RegistryFiles.Count > 0 ? "ja" : "nein")}, " +
            $"Dienste {Manifest.Services.Count}, Aufgaben {Manifest.ScheduledTasks.Count}, PATH {Manifest.PathEntries.Count}";

        public static PackageRow Read(FoundPackage found)
        {
            try
            {
                return new PackageRow { Found = found, Manifest = ManifestStore.Load(found.Folder), Size = PackageFinder.Size(found.Folder) };
            }
            // Whatever is wrong with one package, the others stay in the list.
            catch (Exception ex)
            {
                return new PackageRow { Found = found, Error = ReportText.OneLine(ex.Message) };
            }
        }
    }
}
