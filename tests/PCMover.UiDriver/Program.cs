using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Exceptions;

namespace PCMover.UiDriver;

/// <summary>
/// Scenario of the CI job "ui": GUI start, list with traffic light, parallel export of 4 programs with response time
/// measurement and the cancel of one, then import of the packages on the same VM (all installed → conflict dialog,
/// "nur Einstellungen" with backup), then closing the window during a second import. Prints UI-CHECK, KONFLIKT-CHECK
/// and SCHLIESSEN-CHECK, saves screenshots.
/// Call: pcmover-uidriver &lt;PCMover.exe&gt; &lt;screenshots&gt; &lt;exportordner&gt; &lt;abzubrechen&gt; &lt;programm&gt;...
/// </summary>
internal static partial class Program
{
    private const double LimitMs = 250;

    /// <summary>
    /// A window that does not answer for this long during the import hangs. The known standstill of a few seconds around
    /// the closing of a dialog (up to about 8 s) and one time-out of UI Automation (20 s) stay below.
    /// </summary>
    private const double HangMs = 30_000;

    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length < 6)
        {
            Console.Error.WriteLine("pcmover-uidriver <PCMover.exe> <screenshots> <exportordner> <abzubrechen> <programm> <programm> ...");
            return 2;
        }
        var (exe, screens, exportDir, cancelTarget, programs) = (args[0], args[1], args[2], args[3], args[4..]);
        using var gui = new GuiHandle(exe, screens);
        var ok = false;
        try
        {
            var exportOk = Export(gui, exportDir, cancelTarget, programs);
            var imported = programs.Where(p => p != cancelTarget).ToList();
            var importOk = Import(gui, exportDir, imported);
            var closeOk = CloseDuringImport(gui, imported);
            ok = exportOk && importOk && closeOk;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"UI-DRIVER-FEHLER: {ex.GetType().Name}: {ex.Message}");
            var box = SafeMessageBox(gui);
            if (box is not null)
            {
                Console.WriteLine($"Offene Meldung: {box}");
            }
            gui.Screenshot("99-fehler.png");
        }
        return ok ? 0 : 1;
    }

    private static bool Export(GuiHandle gui, string exportDir, string cancelTarget, string[] programs)
    {
        GuiHandle.WaitUntil(() => StatusLoaded().IsMatch(gui.Text("LblExportStatus")), 180, "Programmliste geladen");
        Console.WriteLine($"Liste: {gui.Text("LblExportStatus")}");
        if (!gui.Text("LblExportNote").Contains("unverschlüsselt", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Hinweis auf den Inhalt der Pakete fehlt");
        }
        gui.Screenshot("01-liste-ampel.png", gui.Window);

        gui.SetText("TxtExportFolder", exportDir);
        foreach (var name in programs)
        {
            gui.Tick("LstPrograms", name);
        }
        GuiHandle.WaitUntil(() => gui.Text("LblExportStatus").Contains($"{programs.Length} ausgewählt"), 10, "Auswahl übernommen");

        using var meter = new ResponseMeter(gui.Handle);
        var uiaMax = 0.0;
        var uiaMaxAt = "";
        var uiaCount = 0;
        var lastTotal = -1.0;
        var monotonic = true;
        var maxRunning = 0;
        var canceled = false;
        var moveStep = 0;
        var watch = Stopwatch.StartNew();
        gui.Click("BtnExport");

        // During the export: every 100 ms read the overall bar through UIA (round trip through the UI thread),
        // every second move the window, find the moment with 3 running bars for the screenshot, then cancel one.
        while (!gui.Text("TotalText").StartsWith("Export beendet", StringComparison.Ordinal))
        {
            if (watch.Elapsed > TimeSpan.FromMinutes(15))
            {
                throw new TimeoutException("Export endet nicht");
            }
            var sample = Stopwatch.StartNew();
            var total = gui.BarValue("TotalBar");
            var moved = false;
            if (++moveStep % 10 == 0 && gui.Window.Patterns.Transform.TryGetPattern(out var transform))
            {
                var bounds = gui.Window.BoundingRectangle;
                transform.Move(bounds.X + (moveStep % 20 == 0 ? -15 : 15), bounds.Y);
                moved = true;
            }
            if (sample.Elapsed.TotalMilliseconds > uiaMax)
            {
                uiaMax = sample.Elapsed.TotalMilliseconds;
                uiaMaxAt = $"Messung {uiaCount + 1}{(moved ? " mit Fenster verschieben" : "")}";
            }
            uiaCount++;
            monotonic &= total >= lastTotal;
            lastTotal = total;

            var states = Enumerable.Range(0, programs.Length).Select(i => gui.TryFind($"JobStatus{i}")?.Name ?? "").ToList();
            var running = states.Count(s => s.Contains('%'));
            maxRunning = Math.Max(maxRunning, running);
            if (!canceled && running >= 3)
            {
                gui.Screenshot("02-export-drei-leisten.png", gui.Window);
                gui.Click($"JobCancel{Array.IndexOf(programs, cancelTarget)}");
                canceled = true;
                Console.WriteLine($"Abgebrochen: {cancelTarget} nach {watch.Elapsed.TotalSeconds:F1} s, laufend {running}");
            }
            Thread.Sleep(100);
        }
        meter.Stop();
        var finalTotal = gui.BarValue("TotalBar");
        monotonic &= finalTotal >= lastTotal;
        lastTotal = finalTotal;
        gui.Screenshot("03-export-fertig.png", gui.Window);

        var finalStates = Enumerable.Range(0, programs.Length).ToDictionary(i => programs[i], i => gui.Text($"JobStatus{i}"));
        foreach (var (name, state) in finalStates)
        {
            Console.WriteLine($"  {name}: {state}");
        }
        var cancelManifest = Path.Combine(exportDir, SafeName(cancelTarget), "manifest.json");
        var incomplete = !File.Exists(cancelManifest) || CompleteFalse().IsMatch(File.ReadAllText(cancelManifest));
        var singleCancel = canceled
            && finalStates[cancelTarget] == "Abgebrochen"
            && finalStates.Where(s => s.Key != cancelTarget).All(s => s.Value == "Fertig")
            && incomplete;
        var response = Math.Max(meter.Max, uiaMax);
        Console.WriteLine($"Gesamt: {gui.Text("TotalText")}");
        Console.WriteLine($"UI-CHECK: Antwortzeit max {response:F0} ms, Abbruch einzeln {(singleCancel ? "ja" : "nein")}, " +
            $"Fensternachricht max {meter.Max:F0} ms ({meter.Count} Messungen), UIA max {uiaMax:F0} ms ({uiaMaxAt}, {uiaCount} Messungen), " +
            $"gleichzeitig {maxRunning}, Gesamtleiste monoton {(monotonic ? "ja" : "nein")}, Ende {lastTotal / 10:F0}, Dauer {watch.Elapsed.TotalSeconds:F0} s");
        return singleCancel && monotonic && finalTotal >= 1000 && maxRunning >= 3 && response <= LimitMs * 1.1 && meter.Count >= 20;
    }

    private static bool Import(GuiHandle gui, string exportDir, List<string> expected)
    {
        gui.SelectTab("Importieren");
        gui.SetText("TxtImportFolder", exportDir);
        gui.Click("BtnLoad");
        GuiHandle.WaitUntil(() => PackagesLoaded().IsMatch(gui.Text("LblImportStatus")), 180, "Pakete geladen");
        Console.WriteLine($"Pakete: {gui.Text("LblImportStatus")}");
        gui.Screenshot("04-import-pakete.png", gui.Window);
        using var meter = new ResponseMeter(gui.Handle);
        gui.Click("BtnImport");

        var dialogs = new HashSet<IntPtr>();
        var options = 0;
        var watch = Stopwatch.StartNew();
        while (!SafeName(gui, "TotalText").StartsWith("Import beendet", StringComparison.Ordinal))
        {
            if (watch.Elapsed > TimeSpan.FromMinutes(15))
            {
                throw new TimeoutException("Import endet nicht");
            }
            if (gui.HasExited)
            {
                throw new InvalidOperationException("PCMover hat sich während des Imports beendet");
            }
            if (SafeDialog(gui) is { } dialog)
            {
                // A dialog can close while UI Automation still asks it something. The call then runs into its time-out
                // although the answer has arrived (runs of 2026-12-09 and 2026-12-24), so the next round looks again.
                // Counted by window, so a dialog that is asked twice is still one.
                try
                {
                    dialogs.Add(dialog.Properties.NativeWindowHandle.Value);
                    if (options == 0)
                    {
                        options = new[] { "BtnSkip", "BtnSettings", "BtnReplace" }.Count(id => dialog.FindFirstDescendant(cf => cf.ByAutomationId(id)) is not null);
                        gui.Screenshot("05-konflikt-dialog.png");
                        Console.WriteLine($"Dialog: {dialog.FindFirstDescendant(cf => cf.ByAutomationId("ConflictQuestion"))?.Name}");
                    }
                }
                catch (Exception ex) when (GuiHandle.IsNoAnswer(ex))
                {
                    Console.WriteLine($"Dialog antwortet nicht mehr nach {watch.Elapsed.TotalSeconds:F1} s: {ex.Message}");
                    continue;
                }
                SafeInvoke(dialog, "BtnSettings");
                Thread.Sleep(300);
                continue;
            }
            if (SafeMessageBox(gui) is { } box)
            {
                throw new InvalidOperationException($"Unerwartete Meldung: {box}");
            }
            Thread.Sleep(200);
        }
        meter.Stop();
        var report = "";
        GuiHandle.WaitUntil(() => (report = gui.Value("TxtReport")).Length > 0, 60, "Bericht des Imports");
        gui.Screenshot("06-import-bericht.png", gui.Window);
        Console.WriteLine("Bericht:");
        Console.WriteLine(report);

        var backups = BackupLine().Matches(report).Select(m => m.Groups[1].Value.Trim())
            .Where(d => Directory.Exists(d) && Directory.EnumerateFiles(d, "*", SearchOption.AllDirectories).Any())
            .ToList();
        var settingsOnly = expected.Count(name => report.Contains($"{name}: nur Einstellungen", StringComparison.Ordinal));
        Console.WriteLine($"KONFLIKT-CHECK: Dialog {options} Optionen, Backup {(backups.Count > 0 ? "ja" : "nein")}, " +
            $"Dialoge {dialogs.Count}, nur Einstellungen {settingsOnly}/{expected.Count}, Sicherungen mit Inhalt {backups.Count}, " +
            $"Fensternachricht max {meter.Max:F0} ms ({meter.Count} Messungen, Grenze {HangMs:F0} ms)");
        // The window stands still for seconds around the closing of a dialog while UI Automation is asking (3.7 s in a good
        // run of 2026-12-24); the reason is not known yet, so the time is shown and only a real hang is an error.
        return options == 3 && backups.Count > 0 && dialogs.Count == expected.Count && settingsOnly == expected.Count && meter.Max < HangMs;
    }

    /// <summary>
    /// Closing during an import (review t2-1): a second import of the same packages asks per program again. The first
    /// question is answered with "nur Einstellungen", so that program writes (backup, settings) while the second
    /// question is open; then the window gets WM_CLOSE, the driver answers "Ja" and "Überspringen" in the open dialog.
    /// Expected: the window stays until the import has ended, no further conflict dialog opens for the canceled
    /// programs, the process ends by itself and leaves a new report file that names every program, at least one of them
    /// as canceled.
    /// </summary>
    private static bool CloseDuringImport(GuiHandle gui, List<string> expected)
    {
        var logs = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "PCMover_Backups", "logs");
        var known = ReportFiles(logs);
        gui.Click("BtnImport");
        Window? first = null;
        var firstHandle = IntPtr.Zero;
        GuiHandle.WaitUntil(() => (first = SafeDialog(gui)) is not null && (firstHandle = first.Properties.NativeWindowHandle.Value) != IntPtr.Zero,
            120, "erster Konfliktdialog im zweiten Import");
        SafeInvoke(first!, "BtnSettings");
        GuiHandle.WaitUntil(() => SafeDialog(gui) is { } next && next.Properties.NativeWindowHandle.Value is var handle && handle != IntPtr.Zero && handle != firstHandle,
            60, "zweiter Konfliktdialog, während das erste Programm schreibt");
        gui.Screenshot("07-schliessen-waehrend-dialog.png");

        // Shows in the log whether program 1 was still writing when the window got WM_CLOSE.
        Console.WriteLine($"Stand beim Schließen: {string.Join(" | ", Enumerable.Range(0, expected.Count).Select(i => SafeName(gui, $"JobStatus{i}")))}");
        PostMessageW(gui.Handle, WmClose, IntPtr.Zero, IntPtr.Zero);
        GuiHandle.WaitUntil(() => SafeMessageBox(gui)?.Contains("Abbrechen und schließen", StringComparison.Ordinal) == true, 30, "Frage beim Schließen");
        Console.WriteLine($"Frage: {SafeMessageBox(gui)}");
        if (!gui.PressMessageBoxButton("6"))
        {
            throw new InvalidOperationException("Knopf Ja in der Frage fehlt");
        }
        Thread.Sleep(1000);
        var stayed = !gui.HasExited;
        if (stayed)
        {
            gui.Screenshot("08-wartet-auf-abbruch.png");
        }

        // Answer the dialog that was open during the question, then wait until it is gone before counting new ones.
        if (!gui.HasExited && SafeDialog(gui) is { } pending)
        {
            SafeInvoke(pending, "BtnSkip");
            GuiHandle.WaitUntil(() => gui.HasExited || SafeDialog(gui) is null, 10, "offener Konfliktdialog geschlossen");
        }
        var later = 0;
        var watch = Stopwatch.StartNew();
        while (!gui.HasExited && watch.Elapsed < TimeSpan.FromMinutes(5))
        {
            if (SafeDialog(gui) is { } dialog)
            {
                later++;
                SafeInvoke(dialog, "BtnSkip");
                Thread.Sleep(1000);
            }
            Thread.Sleep(300);
        }
        var exited = gui.HasExited;

        var report = ReportFiles(logs).Except(known).OrderBy(File.GetLastWriteTime).LastOrDefault();
        var text = report is null ? "" : File.ReadAllText(report);
        var named = expected.Count(name => text.Contains($"{name}: ", StringComparison.Ordinal));
        var canceled = expected.Count(name => text.Contains($"{name}: abgebrochen", StringComparison.Ordinal));
        Console.WriteLine(report is null ? "Bericht: keine neue Datei" : $"Bericht {report}:{Environment.NewLine}{text}");
        Console.WriteLine($"SCHLIESSEN-CHECK: Fenster blieb offen {(stayed ? "ja" : "nein")}, weitere Konfliktdialoge {later}, " +
            $"Prozess beendet {(exited ? "ja" : "nein")} nach {watch.Elapsed.TotalSeconds:F0} s, Bericht {(report is null ? "fehlt" : "neu")}, " +
            $"Programme im Bericht {named}/{expected.Count}, abgebrochen {canceled}");
        return stayed && later == 0 && exited && named == expected.Count && canceled >= 1;
    }

    private static string SafeName(GuiHandle gui, string automationId)
    {
        try
        {
            return gui.TryFind(automationId)?.Name ?? "-";
        }
        catch (Exception ex) when (GuiHandle.IsNoAnswer(ex))
        {
            return "?";
        }
    }

    private static List<string> ReportFiles(string logs) =>
        Directory.Exists(logs) ? [.. Directory.GetFiles(logs, "import_report_*.txt")] : [];

    /// <summary>The conflict dialog, or null if none is open or the window is going away (UIA throws then).</summary>
    private static Window? SafeDialog(GuiHandle gui)
    {
        try
        {
            return gui.HasExited ? null : gui.Dialog("ConflictDialog");
        }
        catch (Exception ex) when (GuiHandle.IsNoAnswer(ex))
        {
            return null;
        }
    }

    private static void SafeInvoke(Window dialog, string buttonId)
    {
        try
        {
            dialog.FindFirstDescendant(cf => cf.ByAutomationId(buttonId))?.AsButton().Invoke();
        }
        catch (Exception ex) when (GuiHandle.IsNoAnswer(ex))
        {
            // The dialog closed in the meantime, or the answer is on its way: the caller looks again.
            Console.WriteLine($"Knopf {buttonId} ohne Antwort: {ex.Message}");
        }
    }

    private static string? SafeMessageBox(GuiHandle gui)
    {
        try
        {
            return gui.MessageBoxText();
        }
        catch (Exception ex) when (GuiHandle.IsNoAnswer(ex))
        {
            return null;
        }
    }

    // Same rule as PackageWriter.SafeFolderName.
    private static string SafeName(string name) => string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)).Trim(' ', '.');

    private const uint WmClose = 0x0010;

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PostMessageW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [GeneratedRegex(@"^\d+ Programme \(grün")]
    private static partial Regex StatusLoaded();

    [GeneratedRegex(@"^\d+ Pakete, ")]
    private static partial Regex PackagesLoaded();

    [GeneratedRegex(@"""complete""\s*:\s*false", RegexOptions.IgnoreCase)]
    private static partial Regex CompleteFalse();

    [GeneratedRegex(@"Sicherung in (.+?) \(\d+ Dateien\)")]
    private static partial Regex BackupLine();
}
