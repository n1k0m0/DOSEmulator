# DOSE Tools und MiniGlide im Windows-Gast installieren

Es gibt zwei eigenständige, englischsprachige Win32-Installer. Sie laufen direkt unter Windows 95 beziehungsweise Windows 98. Ein zusätzlicher Gast-Runtime oder ein Host-Installationsskript wird dafür nicht benötigt.

Die Installer liefern unsere Zeit- und MiniGlide-Komponenten sowie APM-INF und
Anleitung. Sie installieren keine vollständige Sammlung originaler S3-, SB16-,
RTL8029- oder 3dfx-Treiber. Welche Originaltreiber auf einer bestimmten VM
tatsächlich eingerichtet und geprüft sind, steht in der
[Treiber-Abnahmematrix](DRIVER-INSTALLATION-STATUS.md).

Die CD-Images für beide Gastversionen gibt es als optionale Downloads im [GitHub-Release](https://github.com/n1k0m0/DOSEmulator/releases/tag/v0.1.3). Ein lokaler [Neubau](#neubau) legt die CD-Images und eigenständigen Installer unter `artifacts/guest-installers/` ab.

| Gast | CD-Image | Eigenständiger Installer |
| --- | --- | --- |
| Windows 95 | [DOSE-Tools-Win95.iso](../artifacts/guest-installers/DOSE-Tools-Win95.iso) | [Setup-DOSE-Win95.exe](../artifacts/guest-installers/Setup-DOSE-Win95.exe) |
| Windows 98 / 98 SE | [DOSE-Tools-Win98.iso](../artifacts/guest-installers/DOSE-Tools-Win98.iso) | [Setup-DOSE-Win98.exe](../artifacts/guest-installers/Setup-DOSE-Win98.exe) |

## Installation

Die passende ISO im emulierten CD-Laufwerk einlegen. Im Windows-Gast unter **Arbeitsplatz / My Computer** die CD öffnen und **SETUP.EXE** starten. Alternativ die passende eigenständige EXE in den Gast kopieren und dort ausführen. Der Installer prüft die tatsächliche Windows-Version und weist die jeweils andere Version zurück.

Die gewünschten Komponenten auswählen und **Install** anklicken:

| Auswahl | Wirkung im Gast |
| --- | --- |
| DOSE Tools | Installiert `C:\DOSETOOLS\DOSETIME.EXE` und `DOSEIMPORT.EXE`, startet die Zeitsynchronisierung und legt `C:\Share` bei Bedarf an. Bestehende Dateien im Share bleiben erhalten. `DOSEIMPORT.EXE` ist ein erster manueller Import für genau eine neue Hostdatei bis 60.000 Byte über eine ausdrücklich gestartete lokale Gegenstelle; Export, Synchronisierung und Zwischenablage fehlen noch. Die Installation und ein echter Import sind auf frischen Win95-/Win98-Kopien geprüft. |
| Start DOSE Tools with Windows | Registriert den Zeithelfer für den automatischen Windows-Start. Lässt sich für die Installation abwählen. |
| MiniGlide - Glide 2 DLL | Installiert `GLIDE2X.DLL` in das tatsächliche Windows-Systemverzeichnis für die konfigurierte Host-GPU-Brücke. |
| MiniGlide logo and launcher | Installiert `C:\DOSETOOLS\MGLIDE.EXE`, eine Logo-Vorschau und **Launch Glide Program** zur freien EXE-Auswahl. Für vorhandene Unreal- und Motorhead-Installationen an den bekannten Pfaden entstehen Spielverknüpfungen. Funktioniert mit beiden Grafikpfaden. |
| APM installation files | Legt die zur Windows-Version passenden eigenen INF- und Anleitungstexte in `C:\DOSETOOLS\APM` ab. Die eigentliche Geräteinstallation erfolgt manuell nach Anleitung mit den originalen Windows-Dateien von der Windows-CD. Ein bereits funktionierendes APM-Gerät benötigt keine weitere Installation. |

Unter **Start → Programme / Programs → DOSE Tools** stehen Hilfe, Zeithelfer, Share-Ordner, MiniGlide-Vorschau und Deinstallation bereit. Der Installer bleibt als `C:\DOSETOOLS\DSETUP.EXE` verfügbar, um Komponenten später hinzuzufügen oder zu entfernen. Bereits installierte, bei einem weiteren Lauf abgewählte Komponenten bleiben installiert.

Die MiniGlide-DLL benötigt den [konfigurierten Host-Glide-Pfad](GLIDE-HOST-BRIDGE.md). Für die ursprüngliche Hardware-Emulation die DLL-Auswahl abwählen und **MiniGlide logo and launcher** ausgewählt lassen. Dadurch bleibt der vorhandene Grafiktreiber erhalten. Der Gastinstaller verändert keine Host-Konfiguration. Die CD enthält eigene Gastprogramme und Lizenztexte; Windows-, Spiel- und Host-Renderer-Dateien werden nicht mitgeliefert.

## Beide Startpfade mit MiniGlide-Logo

**Launch Glide Program** öffnet eine klassische Dateiauswahl unter Windows 95 und 98. Der Starthelfer zeigt das eigene MiniGlide-Logo und startet die gewählte EXE in deren Programmverzeichnis. Über die Kommandozeile lassen sich zusätzliche Spielparameter übergeben:

```text
C:\DOSETOOLS\MGLIDE.EXE "C:\GAMES\GAME.EXE" [Spielparameter]
```

Ohne Parameter startet er `C:\UNREAL\SYSTEM\UNREAL.EXE`; `/preview` zeigt nur das Logo, `/choose` öffnet die Dateiauswahl. Der Starthelfer unterdrückt den optionalen Splash des ursprünglichen Renderers über `FX_GLIDE_NO_SPLASH=1` ausschließlich in der Umgebung des gestarteten Programms. Die MiniGlide-DLL erkennt den vorherigen Logo-Start und zeigt dasselbe Logo nicht ein zweites Mal. Beim direkten Spielstart über die MiniGlide-DLL bleibt deren eigenes Startlogo aktiv.

Die lokale, getrennte Hardware-Demo-Kopie startet über `local/launchers/Start-Hardware-Demo-MiniGlide.cmd`. Im Gast **Start → Programs → DOSE Tools → Motorhead with MiniGlide** verwenden. Der Starter verwendet die emulierte Hardware. Die bisherigen Referenzmaschinen und deren Originaltreiber bleiben erhalten. Für eine unbeaufsichtigte Installation nur des Starthelfers: `SETUP.EXE /S /launcher-only`.

Falls das Titelbild der alten Demo nicht auf Eingaben reagiert, das Spiel über seine Gast-Taskleistenschaltfläche aktivieren; alternativ **Windows+Tab**, dann **Enter**. Das Spiel startet seine automatische 3D-Demo nach dem Titelbild.

## Aktualisierung und Entfernen

Vor dem Austausch der Glide-DLL laufende Glide-Spiele schließen. Der Installer beendet den vorhandenen eigenen Zeithelfer vor dessen Austausch. Schreibgeschützte Dateien werden zuerst gesichert und für den Austausch beschreibbar gemacht.

Die jeweils erste vorherige Datei liegt unter `C:\DOSETOOLS\BACKUP`. Erneute Installationen überschreiben diese Sicherung nicht. Auch die bisherigen Dateiattribute und der vollständige vorherige Autostartwert einschließlich Registry-Typ werden gesichert.

**Remove…** im Installer, **Uninstall** im Startmenü oder der Eintrag unter **Software / Add/Remove Programs** stellt die vorherigen Dateien, Attribute und den alten Autostartwert wieder her. Neu hinzugefügte Komponentendateien und Verknüpfungen werden entfernt. `C:\Share`, Sicherungen, der Wartungsinstaller und seine Wiederherstellungsdaten bleiben erhalten. Die beim Entfernen angetroffenen Dateien werden zusätzlich als `*.LAST` gesichert. Es wird kein Verzeichnis rekursiv gelöscht.

## Neubau

`python scripts/build-guest-installers.py` baut beide EXEs und beide ISOs nach `artifacts/guest-installers/`; der lokale Komfortstarter ist `local/launchers/Build-Guest-Installers.cmd`. Voraussetzungen auf dem Host: Python 3 mit `pycdlib`, MSVC mit x86-Compiler und Windows SDK sowie der vorhandene NASM unter `artifacts/tools/nasm-3.02/nasm-3.02/nasm.exe`. Die Gastprogramme verwenden IA32 ohne SSE und die PE-Mindestversion 4.0. Es gibt keine zusätzliche Installer-Engine oder Gast-CRT-Abhängigkeit.

Quellen: [Installer](../guest-tools/installer/installer.c), [Oberfläche](../guest-tools/installer/installer.rc), [Paketbau](../scripts/build-guest-installers.py), [gemeinsamer Zeithelfer mit Versionsauswahl](../guest-tools/windows95/dose-time.asm). Der standardmäßige Zeithelferbau bleibt Windows 95; `--windows-version 98` erzeugt die passende Windows-98-Variante.

## Gastprüfung

[`test-guest-installers.py`](../scripts/test-guest-installers.py) erstellt für `--windows-version 95` beziehungsweise `98` jeweils eine eigene beschreibbare Maschinenkopie. Die Komponentendateien werden ausschließlich durch den tatsächlich im Gast ausgeführten Installer installiert. Ein eigenes Prüfprogramm vergleicht die installierten Dateien über Windows-Datei-APIs mit den erwarteten Bytes, prüft Version, Autostart und laufenden Zeithelfer sowie eine zu erhaltende Share-Datei. Nach regulärem Shutdown folgen Kaltstart, erneute Prüfung und Deinstallation. Die protokollierten Ergebnisse werden anschließend unabhängig aus FAT16 beziehungsweise FAT32 gelesen. `--upgrade-from` erlaubt zusätzlich eine Aktualisierung einer bereits geprüften privaten Testkopie mit absichtlich schreibgeschütztem Wartungsinstaller.

Beide vorhandenen Windows-Systeme bestehen Installation, regulären Shutdown, Kaltstart mit Autostart und Deinstallation. Der vorherige Paketstand bestand außerdem Aktualisierung, die Auswahl nur des Zeithelfers ohne MiniGlide und ohne Autostart, anschließende vollständige Installation sowie erneute Wiederherstellung. Die Version des jeweils anderen Windows wird mit Exitcode 2 abgewiesen. Ein unabhängiger PE-Abgleich bestätigt x86, Mindestversion 4.0 und ausschließlich klassische Windows-Importe; die eigenen Installerobjekte enthalten keine SSE-Registerzugriffe.

- [Oberfläche unter Windows 95](../artifacts/guest-installers/Setup-Windows95.png), [Installation unter Windows 98](../artifacts/guest-installers/Setup-Windows98.png)
- [Zusammengefasster Prüfnachweis mit den Hashes der fertigen EXEs](../artifacts/guest-installers/validation.json)
- Windows 95: [Installation/Kaltstart/Entfernen](../artifacts/guest-installers/test-win95-350ef5aa/guest-reboot-remove.ini), [vorheriger Paketstand mit Aktualisierung und Komponentenauswahl](../artifacts/guest-installers/test-win95-73351a9f/guest-upgrade.ini)
- Windows 98: [Installation/Kaltstart/Entfernen](../artifacts/guest-installers/test-win98-37ac2086/guest-reboot-remove.ini), [vorheriger Paketstand mit Aktualisierung und Komponentenauswahl](../artifacts/guest-installers/test-win98-606042b7/guest-upgrade.ini)

Die erweiterten Starthelfer bestehen zusätzlich die freie Dateiauswahl, zitierte Programmargumente, das Arbeitsverzeichnis des Zielprogramms und die pro Prozess vererbten Splash-Schalter. Die Host-DLL verbraucht den Logo-Schalter und überspringt nachweislich ihre zweite Anzeige. Unreal startet danach mit den aktuellen Paketdateien in beiden Gästen: [Windows 95](../artifacts/miniglide-paths/host-win95/result.json), [Windows 98](../artifacts/miniglide-paths/host-win98/result.json). Die gezählten 279 beziehungsweise 814 Bildwechsel belegen diese Starts; sie sind keine vergleichbare FPS-Messung.

Die ursprüngliche Hardware-Demo besteht die getrennte Starthelfer-Installation unter Windows 98, das [MiniGlide-Startlogo](../artifacts/miniglide-paths/MiniGlide-Hardware-Logo.png), den [3D-Lauf in 640×480](../artifacts/miniglide-paths/MiniGlide-Hardware-Race.png) sowie reguläres Beenden und Herunterfahren. Die Host-Brücke zählt dabei null Bildwechsel; die emulierte Karte liefert die Ausgabe. Die Original-DLL und der versiegelte Ausgangsstand bleiben per SHA-256 unverändert. [Prüfbericht beider Startpfade](../artifacts/miniglide-paths/validation.json).
