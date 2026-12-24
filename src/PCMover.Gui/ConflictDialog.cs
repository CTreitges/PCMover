using PCMover.Core.Model;
using PCMover.Core.Packaging;
using PCMover.Core.Safety;
using PCMover.Windows;

namespace PCMover.Gui;

/// <summary>Asked per package whose program is already installed or whose folder already holds files: skip, settings only or replace.</summary>
internal sealed class ConflictDialog : Form
{
    private ConflictChoice _choice = ConflictChoice.Skip;

    private ConflictDialog(string title, string text, string replaceText, string backupRoot)
    {
        Name = "ConflictDialog";
        Text = $"{title} – PCMover";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(12);

        var layout = new TableLayoutPanel { AutoSize = true, ColumnCount = 2, Dock = DockStyle.Fill };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 190));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 360));

        var question = new Label
        {
            Name = "ConflictQuestion",
            Text = text,
            // Names and folders may hold a "&", which a label would swallow.
            UseMnemonic = false,
            AutoSize = true,
            MaximumSize = new Size(550, 0),
            Font = new Font(Font.FontFamily, 10, FontStyle.Bold),
            Margin = new Padding(3, 3, 3, 12),
        };
        layout.Controls.Add(question, 0, 0);
        layout.SetColumnSpan(question, 2);

        AddOption(layout, 1, "BtnSkip", "Überspringen", "Nichts wird geändert.", ConflictChoice.Skip);
        AddOption(layout, 2, "BtnSettings", "Nur Einstellungen", "Programm bleibt, Einstellungen (AppData, Benutzer-Registry) werden übernommen.", ConflictChoice.SettingsOnly);
        AddOption(layout, 3, "BtnReplace", "Komplett ersetzen", replaceText, ConflictChoice.Replace);

        var backup = new Label
        {
            Name = "ConflictBackupNote",
            Text = $"Vor jedem Schreiben sichert PCMover die betroffenen Dateien und Registry-Werte nach\n{backupRoot}\nNichts wird still überschrieben.",
            AutoSize = true,
            MaximumSize = new Size(550, 0),
            ForeColor = Color.DimGray,
            Margin = new Padding(3, 12, 3, 3),
        };
        layout.Controls.Add(backup, 0, 4);
        layout.SetColumnSpan(backup, 2);
        Controls.Add(layout);
    }

    /// <summary>Shows the dialog modal over <paramref name="owner"/>; closing it with X means skip.</summary>
    public static ConflictChoice Ask(IWin32Window owner, PackageManifest manifest, string installedName, string backupRoot) =>
        Ask(owner, new ConflictDialog("Programm schon installiert",
            installedName.Equals(manifest.ProgramName, StringComparison.OrdinalIgnoreCase)
                ? $"{Named(manifest)} ist auf diesem PC schon installiert. Was soll PCMover tun?"
                : $"{Named(manifest)} ist auf diesem PC schon installiert (als „{installedName}“). Was soll PCMover tun?",
            "Programm neu installieren bzw. Dateien ersetzen, dann Einstellungen übernehmen.",
            backupRoot));

    /// <summary>The same for a folder that is there already: it may belong to another program. The folder and the warning stand in front of the text from the package.</summary>
    public static ConflictChoice Ask(IWin32Window owner, PackageManifest manifest, OccupiedFolder occupied, string backupRoot) =>
        Ask(owner, new ConflictDialog("Ordner schon vorhanden",
            $"{occupied.Description}. Gehören sie zu einem anderen Programm, bitte überspringen. Was soll PCMover mit {Named(manifest)} tun?",
            "In diesen Ordner schreiben und gleichnamige Dateien ersetzen, dann Einstellungen übernehmen.",
            backupRoot));

    /// <summary>With the version, because two packages may carry the same name.</summary>
    private static string Named(PackageManifest manifest) =>
        $"„{ReportText.Printable(manifest.ProgramName)}“{(string.IsNullOrWhiteSpace(manifest.DisplayVersion) ? "" : $" (Paket mit Version {ReportText.Printable(manifest.DisplayVersion)})")}";

    private static ConflictChoice Ask(IWin32Window owner, ConflictDialog conflict)
    {
        using var dialog = conflict;
        dialog.ShowDialog(owner);
        return dialog._choice;
    }

    private void AddOption(TableLayoutPanel layout, int row, string name, string text, string description, ConflictChoice choice)
    {
        var button = new Button { Name = name, Text = text, Dock = DockStyle.Fill, Height = 34, Margin = new Padding(3, 4, 10, 4) };
        button.Click += (_, _) =>
        {
            _choice = choice;
            DialogResult = DialogResult.OK;
        };
        if (choice == ConflictChoice.Skip)
        {
            CancelButton = button;
            AcceptButton = button;
        }
        var label = new Label { Text = description, AutoSize = true, MaximumSize = new Size(360, 0), Anchor = AnchorStyles.Left };
        layout.Controls.Add(button, 0, row);
        layout.Controls.Add(label, 1, row);
    }
}
