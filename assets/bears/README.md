# Bären-Grafiken

Alle Grafiken sind eigens für PowerBär gezeichnet und im Theme „Türkis & Bären“ sichtbar.

| Datei | Wo sie erscheint |
| --- | --- |
| `logo.svg` | Kopfzeile, Tray-Menü, Dialoge |
| `eco.svg` | schlafender Bär für Eco- und Stromsparprofile |
| `balanced.svg` | entspannter Bär mit Tee für „Alltag / Balanced“ |
| `leistung.svg` | kraftvoller Bär für „Max Leistung“ |
| `eigen.svg` | Bastelbär für eigene Profile |

## Eigene Bilder verwenden

Lege eine Datei mit demselben Namen als `.png` oder `.svg` in einen dieser Ordner und starte
die App neu. Ein neuer Build ist nicht nötig.

1. `assets\bears\` im selben Ordner wie `PowerBaer.exe`
2. `%APPDATA%\PowerBaer\bears\`

Die Reihenfolge ist zugleich die Priorität: Der erste Treffer gewinnt, in jedem Ordner PNG vor
SVG. Findet die App nichts oder ist eine Datei defekt, erscheint die eingebaute Grafik.

Am besten funktionieren quadratische Bilder mit transparentem Hintergrund, PNG ab 256 × 256
Pixeln. SVG-Dateien sollten ohne Filter, eingebettete Schriften und externe Verweise auskommen.

Wer die eingebauten Grafiken ersetzen will, ändert die Dateien hier im Repository und führt
`build.ps1` aus. Das Programmsymbol `app.ico` entsteht aus `logo.svg` mit
`build.ps1 -Icon`.
