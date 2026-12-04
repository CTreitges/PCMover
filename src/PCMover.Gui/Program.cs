namespace PCMover.Gui;

internal static class Program
{
    /// <summary>Starts the window. "--import &lt;ordner&gt;" opens the import tab with that folder (used by the restart as admin).</summary>
    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) =>
            MessageBox.Show($"Unerwarteter Fehler: {e.Exception.Message}", "PCMover", MessageBoxButtons.OK, MessageBoxIcon.Error);
        var importIndex = Array.IndexOf(args, "--import");
        var importFolder = importIndex >= 0 && importIndex + 1 < args.Length ? args[importIndex + 1] : null;
        Application.Run(new MainForm(importFolder));
    }
}
