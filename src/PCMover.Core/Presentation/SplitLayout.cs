namespace PCMover.Core.Presentation;

/// <summary>Splitter positions of the window, checked before they are set (WinForms throws on values outside the panel limits).</summary>
public static class SplitLayout
{
    /// <summary>
    /// The splitter distance closest to <paramref name="wanted"/> that keeps both panels at their minimum,
    /// or null if the container is too small for that (minimized window, layout before the first size).
    /// </summary>
    public static int? Distance(int size, int wanted, int panel1Min, int panel2Min, int splitterWidth)
    {
        var max = size - panel2Min - splitterWidth;
        return max < panel1Min ? null : Math.Clamp(wanted, panel1Min, max);
    }
}
