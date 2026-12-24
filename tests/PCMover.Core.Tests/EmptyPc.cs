using PCMover.Core.Model;

namespace PCMover.Core.Tests;

/// <summary>A target PC without any folders, for tests of rules that do not depend on what is there.</summary>
internal static class EmptyPc
{
    public static string Resolve(KnownRoot root) => Path.Combine(Path.GetTempPath(), "pcmover-empty-pc", root.ToString());
}
