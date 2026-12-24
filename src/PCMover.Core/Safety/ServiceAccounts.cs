namespace PCMover.Core.Safety;

/// <summary>
/// Accounts a service can take along to another PC (audit P-4). Without an account Windows creates a service as
/// LocalSystem, so a service that ran with few rights would get the highest ones on the target PC.
/// </summary>
public static class ServiceAccounts
{
    public const string LocalSystem = "LocalSystem";
    public const string LocalService = @"NT AUTHORITY\LocalService";
    public const string NetworkService = @"NT AUTHORITY\NetworkService";

    /// <summary>Spellings Windows accepts for the built-in accounts, which exist on every PC and have no password.</summary>
    private static readonly Dictionary<string, string> BuiltIn = new(StringComparer.OrdinalIgnoreCase)
    {
        [LocalSystem] = LocalSystem,
        [@".\LocalSystem"] = LocalSystem,
        [@"NT AUTHORITY\SYSTEM"] = LocalSystem,
        [LocalService] = LocalService,
        [@"NT AUTHORITY\LOCAL SERVICE"] = LocalService,
        [NetworkService] = NetworkService,
        [@"NT AUTHORITY\NETWORK SERVICE"] = NetworkService,
    };

    /// <summary>
    /// The account to create the service with: a built-in one or the service's own virtual account (NT SERVICE\name).
    /// Null for every other account: the target PC does not know it or needs its password, and LocalSystem is no
    /// replacement.
    /// </summary>
    public static string? Transferable(string? account, string serviceName)
    {
        if (account is null)
        {
            return null;
        }
        if (BuiltIn.TryGetValue(account, out var builtIn))
        {
            return builtIn;
        }
        var own = $@"NT SERVICE\{serviceName}";
        return account.Equals(own, StringComparison.OrdinalIgnoreCase) ? own : null;
    }
}
