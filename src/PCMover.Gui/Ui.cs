using System.Drawing.Drawing2D;
using PCMover.Core.Model;

namespace PCMover.Gui;

/// <summary>Small shared pieces of the window: traffic light icons, colors, running code on the UI thread.</summary>
internal static class Ui
{
    public static readonly Color Green = Color.FromArgb(46, 125, 50);
    public static readonly Color Yellow = Color.FromArgb(230, 160, 0);
    public static readonly Color Red = Color.FromArgb(198, 40, 40);

    public static Color LightColor(Portability rating) => rating switch
    {
        Portability.Green => Green,
        Portability.Yellow => Yellow,
        _ => Red,
    };

    /// <summary>Round traffic light icons, keyed by the <see cref="Portability"/> name.</summary>
    public static ImageList LightIcons(int size)
    {
        var list = new ImageList { ImageSize = new Size(size, size), ColorDepth = ColorDepth.Depth32Bit };
        foreach (var rating in Enum.GetValues<Portability>())
        {
            var bitmap = new Bitmap(size, size);
            using (var g = Graphics.FromImage(bitmap))
            using (var brush = new SolidBrush(LightColor(rating)))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.FillEllipse(brush, 2, 2, size - 4, size - 4);
            }
            list.Images.Add(rating.ToString(), bitmap);
        }
        return list;
    }

    /// <summary>
    /// Runs <paramref name="func"/> on the UI thread and returns its result to a worker thread (conflict dialog
    /// asked from an import job). BeginInvoke instead of the experimental Control.InvokeAsync.
    /// </summary>
    public static Task<T> OnUiAsync<T>(this Control control, Func<T> func)
    {
        var result = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        control.BeginInvoke((MethodInvoker)(() =>
        {
            try
            {
                result.SetResult(func());
            }
            catch (Exception ex)
            {
                result.SetException(ex);
            }
        }));
        return result.Task;
    }

    /// <summary>
    /// Sets a bar without the Windows fill animation lagging behind: stepping one past and back makes the themed
    /// bar draw the new value at once, so the bar shows what the text says (and 100 % really looks full).
    /// </summary>
    public static void SetBar(ProgressBar bar, int value)
    {
        value = Math.Clamp(value, bar.Minimum, bar.Maximum);
        if (value == bar.Value)
        {
            return;
        }
        if (value == bar.Maximum)
        {
            bar.Maximum = value + 1;
            bar.Value = value + 1;
            bar.Maximum = value;
        }
        else if (value > bar.Value)
        {
            bar.Value = value + 1;
            bar.Value = value;
        }
        else
        {
            bar.Value = value;
        }
    }

    public static Button Button(string name, string text, EventHandler click)
    {
        var button = new Button
        {
            Name = name,
            Text = text,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            MinimumSize = new Size(32, 27),
            Padding = new Padding(8, 2, 8, 2),
            Margin = new Padding(3, 3, 6, 3),
        };
        button.Click += click;
        return button;
    }

    public static Label Label(string text, string name = "") =>
        new() { Name = name, Text = text, AutoSize = true, Margin = new Padding(3, 8, 3, 3) };

    public static FlowLayoutPanel Bar(DockStyle dock = DockStyle.Top) =>
        new() { Dock = dock, AutoSize = true, WrapContents = true, Padding = new Padding(4) };

    /// <summary>Gives the lower panel (queue) a fixed share once the real size is known; the list gets the rest.</summary>
    public static void KeepLowerHeight(SplitContainer split, int lower)
    {
        void Apply()
        {
            if (split.Height > lower + 120)
            {
                SetDistance(split, split.Height, split.Height - lower - split.SplitterWidth);
            }
        }
        split.HandleCreated += (_, _) => Apply();
        split.SizeChanged += (_, _) => Apply();
    }

    /// <summary>Keeps the left panel at a share of the width; skipped while the container is too small.</summary>
    public static void KeepLeftShare(SplitContainer split, double share) =>
        split.SizeChanged += (_, _) => SetDistance(split, split.Width, (int)(split.Width * share));

    private static void SetDistance(SplitContainer split, int size, int wanted)
    {
        if (PCMover.Core.Presentation.SplitLayout.Distance(size, wanted, split.Panel1MinSize, split.Panel2MinSize, split.SplitterWidth) is { } distance)
        {
            split.SplitterDistance = distance;
        }
    }

    public static void ShowError(IWin32Window owner, string message) =>
        MessageBox.Show(owner, message, "PCMover", MessageBoxButtons.OK, MessageBoxIcon.Warning);

    public static void OpenFolder(string folder)
    {
        if (Directory.Exists(folder))
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(PCMover.Windows.SystemTools.Explorer) { ArgumentList = { folder } });
        }
    }
}
