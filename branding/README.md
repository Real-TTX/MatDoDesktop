# ThixDo – Logo

Das Zeichen der Aufgaben-Familie, dasselbe wie bei **MatDo** (`MatDo/docs/logo/matdo-mark.svg`): eine kurze **Checkliste** – zwei Haken,
jeder mit seiner Zeile, die zweite Reihe etwas blasser – in Weiß auf einer Kachel im sanften Verlauf von hellerem Rot zum Akzent
**#D03D33**, MatDos Rot. Die Geometrie ist MatDos (512er-Raster), nur auf das 256er-Raster der Thix-Symbole gesetzt. Wortmarke: „Thix“ in
der Textfarbe, „Do“ im Akzent.

| Datei | Wofür | Detail |
|---|---|---|
| `logo-full.svg` | README, Über-Seite, Setup | Kachel + Wortmarke |
| `logo-icon.svg` | App-Symbol ab 48 px (Windows, macOS-Dock, Startmenü) | Kachel mit Verlauf, die Checkliste genau wie bei MatDo |
| `logo-small.svg` | Favicon / kleine Symbole 16–32 px | volle Kachel im Akzent, Checkliste größer und fetter, beide Reihen weiß, Zeilen etwas weiter von den Haken |
| `logo-tray.svg` | Infobereich / Menüleiste | einfarbige Kachel mit ausgestanzter Checkliste (macOS-Vorlage: schwarz auf transparent) |
| `logo-cloud.svg` | Eintrag in ThixCloud / ThixLauncher | Kachel ohne Rand für runde Masken, mit Wolke |

Erzeugt von `tools/logo.js`; `tools/render-icons.js` rendert alle Größen nach `png/` (macOS-Varianten mit Apples Rand) und die
Programmsymbole nach `src/ThixDo/Assets` (`thixdo.ico`, `logo-256.png`, `logo-64.png`, `tray-windows.ico`, `tray-macos.png`). Gerendert
wird mit Playwrights Chromium-Headless-Shell (`npx playwright-core install chromium-headless-shell`), unter Windows nie mit Edge.

```powershell
cd tools; npm install; node logo.js; node render-icons.js
```
