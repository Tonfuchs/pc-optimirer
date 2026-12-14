# PowerBär

Stromverbrauch, Leistung, Monitore und Kühlung eines Windows-PCs an einem Ort, mit Profilen und
Schnellwechsel aus dem System-Tray. Für Windows 10 und 11 (64 Bit), Desktop-PC und Laptop.

## Starten

`PowerBaer.exe` starten. Es ist keine Installation nötig, auch kein .NET. Ohne Adminrechte fragt
die App, wie sie laufen soll:

- **Als Administrator:** alle Funktionen, Bestätigung über den Windows-UAC-Dialog.
- **Nur lesen:** Werte werden angezeigt, am PC wird nichts verändert. CPU- und
  Mainboard-Sensoren fehlen ohne Adminrechte.

Die EXE ist nicht digital signiert. Windows SmartScreen zeigt deshalb auf fremden PCs beim
ersten Start eine Warnung („Weitere Informationen“, dann „Trotzdem ausführen“). Das heißt
„unbekannter Herausgeber“, nicht „geprüft und sicher“: Nur Dateien aus der offiziellen Quelle
starten und mit `SHA256.txt` vergleichen. Mehr dazu in der App unter **Lizenzen & Info**.

## Funktionen

| Bereich | Umsetzung | Voraussetzung |
| --- | --- | --- |
| Energiepläne, CPU min./max. für Netz und Akku | `powrprof.dll` (Schnittstelle hinter `powercfg`) | keine |
| Bildwiederholrate je Bildschirm | `ChangeDisplaySettingsEx`, mit 15 s Rückfall ohne Bestätigung | keine |
| Helligkeit extern | DDC/CI über `dxva2.dll` | Monitor unterstützt DDC/CI |
| Helligkeit Laptop-Display | WMI `WmiMonitorBrightnessMethods` | keine |
| NVIDIA Power-Limit | `nvidia-smi` | GPU gibt das Limit frei |
| AMD- und Intel-GPU | Statusanzeige (Temperatur, Last, Verbrauch, soweit gemeldet) | keine |
| FPS-Grenze | globales RTSS-Profil | RivaTuner Statistics Server |
| Temperaturen und Drehzahlen | LibreHardwareMonitorLib | CPU und Mainboard: Adminrechte und [PawnIO](https://pawnio.eu) |
| Lüftersteuerung | LibreHardwareMonitorLib | Controller gibt die Steuerung frei |

Was ein Gerät nicht hergibt, wird ausgeblendet oder mit einem Hinweis erklärt.

## Zuständigkeit: nie zwei Programme am selben Regler

PowerBär erkennt unter anderem Fan Control, MSI Afterburner, RivaTuner, Armoury Crate, iCUE,
L-Connect und NZXT CAM an ihren Prozessnamen. Für **Lüfter**, **GPU-Power-Limit** und **CPU samt
Energieplan** lässt sich je Bereich festlegen, ob PowerBär steuert oder ein externes Tool Vorrang
hat. Läuft ein passendes Tool, während PowerBär steuern darf, erscheint eine Warnung mit einem
Knopf zum Abgeben. Abgeben muss man selbst; PowerBär entscheidet das nicht von allein.

Auch jedes eigene Profil kann Bereiche abgeben. „Extern“ gewinnt immer: Eine globale Abgabe kann
ein Profil nicht zurückholen. Beim Abgeben der Lüfter stellt PowerBär nur die selbst
festgesetzten Ausgänge auf Automatik. Ein bereits gesetztes GPU-Limit bleibt stehen, bis das
andere Programm oder ein Neustart es ändert. RivaTuner begrenzt nur FPS und löst deshalb keine
Warnung aus.

## Gesamt-Strombudget

Der Regler in „Übersicht“ und „Energie & GPU“ verteilt ein Watt-Ziel auf CPU und GPU. Ziehen
zeigt nur eine Vorschau, geschrieben wird erst mit **Budget anwenden**.

- **GPU:** Das NVIDIA-Power-Limit ist eine echte Grenze, zwischen Treiber-Minimum und
  Standard-Limit.
- **CPU:** Windows kennt hier kein Watt-Limit. PowerBär rechnet die Watt näherungsweise in den
  maximalen Leistungszustand um (mindestens 50 %). **Der PC kann das Budget überschreiten.**
- **Rest:** pauschal 45 W (Desktop) bzw. 12 W (Laptop), ohne Netzteilverluste und externe
  Bildschirme. Ein CPU-Messwert braucht Adminrechte und PawnIO, sonst wird auch er geschätzt.
- Das Budget senkt nur. Ein Profilwechsel oder **Budget aufheben** stellt die vorherigen Werte
  wieder her.

Die Ampel schätzt den Bedarf aus CPU-Klasse (am Namen erkannt), GPU-Limit, bekannten Programmen
und der Auslastung. Sie ist eine Orientierung, kein Benchmark. Unbekannte Spiele fallen erst
durch die GPU-Last auf, und umgekehrt zählt jede hohe GPU-Last als „3D-Last“.

## Profile

Drei Vorlagen sind eingebaut: **Max Leistung**, **Alltag / Balanced** und **Eco / Akku & Leise**.
Sie beschreiben Absichten wie „höchste Hz“ oder „70 % GPU-Limit“ und passen sich so an jeden PC
an. Fehlt ein Energieplan (häufig bei Laptops mit Modern Standby), wird „Ausbalanciert“ benutzt.

Eigene Profile entstehen über **Aktuellen Zustand speichern** oder durch Duplizieren einer
Vorlage. Nach jedem Wechsel zeigt die Übersicht für jeden Schritt, ob er geklappt hat.

Wichtig zu wissen:

- CPU-Grenzen speichert Windows **dauerhaft im Energieplan**, auch nach dem Beenden der App.
  PowerBär sichert vor der ersten Änderung die alten Werte, zurück geht es unter
  „Energie & GPU“ mit „Ursprüngliche Werte wiederherstellen“.
- Das GPU-Power-Limit gilt bis zum nächsten Neustart des PCs.
- Profile ändern die Bildwiederholrate ohne Rückfrage, verwenden aber nur Werte, die Windows für
  den Bildschirm anbietet.

## Sicherheit bei Lüftern

- Mindestwert 25 % oder höher, wenn der Controller das verlangt.
- Ab 90 °C (CPU) oder 85 °C (GPU) gehen alle Ausgänge an die Automatik zurück, ebenso wenn
  dauerhaft keine Temperatur mehr lesbar ist.
- Beim Beenden, bei Fehlern, beim Abmelden und beim Ruhezustand wird die Automatik
  wiederhergestellt.
- **Grenze:** Wird der Prozess hart beendet (Task-Manager) oder stürzt Windows ab, kann der
  letzte feste Wert bis zum Neustart des PCs stehen bleiben.
- Ausgänge, an denen eine Wasserpumpe hängt, auf Automatik oder 100 % lassen.

## Daten

Alles liegt in `%APPDATA%\PowerBaer`: `settings.json`, `profiles.json`, `cpu-backup.json` und
`powerbaer.log`. Die App überträgt keine Daten über den PC. Ins Netz geht nur die Updatesuche bei
GitHub, der Knopf „PawnIO herunterladen“ öffnet https://pawnio.eu/ im Browser. Die Prozessliste für
die Erkennung wird nicht gespeichert.

## Updates

Beim Start fragt PowerBär bei GitHub nach dem neuesten Release (abschaltbar über
„Auto-Updatesuche“, von Hand über „Nach Update suchen“). Gibt es eine neuere Version, erscheint
ein Hinweis. **Jetzt aktualisieren** lädt die neue `PowerBaer.exe`, vergleicht sie mit der
SHA-256-Prüfsumme von GitHub, tauscht die Programmdatei aus und startet neu. Das schützt vor
beschädigten Downloads, ersetzt aber keine Signatur: Wer Releases im Repository veröffentlichen
kann, bestimmt, was installiert wird. Die Ordnervariante kann sich nicht selbst aktualisieren und
öffnet stattdessen die Download-Seite.

Neue Version veröffentlichen:

1. `<Version>` in `src/PowerBaer/PowerBaer.csproj` erhöhen und `build.ps1` ausführen.
2. Auf GitHub ein Release mit dem Tag `v` plus Versionsnummer anlegen, z. B. `v1.2.0`.
3. `dist\PowerBaer.exe` unter genau diesem Namen anhängen, dazu `PowerBaer-Einzeldatei.zip`.
4. Als normales Release veröffentlichen. Entwürfe und Vorabversionen findet die App nicht.

## Selbst bauen

Benötigt das .NET 8 SDK. NuGet-Pakete lädt der Build selbst.

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
```

Läuft noch eine ältere Version aus `dist\`, baut `-OutDir dist-neu` daneben. Der Build prüft
selbst, dass die Lizenzdateien dabei sind und keine Mono-Datei mitgeliefert wird.

Ergebnis in `dist\`:

- `PowerBaer-Einzeldatei.zip`: zum Weitergeben, enthält `PowerBaer.exe`, `LICENSE.md`,
  `THIRD-PARTY-NOTICES.md` und `DOTNET-THIRD-PARTY-NOTICES.txt`. Die EXE nicht ohne diese
  Dateien weitergeben.
- `PowerBaer.exe`: dieselbe Programmdatei, die Lizenzdateien liegen daneben. Sie entpackt beim
  Start Hilfsbibliotheken nach `%TEMP%\.net`.
- `PowerBaer-Ordner.zip`: Ordnervariante ohne Entpacken. Für eine feste Installation die bessere
  Wahl, am besten nach `C:\Program Files\PowerBaer`, weil dort nur Administratoren Dateien einer
  mit Adminrechten laufenden App austauschen können.

**Mit Windows starten:** Das Kästchen unten im Fenster legt eine Aufgabe „PowerBaer Autostart“ in der
Aufgabenplanung an. Sie startet bei deiner Anmeldung mit höchsten Rechten, also ohne UAC-Dialog, und
PowerBär landet im Tray. Anlegen und Entfernen geht nur, wenn PowerBär als Administrator läuft. Wird
die EXE verschoben, zieht die Aufgabe beim nächsten Start als Administrator nach. Von Hand entfernen:
`schtasks /Delete /TN "PowerBaer Autostart" /F`.

Aufrufoptionen:

| Option | Wirkung |
| --- | --- |
| `--readonly` | startet ohne Rückfrage im Nur-Lesen-Modus |
| `--autostart` | wie der Start mit Windows: Fenster bleibt zu, kein Startdialog (ohne Adminrechte nur lesend) |
| `--diag bericht.txt` | schreibt einen Hardwarebericht, hilfreich bei Fehlermeldungen |
| `--screenshot ordner` | rendert alle Seiten in allen Themes als PNG (nur lesend) |

## Aufbau

```
assets/bears/          SVG-Grafiken, siehe README dort
src/PowerBaer/
  Core/                Protokoll, Einstellungen, Adminrechte, Zuständigkeit
  Hardware/            Dienste für Energie, Monitore, GPU, Sensoren, FPS, PawnIO, Prozesse
  Budget/              Watt-Aufteilung, Lasterkennung, Ampel
  Profiles/            Profilmodell, Speicher, Anwenden
  Themes/              Farbpaletten und Control-Vorlagen
  UI/                  Fenster, Seiten, ViewModels, Tray
  Tools/               Diagnose, Screenshots, Symbolerzeugung
tests/PowerBaer.Tests  Unit-Tests der Logik, ohne Hardwarezugriff
```

## Lizenz

PowerBär steht unter der [MIT-Lizenz](LICENSE.md). Mitgelieferte Komponenten und ihre
Lizenztexte: [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
