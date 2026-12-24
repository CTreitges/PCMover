using System.Diagnostics;
using System.Runtime.InteropServices;
using FlaUI.Core;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Capturing;
using FlaUI.Core.Definitions;
using FlaUI.Core.Exceptions;
using FlaUI.Core.Input;
using FlaUI.Core.Tools;
using FlaUI.UIA3;

namespace PCMover.UiDriver;

// Context7: /flaui/flaui v5.0.0 - Application.Launch, GetMainWindow, FindFirstDescendant(cf => cf.ByAutomationId), Retry.WhileNull, Capture.
/// <summary>The running PCMover window as seen through UI Automation, with the waits and reads the scenario needs.</summary>
internal sealed class GuiHandle : IDisposable
{
    private readonly Application _app;
    private readonly string _screens;

    public GuiHandle(string exe, string screens)
    {
        _screens = screens;
        Directory.CreateDirectory(screens);
        Automation = new UIA3Automation();
        _app = Application.Launch(exe);
        Window = _app.GetMainWindow(Automation, TimeSpan.FromSeconds(60)) ?? throw new InvalidOperationException("Hauptfenster erscheint nicht");
        Handle = Window.Properties.NativeWindowHandle.Value;
    }

    public UIA3Automation Automation { get; }
    public Window Window { get; }
    public IntPtr Handle { get; }
    public int Screenshots { get; private set; }

    public AutomationElement Find(string automationId, int seconds = 30) =>
        Retry.WhileNull(() => Window.FindFirstDescendant(cf => cf.ByAutomationId(automationId)),
            TimeSpan.FromSeconds(seconds), TimeSpan.FromMilliseconds(200), throwOnTimeout: true, ignoreException: true,
            timeoutMessage: $"Element {automationId} nicht gefunden").Result!;

    public AutomationElement? TryFind(string automationId) => Window.FindFirstDescendant(cf => cf.ByAutomationId(automationId));

    /// <summary>A label's UIA name is its text.</summary>
    public string Text(string automationId) => Find(automationId).Name ?? "";

    public void SetText(string automationId, string text) => Find(automationId).Patterns.Value.Pattern.SetValue(text);

    public string Value(string automationId) => Find(automationId).Patterns.Value.Pattern.Value.Value ?? "";

    public void Click(string automationId) => Find(automationId).AsButton().Invoke();

    public double BarValue(string automationId) => Find(automationId).Patterns.RangeValue.Pattern.Value.Value;

    public void SelectTab(string title) =>
        Window.FindFirstDescendant(cf => cf.ByControlType(ControlType.TabItem).And(cf.ByName(title)))!.AsTabItem().Select();

    /// <summary>Ticks a list row: Toggle pattern if the row offers it, otherwise select it and press space.</summary>
    public void Tick(string listId, string itemName)
    {
        var list = Find(listId);
        var item = Retry.WhileNull(() => list.FindFirstChild(cf => cf.ByName(itemName)), TimeSpan.FromSeconds(10),
            throwOnTimeout: true, ignoreException: true, timeoutMessage: $"Zeile {itemName} fehlt").Result!;
        if (item.Patterns.Toggle.TryGetPattern(out var toggle))
        {
            if (toggle.ToggleState.Value != ToggleState.On)
            {
                toggle.Toggle();
            }
        }
        else
        {
            item.AsListBoxItem().Select();
            FlaUI.Core.Input.Keyboard.Type(FlaUI.Core.WindowsAPI.VirtualKeyShort.SPACE);
        }
        Wait.UntilInputIsProcessed();
    }

    /// <summary>Modal window of this process with the given automation id (WinForms dialog), if open.</summary>
    public Window? Dialog(string automationId)
    {
        var inWindow = Window.FindFirstDescendant(cf => cf.ByAutomationId(automationId));
        if (inWindow is not null)
        {
            return inWindow.AsWindow();
        }
        return Automation.GetDesktop()
            .FindFirstChild(cf => cf.ByAutomationId(automationId).And(cf.ByProcessId(_app.ProcessId)))?.AsWindow();
    }

    public bool HasExited => _app.HasExited;

    /// <summary>Presses a button of this process's message box by its Win32 id (6 = Yes, 7 = No, language-neutral).</summary>
    public bool PressMessageBoxButton(string buttonId)
    {
        var box = Automation.GetDesktop().FindFirstChild(cf => cf.ByProcessId(_app.ProcessId).And(cf.ByClassName("#32770")))
            ?? Window.FindFirstChild(cf => cf.ByClassName("#32770"));
        var button = box?.FindFirstDescendant(cf => cf.ByAutomationId(buttonId));
        if (button is null)
        {
            return false;
        }
        try
        {
            button.AsButton().Invoke();
        }
        catch (Exception ex) when (IsNoAnswer(ex))
        {
            // The box closed before it could answer; the caller checks what follows from the button.
            Console.WriteLine($"Knopf {buttonId} ohne Antwort: {ex.Message}");
        }
        return true;
    }

    /// <summary>Any message box of this process (title "PCMover"), which would block the scenario.</summary>
    public string? MessageBoxText()
    {
        var box = Automation.GetDesktop().FindFirstChild(cf => cf.ByProcessId(_app.ProcessId).And(cf.ByClassName("#32770")))
            ?? Window.FindFirstChild(cf => cf.ByClassName("#32770"));
        return box is null ? null : string.Join(" | ", box.FindAllDescendants(cf => cf.ByControlType(ControlType.Text)).Select(t => t.Name));
    }

    public void Screenshot(string file, AutomationElement? element = null)
    {
        var image = element is null ? Capture.Screen() : Capture.Element(element);
        image.ToFile(Path.Combine(_screens, file));
        Screenshots++;
        Console.WriteLine($"Bildschirmfoto {file}");
    }

    /// <summary>
    /// UI Automation got no answer, mostly because the window is going away. FlaUI turns some of the COM errors into a
    /// TimeoutException or a Win32Exception (both COMException and Win32Exception are an ExternalException).
    /// </summary>
    public static bool IsNoAnswer(Exception ex) => ex is ExternalException or TimeoutException or InvalidOperationException or FlaUIException;

    /// <summary>Waits for the condition; a window that does not answer while it is asked counts as "not yet".</summary>
    public static void WaitUntil(Func<bool> condition, int seconds, string what, Action? onPoll = null)
    {
        bool Holds()
        {
            try
            {
                return condition();
            }
            catch (Exception ex) when (IsNoAnswer(ex))
            {
                Console.WriteLine($"Ohne Antwort beim Warten auf {what}: {ex.Message}");
                return false;
            }
        }
        var watch = Stopwatch.StartNew();
        while (!Holds())
        {
            if (watch.Elapsed > TimeSpan.FromSeconds(seconds))
            {
                throw new TimeoutException($"Zeitüberschreitung: {what}");
            }
            onPoll?.Invoke();
            Thread.Sleep(200);
        }
    }

    public void Dispose()
    {
        try
        {
            _app.Close();
            if (!_app.HasExited)
            {
                _app.Kill();
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or COMException)
        {
            // Already gone.
        }
        Automation.Dispose();
        _app.Dispose();
    }
}
