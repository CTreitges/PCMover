using System.Xml;
using System.Xml.Linq;

namespace PCMover.Core.Safety;

/// <summary>
/// Rights a scheduled task takes along to another PC. Who may change the task never comes from the package. The account
/// it runs as stays only if every PC has it; everything that gives the task other rights than the importing user has
/// is named for the report.
/// </summary>
public static class TaskRights
{
    // The same on every PC. A SID is the one spelling that Windows reads in every language.
    private static readonly Dictionary<string, string> BuiltInAccounts = new(StringComparer.OrdinalIgnoreCase)
    {
        ["S-1-5-18"] = ServiceAccounts.LocalSystem,
        ["S-1-5-19"] = ServiceAccounts.LocalService,
        ["S-1-5-20"] = ServiceAccounts.NetworkService,
    };

    private static readonly Dictionary<string, string> KnownGroups = new(StringComparer.OrdinalIgnoreCase)
    {
        ["S-1-5-32-544"] = "Administratoren",
        ["S-1-5-32-545"] = "Benutzer",
    };

    /// <summary>The task XML with the rights cleaned up (see <see cref="Clean"/>), or null if it cannot be read.</summary>
    /// <param name="rights">Gets the parts of the sentence "Aufgabe X läuft …" for the report.</param>
    public static string? Prepare(string taskXml, ICollection<string>? rights = null)
    {
        if (Parse(taskXml) is not { } doc)
        {
            return null;
        }
        Clean(doc, rights);
        return Text(doc);
    }

    /// <summary>
    /// Removes the security descriptor (it would let other accounts change the task) and every account except the
    /// built-in ones a task runs as: without its account a task of LocalService would run as the importing admin.
    /// </summary>
    internal static void Clean(XDocument doc, ICollection<string>? rights)
    {
        doc.Descendants().Where(e => e.Name.LocalName == "SecurityDescriptor").Remove();
        foreach (var user in doc.Descendants().Where(e => e.Name.LocalName == "UserId").ToList())
        {
            // No parent: went away with the element around it.
            if (user.Parent is not { } parent)
            {
                continue;
            }
            var account = user.Value.Trim();
            var runsAs = parent.Name.LocalName == "Principal";
            if (runsAs && BuiltInSid(account) is { } sid)
            {
                user.Value = sid;
                rights?.Add($"als {BuiltInAccounts[sid]}");
                continue;
            }
            if (runsAs && IsServiceAccount(account))
            {
                rights?.Add($"als importierender Benutzer statt unter dem Dienstkonto „{Printable(account)}“");
            }
            user.Remove();
        }
        foreach (var group in OfPrincipal(doc, "GroupId"))
        {
            var id = group.Value.Trim();
            rights?.Add($"für die Gruppe „{KnownGroups.GetValueOrDefault(id, Printable(id))}“");
        }
        if (OfPrincipal(doc, "RunLevel").Any(e => e.Value.Trim() != "LeastPrivilege"))
        {
            rights?.Add("mit höchsten Rechten");
        }
    }

    private static IEnumerable<XElement> OfPrincipal(XDocument doc, string name) =>
        doc.Descendants().Where(e => e.Name.LocalName == name && e.Parent?.Name.LocalName == "Principal");

    private static string? BuiltInSid(string account)
    {
        if (BuiltInAccounts.ContainsKey(account))
        {
            return account.ToUpperInvariant();
        }
        // Task Scheduler also takes the names without "NT AUTHORITY\".
        var name = ServiceAccounts.Transferable(account, "") ?? ServiceAccounts.Transferable($@"NT AUTHORITY\{account}", "");
        return BuiltInAccounts.FirstOrDefault(a => a.Value == name).Key;
    }

    /// <summary>
    /// Accounts of Windows and of services (NT SERVICE\x). Users of the source PC, its domain or Entra ID are the usual
    /// case and not worth a line in the report.
    /// </summary>
    private static bool IsServiceAccount(string account) =>
        account.StartsWith("S-1-", StringComparison.OrdinalIgnoreCase)
            ? !account.StartsWith("S-1-5-21-", StringComparison.OrdinalIgnoreCase) && !account.StartsWith("S-1-12-1-", StringComparison.OrdinalIgnoreCase)
            : account.StartsWith("NT ", StringComparison.OrdinalIgnoreCase) || account.StartsWith("NT-", StringComparison.OrdinalIgnoreCase);

    private static string Printable(string text) => string.Concat(text.Where(c => !char.IsControl(c)));

    internal static XDocument? Parse(string taskXml)
    {
        try
        {
            return XDocument.Parse(taskXml, LoadOptions.PreserveWhitespace);
        }
        catch (XmlException)
        {
            return null;
        }
    }

    internal static string Text(XDocument doc) =>
        doc.Declaration is null ? doc.ToString(SaveOptions.DisableFormatting) : doc.Declaration + doc.ToString(SaveOptions.DisableFormatting);
}
