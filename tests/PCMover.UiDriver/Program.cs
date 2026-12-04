using System.Diagnostics;
using System.Text.RegularExpressions;
using FlaUI.Core.AutomationElements;

namespace PCMover.UiDriver;

/// <summary>
/// Scenario of the CI job "ui": GUI start, list with traffic light, parallel export of 4 programs with response time
/// measurement and the cancel of one, then import of the packages on the same VM (all installed → conflict dialog,
/// "nur Einstellungen" with backup). Prints UI-CHECK and KONFLIKT-CHECK, saves screenshots.
/// Call: pcmover-uidriver &lt;PCMover.exe&gt; &lt;screenshots&gt; &lt;exportordner&gt; &lt;abzubrechen&gt; &lt;programm&gt;...
/// </summary>
internal static partial class Program
{
    private const double LimitMs = 250;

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
            var importOk = Import(gui, exportDir, programs.Where(p => p != cancelTarget).ToList());
            ok = exportOk && importOk;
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
        gui.Click("BtnImport");

        var dialogs = 0;
        var options = 0;
        var watch = Stopwatch.StartNew();
        while (!gui.Text("TotalText").StartsWith("Import beendet", StringComparison.Ordinal))
        {
            if (watch.Elapsed > TimeSpan.FromMinutes(15))
            {
                throw new TimeoutException("Import endet nicht");
            }
            var dialog = gui.Dialog("ConflictDialog");
            if (dialog is not null)
            {
                var buttons = new[] { "BtnSkip", "BtnSettings", "BtnReplace" }
                    .Select(id => dialog.FindFirstDescendant(cf => cf.ByAutomationId(id)))
                    .ToList();
                if (dialogs == 0)
                {
                    options = buttons.Count(b => b is not null);
                    gui.Screenshot("05-konflikt-dialog.png");
                    Console.WriteLine($"Dialog: {dialog.FindFirstDescendant(cf => cf.ByAutomationId("ConflictQuestion"))?.Name}");
                }
                dialogs++;
                buttons[1]!.AsButton().Invoke();
                Thread.Sleep(300);
                continue;
            }
            if (SafeMessageBox(gui) is { } box)
            {
                throw new InvalidOperationException($"Unerwartete Meldung: {box}");
            }
            Thread.Sleep(200);
        }
        var report = gui.Value("TxtReport");
        gui.Screenshot("06-import-bericht.png", gui.Window);
        Console.WriteLine("Bericht:");
        Console.WriteLine(report);

        var backups = BackupLine().Matches(report).Select(m => m.Groups[1].Value.Trim())
            .Where(d => Directory.Exists(d) && Directory.EnumerateFiles(d, "*", SearchOption.AllDirectories).Any())
            .ToList();
        var settingsOnly = expected.Count(name => report.Contains($"{name}: nur Einstellungen", StringComparison.Ordinal));
        Console.WriteLine($"KONFLIKT-CHECK: Dialog {options} Optionen, Backup {(backups.Count > 0 ? "ja" : "nein")}, " +
            $"Dialoge {dialogs}, nur Einstellungen {settingsOnly}/{expected.Count}, Sicherungen mit Inhalt {backups.Count}");
        return options == 3 && backups.Count > 0 && dialogs == expected.Count && settingsOnly == expected.Count;
    }

    private static string? SafeMessageBox(GuiHandle gui)
    {
        try
        {
            return gui.MessageBoxText();
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or TimeoutException)
        {
            return null;
        }
    }

    // Same rule as PackageWriter.SafeFolderName.
    private static string SafeName(string name) => string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)).Trim(' ', '.');

    [GeneratedRegex(@"^\d+ Programme \(grün")]
    private static partial Regex StatusLoaded();

    [GeneratedRegex(@"^\d+ Pakete, ")]
    private static partial Regex PackagesLoaded();

    [GeneratedRegex(@"""complete""\s*:\s*false", RegexOptions.IgnoreCase)]
    private static partial Regex CompleteFalse();

    [GeneratedRegex(@"Sicherung in (.+?) \(\d+ Dateien\)")]
    private static partial Regex BackupLine();
}
