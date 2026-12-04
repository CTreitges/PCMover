using PCMover.Core.Presentation;
using PCMover.Core.Progress;

namespace PCMover.Gui;

/// <summary>
/// Queue area shared by export and import: one row per program (bar, status, rest time, cancel) and the overall bar.
/// Gets snapshots via <see cref="Progress{T}"/> on the UI thread; it only sets values, it never waits for work.
/// </summary>
internal sealed class QueueView : UserControl
{
    private readonly ProgressBar _totalBar;
    private readonly Label _totalText;
    private readonly Button _cancelAll;
    private readonly TableLayoutPanel _rows;
    private readonly Dictionary<string, Row> _byName = new(StringComparer.OrdinalIgnoreCase);
    private Action<string>? _cancelOne;
    private Action? _cancelAllAction;

    public QueueView(string prefix)
    {
        Dock = DockStyle.Fill;

        var header = new TableLayoutPanel { Dock = DockStyle.Top, Height = 64, ColumnCount = 3, RowCount = 2, Padding = new Padding(4) };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 90));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var totalLabel = new Label { Text = "Gesamt", AutoSize = true, Font = new Font(Font, FontStyle.Bold), Anchor = AnchorStyles.Left };
        _totalBar = new ProgressBar
        {
            Name = "TotalBar",
            AccessibleName = "Gesamtfortschritt",
            Maximum = ProgressText.BarMaximum,
            Dock = DockStyle.Fill,
            Height = 22,
        };
        _cancelAll = Ui.Button("BtnCancelAll", "Alle abbrechen", (_, _) => _cancelAllAction?.Invoke());
        _cancelAll.Enabled = false;
        _totalText = new Label { Name = "TotalText", Text = "Noch nichts gestartet", AutoSize = true, Anchor = AnchorStyles.Left };
        header.Controls.Add(totalLabel, 0, 0);
        header.Controls.Add(_totalBar, 1, 0);
        header.Controls.Add(_cancelAll, 2, 0);
        header.Controls.Add(_totalText, 1, 1);

        _rows = new TableLayoutPanel { Name = prefix + "Rows", Dock = DockStyle.Top, AutoSize = true, ColumnCount = 4, Padding = new Padding(4, 0, 4, 4) };
        // Shares instead of fixed widths: the import shows the queue in half the window width.
        _rows.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 28));
        _rows.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 36));
        _rows.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 36));
        _rows.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var scroller = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
        scroller.Controls.Add(_rows);

        Controls.Add(scroller);
        Controls.Add(header);
    }

    public bool Running { get; private set; }

    /// <summary>One row per program, in queue order.</summary>
    public void Start(IReadOnlyList<string> names, Action<string> cancelOne, Action cancelAll)
    {
        _cancelOne = cancelOne;
        _cancelAllAction = cancelAll;
        Running = true;
        _rows.SuspendLayout();
        _rows.Controls.Clear();
        _rows.RowStyles.Clear();
        _byName.Clear();
        _rows.RowCount = names.Count;
        for (var i = 0; i < names.Count; i++)
        {
            var row = new Row(names[i], i, n => _cancelOne?.Invoke(n));
            _rows.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
            _rows.Controls.Add(row.NameLabel, 0, i);
            _rows.Controls.Add(row.Bar, 1, i);
            _rows.Controls.Add(row.Status, 2, i);
            _rows.Controls.Add(row.Cancel, 3, i);
            _byName[names[i]] = row;
        }
        _rows.ResumeLayout();
        _totalBar.Value = 0;
        _totalText.Text = "Startet …";
        _cancelAll.Enabled = true;
    }

    public void Apply(QueueProgress progress)
    {
        Ui.SetBar(_totalBar, ProgressText.BarValue(progress.Percent));
        _totalText.Text = ProgressText.Overall(progress);
        foreach (var job in progress.Jobs)
        {
            if (_byName.TryGetValue(job.Name, out var row))
            {
                row.Apply(job);
            }
        }
    }

    public void Finish(string summary)
    {
        Running = false;
        _cancelAll.Enabled = false;
        foreach (var row in _byName.Values)
        {
            row.Cancel.Enabled = false;
        }
        _totalText.Text = summary;
    }

    private sealed class Row
    {
        public Row(string name, int index, Action<string> cancel)
        {
            NameLabel = new Label { Name = $"JobName{index}", Text = name, AutoEllipsis = true, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
            Bar = new ProgressBar
            {
                Name = $"JobBar{index}",
                AccessibleName = $"Fortschritt {name}",
                Maximum = ProgressText.BarMaximum,
                Dock = DockStyle.Fill,
                Margin = new Padding(3, 6, 3, 6),
            };
            Status = new Label { Name = $"JobStatus{index}", Text = "Wartet", AutoEllipsis = true, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
            Cancel = new Button { Name = $"JobCancel{index}", Text = "Abbrechen", AccessibleName = $"Abbrechen {name}", AutoSize = true };
            Cancel.Click += (_, _) =>
            {
                Cancel.Enabled = false;
                Status.Text = "Wird abgebrochen …";
                cancel(name);
            };
        }

        public Label NameLabel { get; }
        public ProgressBar Bar { get; }
        public Label Status { get; }
        public Button Cancel { get; }

        public void Apply(JobProgress job)
        {
            Ui.SetBar(Bar, ProgressText.BarValue(job.Percent));
            var finished = job.State is JobState.Completed or JobState.Failed or JobState.Canceled;
            if (finished || Cancel.Enabled)
            {
                Status.Text = ProgressText.Job(job);
            }
            Status.ForeColor = job.State switch
            {
                JobState.Failed => Ui.Red,
                JobState.Canceled => Color.DimGray,
                JobState.Completed => Ui.Green,
                _ => SystemColors.ControlText,
            };
            if (finished)
            {
                Cancel.Enabled = false;
            }
        }
    }
}
