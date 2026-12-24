using PCMover.Core.Model;
using PCMover.Core.Rating;

namespace PCMover.Core.Tests;

public class RatingTests
{
    private static ProgramInfo Program(Action<ProgramInfo>? change = null)
    {
        var p = new ProgramInfo
        {
            Name = "Notepad++",
            WingetId = "Notepad++.Notepad++",
            InstallLocation = @"C:\Program Files\Notepad++",
            InstallLocationExists = true,
            InstallLocationKnownRoot = true,
            EstimatedBytes = 10_000_000,
        };
        change?.Invoke(p);
        return p;
    }

    [Fact]
    public void WingetProgramWithoutServicesIsGreen()
    {
        var (rating, reasons) = PortabilityRater.Rate(Program());
        Assert.Equal(Portability.Green, rating);
        Assert.Empty(reasons);
    }

    [Fact]
    public void ProgramWithoutWingetIsYellow()
    {
        var (rating, reasons) = PortabilityRater.Rate(Program(p => p.WingetId = null));
        Assert.Equal(Portability.Yellow, rating);
        Assert.Contains(reasons, r => r.Contains("winget"));
    }

    [Fact]
    public void ServiceNeedsAdminAndIsYellow() =>
        Assert.Equal(Portability.Yellow, PortabilityRater.Rate(Program(p => p.ServiceCount = 1)).Rating);

    [Fact]
    public void DriverIsRedEvenWithWinget()
    {
        var (rating, reasons) = PortabilityRater.Rate(Program(p => { p.ServiceCount = 1; p.DriverServiceCount = 1; }));
        Assert.Equal(Portability.Red, rating);
        Assert.Contains(reasons, r => r.Contains("Treiber"));
    }

    [Fact]
    public void StoreAppIsRed() =>
        Assert.Equal(Portability.Red, PortabilityRater.Rate(Program(p => p.InstallLocation = @"C:\Program Files\WindowsApps\Foo_1.0")).Rating);

    [Fact]
    public void NothingToTransferIsRed() =>
        Assert.Equal(Portability.Red, PortabilityRater.Rate(Program(p => { p.WingetId = null; p.InstallLocationExists = false; })).Rating);

    // The import refuses the folder, so only winget can bring the program (OneDrive below AppData\Local\Microsoft).
    [Fact]
    public void ProgramInAFolderTheImportRefusesNeedsWinget()
    {
        const string problem = "Installationsordner „X“ liegt falsch";
        var (withWinget, note) = PortabilityRater.Rate(Program(p => p.InstallFolderProblem = problem));
        var (without, reasons) = PortabilityRater.Rate(Program(p => { p.InstallFolderProblem = problem; p.WingetId = null; }));

        Assert.Equal(Portability.Yellow, withWinget);
        Assert.Contains(note, r => r.StartsWith(problem, StringComparison.Ordinal) && r.Contains("winget installiert", StringComparison.Ordinal));
        Assert.Equal(Portability.Red, without);
        Assert.Contains(reasons, r => r.StartsWith(problem, StringComparison.Ordinal));
    }

    [Fact]
    public void LargeProgramIsYellow() =>
        Assert.Equal(Portability.Yellow, PortabilityRater.Rate(Program(p => p.EstimatedBytes = 5L * 1024 * 1024 * 1024)).Rating);
}
