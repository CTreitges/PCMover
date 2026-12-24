using System.Diagnostics;
using PCMover.Core.Jobs;
using PCMover.Core.Logging;
using PCMover.Core.Model;
using PCMover.Core.Packaging;
using PCMover.Core.Presentation;
using PCMover.Core.Progress;
using PCMover.Windows;

namespace PCMover.Gui;

/// <summary>
/// Tab "Exportieren": program list with traffic light, selection, parallel export queue.
/// All slow work (scan, size estimate, copying) runs on worker threads; the UI thread only shows snapshots.
/// </summary>
internal sealed class ExportPanel : UserControl
{
    private readonly ListView _list;
    private readonly CheckBox _showAll;
    private readonly NumericUpDown _parallel;
    private readonly TextBox _folder;
    private readonly Button _export;
    private readonly Button _refresh;
    private readonly Button _openFolder;
    private readonly Label _status;
    private readonly QueueView _queue;
    private readonly HashSet<string> _checked = new(StringComparer.OrdinalIgnoreCase);
    private List<ProgramInfo> _programs = [];
    private bool _filling;

    public ExportPanel()
    {
        Dock = DockStyle.Fill;

        var bar = Ui.Bar();
        _refresh = Ui.Button("BtnRefresh", "Liste neu laden", async (_, _) => await LoadAsync());
        _showAll = new CheckBox { Name = "ChkShowAll", Text = "Alle anzeigen (auch Laufzeiten und Treiber)", AutoSize = true, Margin = new Padding(3, 7, 12, 3) };
        _showAll.CheckedChanged += (_, _) => FillList();
        _parallel = new NumericUpDown
        {
            Name = "NumParallel",
            AccessibleName = "Gleichzeitig",
            Minimum = 1,
            Maximum = 8,
            Value = Math.Clamp(JobQueue<int>.DefaultParallelism, 1, 8),
            Width = 50,
            Margin = new Padding(3, 5, 12, 3),
        };
        _folder = new TextBox
        {
            Name = "TxtExportFolder",
            AccessibleName = "Zielordner",
            Width = 380,
            Text = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "PCMover_Export"),
            Margin = new Padding(3, 5, 3, 3),
        };
        var browse = Ui.Button("BtnBrowseExport", "…", (_, _) => Browse());
        _export = Ui.Button("BtnExport", "Exportieren", async (_, _) => await ExportAsync());
        _export.Font = new Font(_export.Font, FontStyle.Bold);
        bar.Controls.AddRange([_refresh, _showAll]);
        // Order of the steps: tick programs above, then target and start below the list.
        var startBar = Ui.Bar(DockStyle.Bottom);
        startBar.Controls.AddRange([Ui.Label("Zielordner:"), _folder, browse, Ui.Label("Gleichzeitig:"), _parallel, _export]);

        _list = new ListView
        {
            Name = "LstPrograms",
            AccessibleName = "Programme",
            View = View.Details,
            CheckBoxes = true,
            FullRowSelect = true,
            Dock = DockStyle.Fill,
            SmallImageList = Ui.LightIcons(16),
            HideSelection = false,
        };
        _list.Columns.Add("Programm", 300);
        _list.Columns.Add("Ampel", 70);
        _list.Columns.Add("Größe", 90, HorizontalAlignment.Right);
        _list.Columns.Add("Version", 110);
        _list.Columns.Add("winget-ID", 190);
        _list.Columns.Add("Hinweis", 400);
        _list.ItemCheck += OnItemCheck;

        _status = new Label { Name = "LblExportStatus", Dock = DockStyle.Bottom, Height = 24, TextAlign = ContentAlignment.MiddleLeft, Text = "Programmliste wird geladen …" };
        _openFolder = Ui.Button("BtnOpenExportFolder", "Ordner öffnen", (_, _) => Ui.OpenFolder(_folder.Text));
        _openFolder.Visible = false;

        var note = new Label
        {
            Name = "LblExportNote",
            Dock = DockStyle.Bottom,
            Height = 24,
            AutoEllipsis = true,
            TextAlign = ContentAlignment.MiddleLeft,
            Text = "Pakete sind unverschlüsselt und können gespeicherte Anmeldedaten enthalten. Bitte sicher aufbewahren.",
        };

        _queue = new QueueView("Export");
        var queueBox = new GroupBox { Text = "Export-Warteschlange", Dock = DockStyle.Fill, Padding = new Padding(6) };
        queueBox.Controls.Add(_queue);
        var queueFooter = Ui.Bar();
        queueFooter.Dock = DockStyle.Bottom;
        queueFooter.Controls.Add(_openFolder);
        queueBox.Controls.Add(queueFooter);

        var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, FixedPanel = FixedPanel.Panel2 };
        split.Panel1.Controls.Add(_list);
        split.Panel1.Controls.Add(_status);
        split.Panel1.Controls.Add(note);
        split.Panel1.Controls.Add(startBar);
        split.Panel2.Controls.Add(queueBox);
        Ui.KeepLowerHeight(split, 270);

        Controls.Add(split);
        Controls.Add(bar);
    }

    public bool Busy => _queue.Running;

    public CancellationTokenSource? RunCancellation { get; private set; }

    /// <summary>After every run, when Busy is false again (the main window closes then if the user asked to).</summary>
    public event EventHandler? RunEnded;

    public async Task LoadAsync()
    {
        _refresh.Enabled = false;
        _status.Text = "Programmliste wird geladen …";
        try
        {
            _programs = await Task.Run(() => ProgramScanner.ScanAsync(CancellationToken.None));
            FillList();
        }
        catch (Exception ex)
        {
            _status.Text = $"Programmliste konnte nicht geladen werden: {ex.Message}";
        }
        finally
        {
            _refresh.Enabled = true;
        }
    }

    private void FillList()
    {
        var visible = ProgramFilter.Visible(_programs, _showAll.Checked);
        _filling = true;
        _list.BeginUpdate();
        _list.Items.Clear();
        foreach (var p in visible)
        {
            var item = new ListViewItem(p.Name, p.Rating.ToString()) { Tag = p, Checked = _checked.Contains(p.Name) && ProgramFilter.CanExport(p) };
            item.SubItems.Add(ProgressText.Light(p.Rating));
            item.SubItems.Add(ProgressText.Size(p.EstimatedBytes));
            item.SubItems.Add(p.DisplayVersion ?? "");
            item.SubItems.Add(p.WingetId ?? "– (Datei-Klon)");
            item.SubItems.Add(string.Join("; ", p.RatingReasons));
            if (!ProgramFilter.CanExport(p))
            {
                item.ForeColor = Color.Gray;
            }
            _list.Items.Add(item);
        }
        _list.EndUpdate();
        _filling = false;
        UpdateStatus();
    }

    private void OnItemCheck(object? sender, ItemCheckEventArgs e)
    {
        if (_filling)
        {
            return;
        }
        var program = (ProgramInfo)_list.Items[e.Index].Tag!;
        if (e.NewValue == CheckState.Checked && !ProgramFilter.CanExport(program))
        {
            e.NewValue = CheckState.Unchecked;
            _status.Text = $"„{program.Name}“ ist rot und wird nicht exportiert: {string.Join("; ", program.RatingReasons)}";
            return;
        }
        if (e.NewValue == CheckState.Checked)
        {
            _checked.Add(program.Name);
        }
        else
        {
            _checked.Remove(program.Name);
        }
        BeginInvoke(UpdateStatus);
    }

    private void UpdateStatus()
    {
        var green = _programs.Count(p => p.Rating == Portability.Green);
        var yellow = _programs.Count(p => p.Rating == Portability.Yellow);
        var red = _programs.Count(p => p.Rating == Portability.Red);
        _status.Text = $"{_programs.Count} Programme (grün {green}, gelb {yellow}, rot {red}), {_list.Items.Count} angezeigt, {_checked.Count} ausgewählt";
    }

    private void Browse()
    {
        using var dialog = new FolderBrowserDialog { Description = "Zielordner für die Pakete", SelectedPath = _folder.Text, UseDescriptionForTitle = true };
        if (dialog.ShowDialog(this) == DialogResult.OK)
        {
            _folder.Text = dialog.SelectedPath;
        }
    }

    private async Task ExportAsync()
    {
        var selected = _programs.Where(p => _checked.Contains(p.Name) && ProgramFilter.CanExport(p)).ToList();
        if (selected.Count == 0)
        {
            Ui.ShowError(this, "Bitte mindestens ein grünes oder gelbes Programm anhaken.");
            return;
        }
        var outDir = _folder.Text.Trim();
        if (outDir.Length == 0 || !Path.IsPathFullyQualified(outDir))
        {
            Ui.ShowError(this, "Bitte einen vollständigen Zielordner angeben, z. B. D:\\PCMover_Export.");
            return;
        }

        SetInputs(enabled: false);
        _openFolder.Visible = false;
        _status.Text = "Export wird vorbereitet (Größen und Bestandteile ermitteln) …";
        try
        {
            Directory.CreateDirectory(outDir);
            var (items, refused) = await Task.Run(() => BuildItems(selected, outDir));
            var queue = new JobQueue<(ExportPlan Plan, string Folder)>((int)_parallel.Value);
            RunCancellation = new CancellationTokenSource();
            _queue.Start([.. items.Select(i => i.Name)], queue.Cancel, RunCancellation.Cancel);
            _status.Text = $"Export läuft: {items.Count} Programme, {queue.Parallelism} gleichzeitig";
            var watch = Stopwatch.StartNew();
            var results = await queue.RunAsync(items, async (item, ctx) =>
            {
                using var log = new OperationLog(Path.Combine(item.Folder, PackageWriter.LogFileName));
                await PackageWriter.WriteAsync(item.Plan, item.Folder, ctx, log);
            }, new Progress<QueueProgress>(_queue.Apply), RunCancellation.Token);

            var done = results.Count(r => r.State == JobState.Completed);
            var canceled = results.Count(r => r.State == JobState.Canceled);
            var failed = results.Count(r => r.State == JobState.Failed) + refused.Count;
            _queue.Finish($"Export beendet in {ProgressText.Duration(watch.Elapsed)}: {done} fertig, {canceled} abgebrochen, {failed} Fehler");
            _status.Text = refused.Count == 0 ? $"Pakete liegen in {outDir}" : $"Nicht exportiert: {string.Join("; ", refused)}";
            if (ExportPlan.NoteFor(items.Sum(i => i.Payload.Plan.OnlyInCloud)) is { } cloudNote)
            {
                // In front: the line is cut at its end. The log of each program names the files.
                _status.Text = $"{cloudNote}. {_status.Text}";
            }
            _openFolder.Visible = true;
        }
        catch (Exception ex)
        {
            _queue.Finish("Export abgebrochen");
            Ui.ShowError(this, $"Export fehlgeschlagen: {ex.Message}");
        }
        finally
        {
            RunCancellation?.Dispose();
            RunCancellation = null;
            SetInputs(enabled: true);
            RunEnded?.Invoke(this, EventArgs.Empty);
        }
    }

    private static (List<JobItem<(ExportPlan Plan, string Folder)>> Items, List<string> Refused) BuildItems(List<ProgramInfo> programs, string outDir)
    {
        var exporter = new WindowsExporter();
        var items = new List<JobItem<(ExportPlan, string)>>();
        var refused = new List<string>();
        foreach (var program in programs)
        {
            try
            {
                var plan = exporter.BuildPlan(program);
                var folder = Path.Combine(outDir, PackageWriter.SafeFolderName(program.Name));
                items.Add(new JobItem<(ExportPlan, string)>(program.Name, plan.EstimateBytes(), (plan, folder)));
            }
            catch (InvalidOperationException ex)
            {
                refused.Add($"{program.Name}: {ex.Message}");
            }
        }
        return (items, refused);
    }

    private void SetInputs(bool enabled)
    {
        _export.Enabled = enabled;
        _refresh.Enabled = enabled;
        _parallel.Enabled = enabled;
        _folder.Enabled = enabled;
        _list.Enabled = enabled;
    }
}
