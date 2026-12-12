<div align="center">

<img src="logo.svg" width="112" height="112" alt="Logo RamWächter">

# RamWächter

</div>

Windows-Tool, das den Arbeitsspeicher verständlich macht. Es zeigt, wohin der RAM geht, ob er gerade
bremst, was davon normal ist, wie sich die Auslagerung auswirkt und ob sich ein Upgrade lohnt.
Programme, die sich absichtlich viel RAM nehmen (SQL Server, Hyper-V, WSL, Rider, Java, Datenbanken),
markiert es und sagt, wie man sie begrenzt.

## Herunterladen

Fester Link zur neuesten Version (immer dieselbe Adresse):

https://github.com/DerSchranner1/RAM-usage-task-manager/releases/download/latest/RamWaechter.exe

Eine Datei, keine Installation, Windows 10/11 64 Bit. Die EXE ist nicht signiert. Bei der
SmartScreen-Warnung auf „Weitere Informationen“ → „Trotzdem ausführen“ klicken.

## Was es zeigt

**Übersicht**
- **Kacheln mit den Antworten auf einen Blick:** Bremst der RAM? · Zusage (Commit) · letzter echter
  Neustart · Kernel & Treiber · größte App und ob sie normal ist · aufrüsten? Ein Klick führt zum
  passenden Tab. Hohe Auslastung durch Standby-Cache gilt als normal, echter Mangel ist wenig
  verfügbarer RAM bei gleichzeitigem Nachladen von der Platte oder ein Commit nahe am Limit.
- **Was tun?** in drei Spalten: „Das kannst du tun“ (z. B. richtig neu starten, Auslagerungsdatei
  vergrößern, Limit setzen), „Nur IT / Hersteller“ (z. B. ein Treiber der Sicherheitssoftware belegt mehrere GB Kernel-Speicher,
  mit fertigem Text für die IT) und „Ist normal – nichts tun“ (Standby-Cache, Browser im üblichen
  Rahmen, kein RAM-Cleaner nötig).
- **Woher kommt die Auslastung?** Jede auffällige Ursache mit Größe, Urteil, Balken „üblich … / jetzt …“,
  Messwerten und konkreten Schritten; unauffällige Ursachen nur als eine Zeile, z. B.:
  - „SQL Server 6,1 GB – kein Limit gesetzt. „max server memory“ = 2147483647 MB. Setzen auf 4096 MB:
    in SSMS … oder per T-SQL …“ (Einstellung wird per Windows-Anmeldung nur gelesen);
  - „Kernel & Treiber 6,2 GB – nicht normal. Pool-Tag „Xyz1“ 4 GB → vermutlich xyzflt.sys (Hersteller)“;
  - „Nicht zugeordnet 6,9 GB – vermutlich Hyper-V-VM „Dev““ (erkannt über laufende VM-Prozesse und
    offene VM-Fenster, auch ohne Adminrechte);
  - „Chrome 2,0 GB – normal“; „Speicherkomprimierung – Folge, keine Ursache“.

  Rechtsklick kopiert alles als Text.
- Aufteilung des eingebauten RAM: Programme, virtuelle Maschinen, SQL Server (gesperrte Seiten),
  komprimiert, Kernel/Treiber, Dateicache, geändert, nicht zugeordnet, Standby, frei,
  hardware-reserviert. Fährt man mit der Maus über einen Bereich, erscheint die Erklärung.
- „Wofür als Administrator starten?“: zeigt, was gerade fehlt und als Admin dazukäme.
- **Steckbrief:** alle relevanten Zahlen kompakt (RAM, Tempo & Zusage, Windows & Neustart, Kernel &
  Treiber mit Verlauf, Speicherseiten, größte Apps mit Normalbereich, Hardware). Ein Foto davon reicht,
  um die Lage zu beurteilen; Rechtsklick kopiert ihn als Text.
- Verlauf der letzten 10 Minuten.

**Apps**
- Prozesse zu Apps zusammengefasst (z. B. rider64 + Rider.Backend, alle chrome.exe), mit privatem
  RAM, zugesagtem Speicher, „nicht im RAM“, Hard Faults pro Sekunde und Trend.
- Farblich markiert: gelb = reserviert absichtlich (begrenzbar), lila = VM, rot = wächst stetig
  (möglicher Leak).
- Spalte **„Normal?“**: Vergleich mit dem üblichen Bedarf des Programms, angepasst an die Situation
  (z. B. Browser nach Zahl der Tabs, SQL Server nach gesetztem Limit, Rider nach `-Xmx`). ✓ normal,
  ↑ etwas mehr, ⚠ deutlich mehr. Die Details erklären, woran sich der Wert bemisst.
- Alle Listen lassen sich per Klick auf den Spaltenkopf sortieren (Größen und Datumsangaben richtig,
  nicht alphabetisch).
- RAM, den der Task-Manager nicht zeigt, wird mitgezählt: Gast-RAM klassischer Hyper-V-VMs und der
  SQL-Server-Pufferpool bei „Lock Pages in Memory“.
- Zu rund 40 bekannten Programmen: warum sie so viel brauchen, was normal ist und konkrete Schritte
  zum Begrenzen (T-SQL für `max server memory`, `.wslconfig`, `Set-VMMemory`, Rider-Einstellungen …).
  Erkennt außerdem, wenn SQL Server ohne Speicherlimit läuft.
- Spalte „Limit / Einstellung“ mit den gelesenen Grenzen: `max server memory` von SQL Server,
  `memory=` aus `.wslconfig`, Docker-Speicher, `-Xmx` aus den `.vmoptions` von Rider und anderen
  JetBrains-IDEs.
- Unbekannte Prozesse, die Windows-Dienste sind, bekommen Namen und Beschreibung des Dienstes; bei
  svchost steht, welche Dienste im größten Prozess stecken.

**Treiber & VMs**
- Virtuelle Maschinen mit RAM und Einstellung (statischer oder dynamischer Arbeitsspeicher, Min/Max).
- Kernel-Pool nach Tag mit Zuwachs seit dem letzten echten Neustart, Zuwachs pro Tag und vermutetem
  Treiber (Tag-Suche in den Dateien aller geladenen Treiber, wie `findstr` in der Microsoft-Anleitung).
- Alle geladenen Treiber mit Hersteller; Sicherheitssoftware (Sophos, CrowdStrike, McAfee …) markiert.

**Neustarts & Verlauf**
- Wann wurde der PC zuletzt **richtig** neu gestartet? „Herunterfahren“ mit Schnellstart (Standard bei
  Windows 10/11) schickt den Windows-Kern nur in den Ruhezustand; Speicher, den Treiber nicht mehr
  freigeben, bleibt dann erhalten. RamWächter liest dazu das Systemprotokoll (Kernel-Boot 27 mit
  Starttyp, Kernel-Power 41, EventLog 6008, User32 1074) und warnt z. B.: „Achtung: 14× eingeschaltet,
  aber nicht richtig neu gestartet“. Dazu die Schritte, um Schnellstart abzuschalten.
- Kernel-Verlauf über Tage: alle 10 Minuten wird der Kernel-Speicher je Tag in
  `%LOCALAPPDATA%\RamWaechter\kernel-verlauf.json` gespeichert (60 Tage). Wächst ein Treiber seit dem
  Neustart stetig, meldet RamWächter „Speicherleck wahrscheinlich“ mit Zuwachs pro Tag.
- Optional: **Hintergrund-Protokoll** per Knopf. Legt eine geplante Aufgabe für das eigene Konto an
  (keine Adminrechte), die alle 30 Minuten und bei der Anmeldung `RamWaechter.exe --log` ausführt,
  ohne Fenster. So füllt sich der Verlauf auch, wenn RamWächter nicht offen ist.
- Liste aller Ein-/Ausschaltvorgänge: echter Neustart, Schnellstart, Ruhezustand, Energiesparen,
  unerwartet aus, und wer den Neustart ausgelöst hat (Startmenü, Windows Update …).

**Speicherseiten (eingebaute RAMMap-Funktion)**
- Jede RAM-Seite nach Verwendung × Liste (aktiv, Standby, geändert, Übergang), wie RAMMap „Use Counts“
  (nur als Administrator).
- Standby-Cache nach Priorität 0–7.
- Dateien im RAM (DLLs, EXEs, gemappte Dateien), jede Seite nur einmal gezählt, mit Zahl der Prozesse.
- Arbeitssatz je Prozess: privat, geteilte Dateien, geteilter Speicher, Datei-Kopien.

**Auslagerung**
- Urteil, ob die Auslagerung normal ist, plus geschätzter Leistungsverlust: Lesevorgänge pro Sekunde
  × gemessene Lesezeit des Datenträgers = Wartezeit pro Sekunde.
- Auslagerungsdatei (Größe, belegt, Spitze, automatisch verwaltet?), Nachladen und Wegschreiben,
  geänderte und komprimierte Seiten.
- Welche Apps am meisten außerhalb des RAM haben und welche gerade nachladen.

**Hardware & Upgrade**
- Riegel pro Steckplatz (Größe, DDR-Typ, Bauform, Takt aktiv/maximal, Spannung, Hersteller,
  Teilenummer), freie Steckplätze, maximal unterstützter RAM, Mainboard.
- Kanalmodus: Single-/Dual-Channel, Flex-Modus bei ungleichen Riegeln, Hinweis auf XMP/EXPO, wenn
  der RAM unter seinem Takt läuft.
- Upgrade-Empfehlung aus dem höchsten gemessenen Bedarf (in Verwendung + ausgelagert) und der Zeit
  unter RAM-Druck. Das Ziel ist eine kaufbare Größe. Dazu kommen konkrete Varianten (gleiche Riegel
  ergänzen oder 2er-Kit ersetzen) und Warnungen (DDR5 mit 4 Riegeln, verlöteter RAM, BIOS-Maximum).
- Die Tageshöchstwerte werden 30 Tage lang in `%LOCALAPPDATA%\RamWaechter\tageswerte.json`
  gespeichert. So zählt ein ganzer Arbeitstag, nicht nur die aktuelle Sitzung. Nach einem
  RAM-Upgrade beginnt die Statistik neu.

„Bericht kopieren“ bzw. „Bericht speichern …“ erzeugt eine Textfassung von allem, z. B. für ein Forum.

## Woher die Werte kommen

| Wert | Quelle |
| --- | --- |
| Privater RAM, Commit, Hard Faults je Prozess | `NtQuerySystemInformation` (wie Process Explorer, ohne Adminrechte) |
| Standby, Frei, Geändert, Cache, Pools, Auslagerungsraten, Lesezeit | Leistungsindikatoren über PDH mit englischen Namen (funktioniert auf deutschem Windows) |
| Hyper-V-VMs | `\Hyper-V VM Vid Partition(*)\Physical Pages Allocated` |
| SQL Server | `SQLServer:Memory Manager` / `MSSQL$INSTANZ:…` (Total/Target Server Memory, Page Life Expectancy) |
| Riegel, Slots, Auslagerungsdatei | WMI (`Win32_PhysicalMemory`, `Win32_PhysicalMemoryArray`, `Win32_PageFileUsage`) |
| Kernel-Pool nach Tag | `NtQuerySystemInformation(SystemPoolTagInformation)` wie poolmon; Treiber über `Win32_SystemDriver` |
| Dienste je Prozess | WMI `Win32_Service` (ohne Adminrechte) |
| Hyper-V-Einstellungen | WMI `root\virtualization\v2` (Admin oder Gruppe „Hyper-V-Administratoren“), VM-Namen auch aus offenen vmconnect-Fenstern |
| SQL-Server-Limit | `sys.configurations` und `sys.dm_os_process_memory` per Windows-Anmeldung, nur lesend |
| WSL, Docker, Rider | `%UserProfile%\.wslconfig`, `%AppData%\Docker\settings-store.json`, `*.vmoptions` |
| Seiten-Analyse | `NtQuerySystemInformation(SystemSuperfetchInformation)` wie RAMMap (nur Admin) |
| Dateien im RAM, Arbeitssatz je Prozess | `QueryWorkingSet`, `VirtualQueryEx`, `GetMappedFileName` |
| Neustarts | Systemprotokoll (Kernel-Boot, Kernel-Power, EventLog, User32), Kernel-Startzeit über `NtQuerySystemInformation`, `HiberbootEnabled` in der Registry |
| Gemeinsamer GPU-Speicher | `\GPU Adapter Memory(*)\Shared Usage` |

## Grenzen

- „Nicht zugeordnet“ ist ein Rest: gemeinsam genutzte DLLs, gemappte Dateien, Seitentabellen, von
  Treibern gesperrter Speicher und Gast-RAM klassischer Hyper-V-VMs. Ohne Adminrechte nennt RamWächter
  die wahrscheinlichen Ursachen, als Administrator schlüsselt die Seiten-Analyse ihn genau auf.
- Die Zuordnung Pool-Tag → Treiber ist eine Suche nach den 4 Zeichen in den Treiberdateien. Ein
  Treffer heißt „vermutlich“.
- „Nicht im RAM“ enthält auch reservierten, aber nie benutzten Speicher. Das ist nicht automatisch
  ausgelagert.
- Die Leistungseinbuße ist eine Schätzung aus Zugriffen × Zugriffszeit. Hard Faults zählen auch das
  normale Laden von Programmdateien. Deshalb wertet RamWächter sie nur bei knappem RAM als Problem.
- Die Slot-Anzahl kommt aus dem BIOS und ist bei manchen Boards falsch. Vor dem Kauf im Handbuch
  prüfen.
- Die Normalbereiche sind Erfahrungswerte, keine Herstellerangaben.
- Ohne Adminrechte fehlen der RAM der Hyper-V-VMs, die Seiten-Analyse und Pfade einiger
  Systemprozesse. Dafür gibt es „Als Administrator neu starten“. RamWächter liest nur und ändert nichts,
  auch nicht als Administrator. Einzige Ausnahme, nur auf Knopfdruck: das Hintergrund-Protokoll legt
  eine geplante Aufgabe an und kopiert die EXE nach `%LOCALAPPDATA%\RamWaechter`; „Ausschalten“
  entfernt die Aufgabe wieder.

## Bauen

`RamWaechter.sln` lässt sich direkt in Rider oder Visual Studio öffnen (.NET 8 SDK nötig). Auf der Kommandozeile:

```
dotnet test tests/RamWaechter.Core.Tests
dotnet publish src/RamWaechter -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -o out
```

| Ordner | Inhalt |
| --- | --- |
| `src/RamWaechter.Core` | Analyse-Logik: App-Katalog, Bewertung, Upgrade-Berater (plattformunabhängig) |
| `src/RamWaechter` | Windows-App: Datenerfassung (NtQuerySystemInformation, PDH, WMI) und Oberfläche (WinForms) |
| `tests/RamWaechter.Core.Tests` | Tests der Analyse-Logik |

Der Workflow „RamWächter“ baut bei jedem Push auf einem Windows-Runner und führt einen Selbsttest aus:
`RamWaechter.exe --selftest <ordner>` misst einige Runden und speichert Bericht und Bilder aller Tabs.
Danach ersetzt er die Datei hinter dem Download-Link. Die Analyse-Logik (`RamWaechter.Core`) ist
plattformunabhängig und getestet.
