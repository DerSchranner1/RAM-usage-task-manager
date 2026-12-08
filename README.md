# RamWächter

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
- Urteil „Bremst der RAM gerade?“ mit Begründung. Hohe Auslastung durch Standby-Cache gilt als normal,
  echter Mangel ist wenig verfügbarer RAM bei gleichzeitigem Nachladen von der Platte oder ein Commit
  nahe am Limit.
- **Woher kommt die Auslastung?** Jede Ursache mit Größe, Urteil (normal / prüfen / nicht normal),
  Messwerten und konkreten Schritten, z. B.:
  - „SQL Server 6,1 GB – kein Limit gesetzt. „max server memory“ = 2147483647 MB. Setzen auf 4096 MB:
    in SSMS … oder per T-SQL …“ (Einstellung wird per Windows-Anmeldung nur gelesen);
  - „Kernel & Treiber 6,2 GB – nicht normal. Pool-Tag „Xyz1“ 4 GB → vermutlich xyzflt.sys (Hersteller)“;
  - „Nicht zugeordnet 6,9 GB – vermutlich Hyper-V-VM „Dev““ (erkannt über laufende VM-Prozesse und
    offene VM-Fenster, auch ohne Adminrechte);
  - „Chrome 2,0 GB – normal“; „Speicherkomprimierung – Folge, keine Ursache“.

  Oben steht „Zuerst prüfen“ mit den wichtigsten Empfehlungen. Rechtsklick kopiert alles als Text.
- Aufteilung des eingebauten RAM: Programme, virtuelle Maschinen, SQL Server (gesperrte Seiten),
  komprimiert, Kernel/Treiber, Dateicache, geändert, nicht zugeordnet, Standby, frei,
  hardware-reserviert. Fährt man mit der Maus über einen Bereich, erscheint die Erklärung.
- „Wofür als Administrator starten?“: zeigt, was gerade fehlt und als Admin dazukäme.
- Kennzahlen, Verlauf der letzten 10 Minuten.

**Apps**
- Prozesse zu Apps zusammengefasst (z. B. rider64 + Rider.Backend, alle chrome.exe), mit privatem
  RAM, zugesagtem Speicher, „nicht im RAM“, Hard Faults pro Sekunde und Trend.
- Farblich markiert: gelb = reserviert absichtlich (begrenzbar), lila = VM, rot = wächst stetig
  (möglicher Leak).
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
- Kernel-Pool nach Tag mit Zuwachs seit Start und vermutetem Treiber (Tag-Suche in den Dateien aller
  geladenen Treiber, wie `findstr` in der Microsoft-Anleitung).
- Seiten-Analyse wie RAMMap (nur als Administrator): jede RAM-Seite nach Verwendung, z. B. „von
  Treibern gesperrt“ (Hyper-V-VMs, Grafik), geteilte Dateien, Seitentabellen, AWE.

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
- Ohne Adminrechte fehlen der RAM der Hyper-V-VMs, die Seiten-Analyse und Pfade einiger
  Systemprozesse. Dafür gibt es „Als Administrator neu starten“. RamWächter liest nur und ändert nichts,
  auch nicht als Administrator.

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
