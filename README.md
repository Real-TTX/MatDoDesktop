<p align="center"><img src="branding/png/matdo-full.png" alt="MatDo" width="420"></p>

# MatDo

**Aufgaben, Projekte und Listen – für Windows, macOS und Linux.** Die Desktop-Schwester von MatDo: eine **Schnelleingabe** in einer Zeile
(„Rasen mähen morgen 17 Uhr #Haus @draußen p2“), Eingang, Heute, Demnächst, Projekte mit Abschnitten und Unteraufgaben, Labels,
wiederkehrende Aufgaben und Erinnerungen – und das alles als **lesbare Dateien** statt in einer Datenbank, die nur ein Computer lesen
kann. Jede Aufgabe ist eine JSON-Datei im Ordner ihres Projekts (`Aufgaben/Haus und Garten/Rasen mähen.json`). Eine **Liste** kann ein
Ordner auf diesem Computer sein, eine Freigabe auf der **NAS** – dann sehen **mehrere Computer zugleich dieselbe Liste** –, die
**MatCloud**-Liste deines Kontos oder dein **MatDo**-Server.

![Heute](docs/images/main-today-light.png)

## Was MatDo kann

- **Schnelleingabe** oben auf jeder Seite und **von überall** (Tastenkürzel, Standard Strg+Alt+A, und im Infobereich): Der Parser von
  MatDo liest Deutsch und Englisch – Datum (auch kurz: „mo“, „di“, „mor“), Uhrzeit, Dauer („9–10:30“, „30 Min.“), Wiederholung („jeden Montag“, „jeden 3. Freitag“, „jeden 27. Januar“, „alle 2 Wochen bis 31.12.“, „ab Erledigung“),
  `#Projekt`, `/Abschnitt`, `@label`, `p1`–`p4`, `{Frist}` und deine **Schlüsselwörter** („Projekt EIMER Angebot schreiben“). Was er
  erkennt, ist im Text markiert und steht als Chips darunter; die Seite gibt nur Vorgaben (das Projekt, der Tag), der Text gewinnt.
- **Ansichten wie MatDo**: Eingang, **Heute** mit den überfälligen, **Demnächst** (die nächsten 14 Tage), **Projekte** mit Abschnitten
  und **Unteraufgaben** als Baum (einklappbar), **Filter & Labels** (Suche, Priorität, Fälligkeit, Projekt, Erledigte, Labels),
  **Erledigt** (jedes Abhaken eine Zeile, zurücknehmbar).
- **Heute als Zeitleiste** – oben auf der Seite umgeschaltet: links, was noch keine Uhrzeit hat, rechts der Tag, jede Aufgabe so hoch, wie sie
  dauert. In den Tag ziehen gibt einer Aufgabe ihre Uhrzeit, zurückziehen nimmt sie wieder, die untere Kante ändert die Dauer (oder Alt+↑/↓,
  Alt+Umschalt+↑/↓, Alt+←/→); ein Klick auf freie Zeit legt dort eine Aufgabe an. Eine wiederkehrende Aufgabe verschiebt sich nur dieses eine Mal,
  eine freie Aufgabe eines Teams wird dabei deine.
- **Ein Projekt als Liste, Kanban oder Kalender** – oben auf der Projektseite umgeschaltet und mit dem Projekt gemerkt (also auf jedem Gerät
  gleich, auch in MatDo und auf dem iPhone). **Kanban**: eine Spalte je Abschnitt plus „Ohne Abschnitt“, Karten mit Datum, Priorität und Labels;
  ziehen (oder Alt+←/→, Alt+↑/↓) verschiebt in einen anderen Abschnitt oder an eine andere Stelle; neue Aufgabe direkt in der Spalte, neue
  Spalte = neuer Abschnitt. **Kalender**: Monat oder Woche nach Fälligkeit, Wiederholungen eingeblendet; eine Aufgabe auf einen Tag ziehen (oder
  Alt+←/→) verschiebt nur dieses Datum, Uhrzeit und Wiederholung bleiben; ein Klick auf den Tag legt dort eine Aufgabe an; Aufgaben ohne Datum
  in einer Leiste darunter.
- **Aufgabenzeilen**: Kreis in der Farbe der Priorität zum Abhaken, Chips für Datum in Worten mit Uhrzeit, Wiederholung, Frist, Labels
  und Projekt; ziehen zum Umsortieren (oder Alt+↑/↓); Kontextmenü: Heute, Morgen, Nächste Woche, Kein Datum, Priorität, Verschieben,
  Löschen; Doppelklick oder Enter öffnet die Aufgabe.
- **Die Seite einer Aufgabe**: Titel, Beschreibung, das **Datumsfeld wie in MatDo** (Heute, Morgen, Wochenende, Nächste Woche, Tag,
  Uhrzeit, Dauer, Wiederholung aus Vorgaben oder als eigene Regel: alle n Tage/Wochen/Monate/Jahre, Wochentage, Tag im Monat, ab Erledigung,
  bis), Frist, Priorität, Labels, Projekt, Abschnitt, übergeordnete Aufgabe, in Team-Projekten von MatDo die zuständige Person;
  Unteraufgaben, Kommentare, **Anhänge** (Datei wählen, auf die Seite ziehen oder mit Strg+V einfügen; öffnen, speichern, entfernen –
  in Ordner- und NAS-Listen, höchstens 25 MB je Datei, keine Programme: [docs/ATTACHMENTS.md](docs/ATTACHMENTS.md)), Verlauf.
- **Wiederkehrende Aufgaben** wandern beim Abhaken zum nächsten Termin (die Frist mit), öffnen ihre Unteraufgaben wieder und sind nach
  ihrem Ende erledigt – nach den Regeln von MatDo.
- **Erinnerungen**: eine Mitteilung zur Uhrzeit einer Aufgabe; MatDo läuft dafür im Infobereich / in der Menüleiste.
- **Listen** an vier Orten: MatCloud (eine je Konto; lokal, auch offline, auf allen Geräten gleich), Ordner, Netzwerkfreigabe (SMB,
  mit eigener Anmeldung) und MatDo (über dessen App-API; jeder Computer meldet sich im Browser an – kein Schlüssel zum Abtippen;
  offline gemachte Änderungen warten und gehen später hinaus, nie doppelt). Wechsel in der Titelleiste.
- **Mehrere Computer, eine Liste**: niemand sperrt etwas; ändern zwei Computer dieselbe Aufgabe, bleiben **beide Änderungen** – nur wenn
  beide dasselbe Feld ändern, gewinnt die spätere. Änderungen der anderen erscheinen nach wenigen Sekunden.
- **Desktop wie gewohnt**: Infobereich / Menüleiste (Neue Aufgabe, Heute, Liste wechseln), Autostart, eigenes Setup, **Updates**,
  hell und dunkel, Richtlinien für Administratoren.

| | |
|---|---|
| ![Projekt](docs/images/main-project-light.png) | ![Aufgabe](docs/images/main-task-light.png) |
| ![Heute als Zeitleiste](docs/images/main-day-light.png) | ![Eine Aufgabe in den Tag ziehen, dunkel](docs/images/main-day-drag-dark.png) |
| ![Projekt als Kanban](docs/images/main-board-light.png) | ![Projekt als Kalender](docs/images/main-calendar-light.png) |
| ![Kanban, dunkel](docs/images/main-board-dark.png) | ![Kalenderwoche, dunkel](docs/images/main-calendar-week-dark.png) |
| ![Schnelleingabe](docs/images/main-quick-add-light.png) | ![Demnächst](docs/images/main-upcoming-light.png) |
| ![Filter & Labels](docs/images/main-filters-dark.png) | ![Erledigt](docs/images/main-completed-dark.png) |
| ![Listen](docs/images/main-libraries-dark.png) | ![Einstellungen](docs/images/main-settings-library-dark.png) |
| ![Anhänge einer Aufgabe](docs/images/main-task-attachments-light.png) | ![Anhänge, dunkel](docs/images/main-task-attachments-dark.png) |

![Schnelleingabe von überall](docs/images/quick-add-window-light.png)

## Die Liste als Ordner

```
Projekte/Eingang.json                              der Eingang (immer die Id „inbox“)
Projekte/Haus und Garten.json                      ein Projekt mit seinen Abschnitten
Aufgaben/Haus und Garten/Rasen mähen.json          eine offene Aufgabe im Ordner ihres Projekts
Erledigt/2026/2026-12-09 Batterien AA.json         eine erledigte Aufgabe
Labels/wichtig.json                                ein Label
Einstellungen.json                                 die Schlüsselwörter der Schnelleingabe
Anhänge/7c0a…/Angebot Becker.pdf                   ein Anhang der Aufgabe 7c0a…
.thixdo/                                           Änderungsprotokoll je Computer, Papierkorb
```

Alles im Detail: [docs/FORMAT.md](docs/FORMAT.md). Das Konzept: [docs/CONCEPT.md](docs/CONCEPT.md). MatDo als Liste:
[docs/MATDO-API.md](docs/MATDO-API.md).

## Installieren

- **Windows**: `MatDoSetup.exe` aus den [Releases](https://github.com/Real-TTX/MatDoDesktop/releases) – das Programm ist sein eigenes
  Setup (Installieren, Aktualisieren, Entfernen), pro Benutzer, ohne Administratorrechte.
- **macOS**: `MatDo-macOS-arm64.dmg` (Apple Silicon) oder `-x64.dmg` (Intel) – MatDo in „Programme“ ziehen.
- **Linux** (x64): `MatDo-linux-x64.tar.gz` entpacken und `./install.sh` starten – ohne Root-Rechte; `./install.sh --remove` entfernt es wieder.
- Auch über den **MatLauncher**.

Kanäle: **Release** (`main`, `0.1.<Build>-<Datum>`), **Nightly** (`dev`, `nightly-<Build>-<Datum>`); lokale Builds heißen `local-<Datum>`.

## Entwickeln

```powershell
dotnet build MatDo.slnx
dotnet test MatDo.slnx
dotnet run --project src/MatDo
dotnet run --project src/MatDo -- --snapshot docs/images     # alle Fenster als Bilder (hell, dunkel)
```

.NET 10, Avalonia 11.3 mit MatDesktop, SQLite. Hinweise zum Code: [CLAUDE.md](CLAUDE.md).

© Matthias Schmoldt
