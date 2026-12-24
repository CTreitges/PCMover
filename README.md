# PCMover 3 – Programme von einem Windows-PC auf einen anderen umziehen

PCMover exportiert installierte Programme samt Einstellungen auf dem alten PC und importiert sie auf dem neuen.
Programme mit winget-ID werden auf dem Ziel-PC frisch installiert, danach übernimmt PCMover ihre Einstellungen.
Programme ohne winget-ID werden als Datei-Klon übertragen. Vor dem Export zeigt eine Ampel, was sich übertragen lässt.

Version 3 ist ein Neubau in C#/.NET 10. Die PowerShell-Version 2.0.0 liegt weiter im
[Release v2.0.0](https://github.com/CTreitges/PCMover/releases/tag/v2.0.0); ihre Pakete kann Version 3 nicht lesen.

## Download und Start

1. `PCMover.exe` aus dem [neuesten Release](https://github.com/CTreitges/PCMover/releases/latest) laden.
2. Doppelklick. Die EXE bringt .NET mit, es muss nichts installiert werden (Windows 10/11, 64 Bit).
3. Windows SmartScreen warnt, weil die EXE nicht signiert ist: „Weitere Informationen“ → „Trotzdem ausführen“.

Für den Import braucht PCMover meist Administratorrechte (Dienste, Aufgaben, Programme-Ordner, HKLM). Fehlen sie,
nennt PCMover vor dem Start, welche Teile Admin brauchen, und bietet den Neustart als Administrator an.

## Exportieren (alter PC)

1. Tab „Exportieren“: die Liste zeigt alle Programme mit Ampel, Größe und winget-ID.
2. Programme anhaken, Zielordner wählen, Anzahl gleichzeitiger Exporte einstellen (1–8, Standard: bis 4).
3. „Exportieren“: jedes Programm hat eine eigene Zeile mit Fortschrittsleiste, Status, Restzeit und „Abbrechen“;
   darunter steht die Gesamtleiste. Die Leisten rechnen nach Bytes und laufen nie rückwärts.
4. Das Fenster bleibt während des Exports bedienbar. Abbrechen stoppt nur das eine Programm; sein Paket gilt als
   unvollständig und wird beim Import abgelehnt. Fehler eines Programms halten die anderen nicht an.

Jedes Programm wird ein eigener Ordner im Zielordner. Diesen Ordner per USB-Stick oder Netzwerk auf den neuen PC
kopieren.

**Pakete sind nicht verschlüsselt.** Einstellungen aus AppData und Registry liegen darin so, wie das Programm sie
gespeichert hat. Darunter können Anmeldedaten sein, z. B. Zugriffsschlüssel oder Passwörter. Wer das Paket lesen kann,
kann sie auslesen. Bewahre Pakete nur dort auf, wo sonst niemand lesen kann, und lösche sie nach dem Umzug.

## Importieren (neuer PC)

1. Tab „Importieren“: Paketordner wählen, „Pakete laden“. Jedes Paket erscheint mit Ampel, Inhalt und Prüfergebnis.
2. Einstellungen: „winget verwenden“ (Standard an), „Ohne winget: Datei-Klon versuchen“ (wenn winget fehlt oder ein
   Programm dort nicht installierbar ist), „Dienste/Aufgaben mit Befehlen außerhalb des Programms erlauben“ (Standard
   aus).
3. „Importieren“. Ist ein Programm schon installiert, fragt PCMover je Programm: „Überspringen“, „Nur Einstellungen“
   oder „Komplett ersetzen“. Nichts wird still überschrieben. Dieselbe Frage kommt, wenn der Programmordner schon Dateien
   enthält und nicht sicher zu dem Programm gehört, das du ersetzt: Er kann ein Rest sein oder einem Programm gehören, das
   Windows seinen Ordner nicht nennt (PowerShell, Node.js). Es genügt, wenn in einem Ordner darüber Dateien liegen, etwa im
   Ordner des Herstellers. Installiert winget das Programm, entfällt diese Frage, weil
   PCMover dann keinen Programmordner kopiert. Gehört der Ordner sicher einem anderen Programm, wird das Paket abgelehnt.
4. Vor jedem Schreiben sichert PCMover die betroffenen Dateien und Registry-Werte nach
   `Dokumente\PCMover_Backups\<Programm>_<Zeit>`. Am Ende steht ein Bericht je Programm.

Registry-Werte und PATH-Einträge des Ziel-PCs, die das Paket nicht nennt, bleiben unverändert.

## Die Ampel

| Farbe | Bedeutung | Beispiele |
|---|---|---|
| Grün | portierbar | Programm mit winget-ID |
| Gelb | portierbar mit Hinweis | keine winget-ID (Datei-Klon), Ordner außerhalb von „Programme“, Windows-Dienst (Import braucht Admin), sehr groß |
| Rot | nicht portierbar, wird nicht exportiert | Treiber und Kernel-Dienste, Windows-Komponenten, Microsoft-Store-Apps, weder Ordner noch winget-ID, Ordner, den der Import ablehnt (`ProgramData`, Benutzerordner, `AppData\…\Microsoft`), ohne winget-ID |

Rote Programme zeigen ihren Grund in der Liste. „Alle anzeigen“ blendet auch rote Laufzeit- und Systempakete ein.

## Was ein Paket enthält (Format v3)

- `manifest.json` mit `formatVersion: 3`: Programmname, Version, winget-ID, Installationsort, Ampel, Liste aller
  Dateien mit Größe und SHA-256, PATH-Einträge, Dienste mit dem Namen ihres Kontos, geplante
  Aufgaben.
- Programmordner (nur beim Datei-Klon), AppData (Roaming, Local, LocalLow), Registry-Schlüssel des Programms
  (`registry/registry.json`), Verknüpfungen aus Startmenü und Desktop, Aufgaben als XML.
- `export_log.txt`: jede Komponente steht genau einmal darin (kopiert, übersprungen oder Fehler).

Beim Import prüft PCMover jedes Paket: Hash jeder Datei, keine Pfade außerhalb der bekannten Ordner (kein `..`),
Registry nur unterhalb des Programms. Ein Installationsordner direkt auf `C:\` darf nicht über eine
Ordner-Verknüpfung (Junction) führen, sonst wird das Paket abgelehnt: Auf deutschem Windows ist `C:\Programme` nur
ein zweiter Name für `C:\Program Files`. Dateien hinter einer Junction innerhalb dieses Ordners und Verknüpfungen
hinter einer Junction in Startmenü oder Desktop werden ausgelassen und im Bericht als gesperrt genannt. Eigene
Junctions unter AppData oder `C:\Program Files` funktionieren weiter. Unter AppData sind `Microsoft`, `Packages` und
`Temp` keine Installationsordner, weil Windows und Office von dort selbst Dateien starten; erlaubt bleiben
`Local\Programs\<Name>` und die portablen Programme von winget (`Local\Microsoft\WinGet\Packages\<Name>`). Hast du
Dokumente, Desktop oder AppData an einen Ort direkt unter `C:\` verlegt, ist auch dieser kein Installationsordner.
Ebenso `WindowsPowerShell` unter „Programme“: Von dort lädt Windows PowerShell Module für alle Benutzer. Ein
Programm in einem Ordner, den der Import ablehnt, kommt ohne Programmordner ins Paket, und winget installiert es neu. Gesperrt ist ein oberster Ordner unter
AppData, der nach AppData zurückführt (deutsches Windows: `AppData\Local\Anwendungsdaten`). Schlüssel wie `…\Run`,
`Winlogon` oder Image File Execution Options werden gesperrt und im Bericht genannt. Dasselbe gilt für Bereiche,
über die andere Programme Dateien laden, egal wie das Paket heißt: `Khronos` (Vulkan, OpenCL, OpenXR), `ODBC`,
`JavaSoft`, `dotnet`, `Intel\MediaSDK`, `ASIO`, `VST`, `MozillaPlugins`, `NativeMessagingHosts`, `PKCS11Modules` und
die Erweiterungen der Browser. Hat der Ziel-PC unter derselben Kennung schon einen Eintrag eines anderen Programms
(oder einen ohne Namen) in der Liste der installierten Apps, bleibt er unverändert; vorhandene Befehle zum
Deinstallieren ersetzt der Import nie. Einstellungsdateien schreibt der Import nur in die AppData-Ordner und nicht
ins Startmenü; in Startmenü, Autostart-Ordner und Desktop kommen nur Verknüpfungen (`.lnk`), und nur dorthin.
Dokumente kommen nur in den Ordner des Programms unter „Dokumente“, nie in `WindowsPowerShell` (dort liegt das
Profil, das PowerShell bei jedem Start ausführt) und nicht über eine Junction. Eine andere Datei mit einem solchen Ziel wird ausgelassen und im
Bericht als gesperrt genannt. „Nur Einstellungen“ schreibt damit nichts in den Autostart-Ordner. Nennt ein Paket
dasselbe Ziel zweimal, wird es abgelehnt.
v2-Pakete werden mit dem Hinweis „mit PCMover v2 erstellt … Bitte mit PCMover v3 neu exportieren“
abgelehnt, unvollständige Pakete ebenso.

**Grenze der Prüfung:** Die Hashes stehen im Paket selbst (`manifest.json`). Die Prüfung erkennt beschädigte und
versehentlich geänderte Dateien. Sie erkennt nicht, wenn jemand Dateien und Manifest gemeinsam ändert. Ein Paket ist
deshalb so vertrauenswürdig wie der Ort, an dem es liegt: Importiere nur Pakete, die du selbst exportiert hast, und
bewahre sie dort auf, wo sonst niemand schreiben kann (kein gemeinsamer Netz- oder Cloud-Ordner, kein Ordner direkt
unter `C:\`). Ein Import legt Programmdateien, Verknüpfungen, Dienste und Aufgaben an; Dienste laufen mit
dem Konto aus dem Paket, oft mit Systemrechten. Lief ein Dienst unter einem Benutzerkonto, legt der Import ihn nicht an
und nennt ihn im Bericht: Das Passwort steht nicht im Paket. Liegt das Programm im Benutzerprofil, legt er weder
Dienste noch Aufgaben mit Systemkonto an und nennt sie im Bericht: Die Datei ließe sich dort ohne Administratorrechte
austauschen. Bei einem Ordner direkt unter `C:\` legt er sie an und schreibt in den Bericht, dass dort meist jeder
Benutzer Dateien ändern kann. Dasselbe steht dort, wenn ein solcher Ordner in den System-PATH kommt. Ein PATH-Eintrag mit Semikolon oder
Prozentzeichen macht das Paket ungültig, weil Windows darin einen anderen Ordner lesen würde. Eine Aufgabe eines Benutzers läuft danach als
importierender Benutzer. Läuft sie als Systemkonto, für eine Gruppe oder mit höchsten Rechten, steht das im Bericht,
ebenso ein anderes Konto, das wegfällt.
Wer die Aufgabe ändern darf, übernimmt der Import nie aus dem Paket.

## Kommandozeile

Für Skripte und die Tests gibt es `pcmover-cli.exe` (nicht im Release, Bau siehe unten):

```
pcmover-cli list [--json]
pcmover-cli export --out <ordner> [--parallel <n>] <programm> [<programm> ...]
pcmover-cli check --from <ordner>
pcmover-cli import --from <ordner> [--conflict skip|settings|replace] [--no-winget] [--no-fallback]
                   [--allow-external-commands] [--backup <ordner>] [<programm> ...]
```

`--conflict` (Standard `skip`) gilt für schon installierte Programme und für Programmordner, die schon Dateien enthalten.

Exit-Code 0 = alles in Ordnung, 1 = mindestens ein Programm fehlgeschlagen, 2 = falscher Aufruf.

## Grenzen

- Datei-Klon: Programme ohne winget-ID können auf dem Ziel-PC Laufzeitbibliotheken vermissen (darum gelb).
- Lizenzen, die an die Hardware gebunden sind, und Treiber lassen sich nicht übertragen; Treiber sind rot.
- Datei-Zuordnungen (`HKCR\Applications\<exe>\shell`) übernimmt PCMover nicht; die setzt der winget-Installer.
- Die winget-Wahl ist ein Schalter vor dem Import („Ohne winget: Datei-Klon versuchen“), keine Rückfrage je Programm.
- Die Meldung „Adminrechte fehlen“ und der Neustart als Administrator liefen in den automatischen Tests nie, weil
  der Testrechner immer Admin ist.
- Schließen während eines Exports oder Imports fragt nach und bricht dann ab, wartet aber nicht, bis der laufende
  Schritt sauber beendet ist. Darum während eines Imports das Fenster offen lassen.
- PCMover hängt PATH-Einträge nur an und behält den Typ des Werts bei. Ein Installer, den winget danach startet, kann
  den System-PATH aber selbst neu schreiben. Ein MSI-Installer hat dabei einen System-PATH ohne `%`-Eintrag auf `REG_SZ`
  gesetzt. Das ist das Verhalten des Installers, nicht das von PCMover.
- Allgemeine Benutzerdaten (Dokumente, Bilder) zieht PCMover nicht um, nur programmbezogene Ordner.
- Nur Windows 10/11 x64. Die EXE ist nicht signiert.

## Bauen und testen

Voraussetzung: .NET 10 SDK.

```
dotnet test PCMover.sln
dotnet publish src/PCMover.Gui -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o out/gui
```

| Projekt | Inhalt |
|---|---|
| `src/PCMover.Core` | Paketformat, Warteschlange, Fortschritt, Ampel, Prüfungen (läuft auch unter Linux) |
| `src/PCMover.Windows` | Programmerkennung, Registry, Dienste, Aufgaben, Verknüpfungen, PATH, winget |
| `src/PCMover.Cli` | Kommandozeile `pcmover-cli` |
| `src/PCMover.Gui` | Oberfläche, wird zu `PCMover.exe` |
| `tests/` | Unit-Tests, UI-Automation und die Skripte des Workflows `E2E` |

Der Workflow `E2E` (`.github/workflows/e2e.yml`) exportiert auf einer Windows-VM sechs echte Programme parallel und
importiert sie auf einer frischen zweiten VM, prüft Start und Einstellungen, die Negativfälle und die Oberfläche per
UI-Automation. Der Job `release` liefert `PCMover.exe` mit Prüfsumme als Artefakt.
