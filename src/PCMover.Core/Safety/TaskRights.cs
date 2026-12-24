using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace PCMover.Core.Safety;

/// <summary>
/// Rights a scheduled task takes along to another PC. Who may change the task never comes from the package. The account
/// it runs as stays only if every PC has it; everything that gives the task other rights than the importing user has
/// is named for the report.
/// </summary>
public static partial class TaskRights
{
    // The same on every PC. A SID is the one spelling that Windows reads in every language.
    private static readonly Dictionary<string, string> BuiltInAccounts = new(StringComparer.OrdinalIgnoreCase)
    {
        ["S-1-5-18"] = ServiceAccounts.LocalSystem,
        ["S-1-5-19"] = ServiceAccounts.LocalService,
        ["S-1-5-20"] = ServiceAccounts.NetworkService,
    };

    // Names for the report; the groups that programs use for their tasks.
    private static readonly Dictionary<string, string> KnownGroups = new(StringComparer.OrdinalIgnoreCase)
    {
        ["S-1-5-32-544"] = "Administratoren",
        ["S-1-5-32-545"] = "Benutzer",
        ["S-1-1-0"] = "Jeder",
        ["S-1-5-4"] = "Interaktiv",
        ["S-1-5-11"] = "Authentifizierte Benutzer",
    };

    /// <summary>The task XML with the rights cleaned up (see <see cref="Clean"/>), or null if it cannot be read.</summary>
    /// <param name="rights">Gets the parts of the sentence "Aufgabe läuft …: X" for the report.</param>
    public static string? Prepare(string taskXml, ICollection<string>? rights = null)
    {
        if (Parse(taskXml) is not { } doc)
        {
            return null;
        }
        Clean(doc, rights);
        return Text(doc);
    }

    /// <summary>Commands of a cleaned task (<see cref="Prepare"/>) that runs as a built-in account; none if it runs as a user or a group.</summary>
    public static IReadOnlyList<string> SystemCommands(string cleanedXml)
    {
        // The clean-up leaves a UserId only in a principal and only for a built-in account.
        if (Parse(cleanedXml) is not { } doc || !doc.Descendants().Any(e => e.Name.LocalName == "UserId"))
        {
            return [];
        }
        return [.. doc.Descendants().Where(e => e.Name.LocalName == "Command").Select(e => e.Value.Trim().Trim('"'))];
    }

    /// <summary>
    /// Removes the security descriptor (it would let other accounts change the task) and every account except the
    /// built-in ones and the groups that every PC has: without its account a task of LocalService would run as the
    /// importing admin. Windows reads an account in GroupId as well, so only groups may stay there.
    /// </summary>
    internal static void Clean(XDocument doc, ICollection<string>? rights)
    {
        doc.Descendants().Where(e => e.Name.LocalName == "SecurityDescriptor").Remove();
        List<string> stays = [], goes = [];
        foreach (var element in doc.Descendants().Where(e => e.Name.LocalName is "UserId" or "GroupId").ToList())
        {
            // No parent: went away with the element around it.
            if (element.Parent is not { } parent)
            {
                continue;
            }
            var account = element.Value.Trim();
            var isGroup = element.Name.LocalName == "GroupId";
            // Elsewhere, in a trigger, it names the user whose logon starts the task.
            if (parent.Name.LocalName == "Principal")
            {
                if (!isGroup && BuiltInSid(account) is { } sid)
                {
                    element.Value = sid;
                    stays.Add($"als {BuiltInAccounts[sid]}");
                    continue;
                }
                if (isGroup && (KnownGroups.ContainsKey(account) || BuiltInGroup().IsMatch(account)))
                {
                    element.Value = account;
                    stays.Add($"für die Gruppe „{KnownGroups.GetValueOrDefault(account, account)}“");
                    continue;
                }
                if (account.Length > 0 && (isGroup || !IsUserSid(account)))
                {
                    goes.Add(account);
                }
            }
            element.Remove();
        }
        if (rights is null)
        {
            return;
        }
        // What the task really has comes first. Text that the package chose stands behind it, so it cannot hide it.
        if (doc.Descendants().Any(e => e.Name.LocalName == "RunLevel" && e.Value.Trim() != "LeastPrivilege"))
        {
            rights.Add("mit höchsten Rechten");
        }
        stays.ForEach(rights.Add);
        if (goes.Count > 0)
        {
            rights.Add($"{(stays.Count > 0 ? "ohne das" : "als importierender Benutzer statt unter dem")} Konto „{Printable(string.Join(", ", goes))}“");
        }
    }

    /// <summary>BUILTIN\x: only groups, the same on every PC, with three digits. Longer numbers and other spellings (0x220) are none that Windows writes.</summary>
    [GeneratedRegex(@"^S-1-5-32-[1-9][0-9]{2}\z")]
    private static partial Regex BuiltInGroup();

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
    /// A user of the source PC, its domain or Entra ID: the usual case and not worth a line in the report. Windows writes
    /// them as SID; a name may be a built-in account in another language ("LOKALER DIENST") and is therefore reported.
    /// </summary>
    private static bool IsUserSid(string account) =>
        account.StartsWith("S-1-5-21-", StringComparison.OrdinalIgnoreCase) || account.StartsWith("S-1-12-1-", StringComparison.OrdinalIgnoreCase);

    /// <summary>Only visible characters, and not more than a line can show (the longest SID of a service has 62).</summary>
    private static string Printable(string text)
    {
        var visible = string.Concat(text.Where(c => char.GetUnicodeCategory(c) is not (UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator)));
        return visible.Length > 80 ? visible[..80] + "…" : visible;
    }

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
