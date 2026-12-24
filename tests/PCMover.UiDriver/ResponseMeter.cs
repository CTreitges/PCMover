using System.Diagnostics;
using System.Runtime.InteropServices;

namespace PCMover.UiDriver;

/// <summary>
/// Measures how fast the window's UI thread answers: every 100 ms a WM_NULL via SendMessageTimeout (the message
/// Windows itself uses to decide "not responding"). Runs on its own thread, so the UIA calls do not delay it.
/// </summary>
internal sealed partial class ResponseMeter : IDisposable
{
    /// <summary>After this time without an answer the window counts as hanging; <see cref="Max"/> is then this value.</summary>
    public const int NoAnswerMs = 5000;

    private const uint WmNull = 0x0000;
    private const uint SmtoNormal = 0x0000;
    private readonly IntPtr _window;
    private readonly Thread _thread;
    private readonly List<double> _samples = [];
    private volatile bool _stop;

    public ResponseMeter(IntPtr window)
    {
        _window = window;
        _thread = new Thread(Loop) { IsBackground = true, Name = "ResponseMeter" };
        _thread.Start();
    }

    public int Count
    {
        get
        {
            lock (_samples)
            {
                return _samples.Count;
            }
        }
    }

    public double Max
    {
        get
        {
            lock (_samples)
            {
                return _samples.Count == 0 ? 0 : _samples.Max();
            }
        }
    }

    public void Stop()
    {
        _stop = true;
        _thread.Join();
    }

    public void Dispose()
    {
        if (!_stop)
        {
            Stop();
        }
    }

    private void Loop()
    {
        while (!_stop)
        {
            var watch = Stopwatch.StartNew();
            var ok = SendMessageTimeoutW(_window, WmNull, IntPtr.Zero, IntPtr.Zero, SmtoNormal, NoAnswerMs, out _) != IntPtr.Zero;
            var ms = ok ? watch.Elapsed.TotalMilliseconds : NoAnswerMs;
            lock (_samples)
            {
                _samples.Add(ms);
            }
            Thread.Sleep(100);
        }
    }

    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial IntPtr SendMessageTimeoutW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, uint flags, uint timeout, out IntPtr result);
}
