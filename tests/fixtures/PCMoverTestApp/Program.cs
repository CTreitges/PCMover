using System.ServiceProcess;
using Microsoft.Win32;

// Test program for the E2E run (not part of PCMover):
//   pcmover-testapp            → checks its settings (registry + AppData), prints TESTAPP-OK, exit 0; otherwise exit 3
//   pcmover-testapp service    → runs as Windows service PCMoverTestSvc
//   pcmover-testapp task       → writes a file, used by the scheduled task PCMoverTestTask
var mode = args.FirstOrDefault() ?? "check";
switch (mode)
{
    case "service":
        ServiceBase.Run(new TestService());
        return 0;
    case "task":
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "PCMoverTestService");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "task-ran.txt"), DateTime.Now.ToString("O"));
        return 0;
    default:
        using (var key = Registry.CurrentUser.OpenSubKey(@"Software\PCMoverTestApp"))
        {
            var marker = key?.GetValue("Marker") as string;
            var settingsFile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PCMoverTestApp", "settings.txt");
            var settings = File.Exists(settingsFile) ? File.ReadAllText(settingsFile).Trim() : null;
            Console.WriteLine($"TESTAPP marker={marker ?? "-"} settings={settings ?? "-"}");
            if (marker is not null && settings is not null)
            {
                Console.WriteLine("TESTAPP-OK");
                return 0;
            }
            return 3;
        }
}

internal sealed class TestService : ServiceBase
{
    public TestService() => ServiceName = "PCMoverTestSvc";
}
