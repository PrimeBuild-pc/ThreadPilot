# ThreadPilot ✈️

[English](README.md) · [Italiano](README.it.md) · **Deutsch** · [Español](README.es.md) · [Português (Brasil)](README.pt-BR.md)

**Kostenlose Open-Source-Steuerung des CPU-Schedulings unter Windows 11: CPU Sets, Prioritäten und gespeicherte Regeln, ohne Limits oder Werbefenster.** Gemacht für CPUs, bei denen das Scheduling zählt: Intel Hybrid und AMD X3D / Multi-CCD.

**[Neueste Version herunterladen](https://github.com/PrimeBuild-pc/ThreadPilot/releases/latest)**

![Prozessseite im dunklen und hellen Design](assets/screenshots/overview-themes.png)

## Was ist ThreadPilot?

Eine Prozesszentrale für Windows 11: CPU Sets und Affinität, CPU-, Arbeitsspeicher- und E/A-Priorität, Effizienzmodus, Energiesparpläne, Platzierung von Geräte-Interrupts und gespeicherte Regeln, die beim Start eines Prozesses greifen. Die App setzt um, was du auswählst, und zeigt das Ergebnis; sie ist kein Leistungs-Overlay.

## Warum ThreadPilot

- Kostenlos und Open Source (AGPL-3.0): keine Bezahlversion, keine Einschränkungen.
- Für moderne CPUs: CPU Sets aus der echten Topologie (Intel P-/E-Kerne, AMD CCDs und L3-Gruppen), Prozessorgruppen und mehr als 64 CPUs.
- Messen statt raten: Zwei Durchläufe mit Intel PresentMon aufnehmen und FPS, 1 % Low und P99 vergleichen, bevor du eine Änderung behältst.
- Jede Änderung ist sichtbar und umkehrbar: Aktivitätsprotokoll, **Letzte Änderung rückgängig**, und Game Boost stellt beim Beenden des Spiels alles wieder her.
- Leichtgewichtig (im Infobereich: weniger als 0,1 % eines Kerns und im Mittel bis zu 22 MB Working Set (Spitzen bis 45 MB)) und ohne Telemetrie ([Datenschutz](docs/PRIVACY.md)), 20 Sprachen, Updates über WinGet und Chocolatey.

ThreadPilot begann als Open-Source-Alternative zu [Process Lasso](https://bitsum.com/), einem ausgereiften Werkzeug mit deutlich längerer Geschichte.

## Funktionen

- **Prozesse:** Live-Liste mit Filtern; Priorität, Arbeitsspeicher- und E/A-Priorität, Effizienzmodus (EcoQoS) und Kernauswahl. „Hoch“ warnt, „Echtzeit“ ist gesperrt.
- **Zu prüfende Prozesse** (standardmäßig aus): markiert auffällige Prozesse mit einem Symbol und nennt die Gründe. Die Prüfung läuft nur auf deinem PC; kein Virenscanner, es wird nichts blockiert.
- **CPU-Masken:** wiederverwendbare Kernauswahlen, per globalem Tastenkürzel auch auf das Spiel im Vordergrund anwendbar.
- **Regeln:** Prozesseinstellungen speichern und beim Start automatisch anwenden; Energiesparplan wechseln, wenn bestimmte Apps starten oder enden.
- **Anti-Stutter-Energiepläne:** Ein Klick kopiert den aktiven Plan und hält den Prozessor ohne Core Parking auf 100 %, für ein einzelnes Spiel ([Abwägungen](docs/anti-stutter.md)).
- **Game Boost** (standardmäßig aus): hält das Spiel auf den besten Kernen, verschiebt Hintergrund-Apps und stellt beim Beenden alles wieder her.
- **Interrupts und Latenz:** messen, welcher Kern die Treiberarbeit trägt und welcher Treiber sie verursacht, dann Geräte-Interrupts verschieben, jederzeit wiederherstellbar.
- **Diagnose:** Bericht zu Spieleinstellungen und Vergleich zweier Aufnahmen, mit Namen des Prozesses oder Treibers, der bei einem Ruckler die CPU belegte.
- **Infobereich und Tastenkürzel:** Start mit Windows im Infobereich, Tray-Menü, globale Tastenkürzel.
- **Befehlszeile:** `tp` kann alles, was das Fenster kann ([docs/cli.md](docs/cli.md)).

## Installation

| Kanal | Befehl oder Link |
|---|---|
| WinGet | `winget install --id PrimeBuild.ThreadPilot -e` |
| Chocolatey | `choco install threadpilot` |
| GitHub | [Neueste Version](https://github.com/PrimeBuild-pc/ThreadPilot/releases/latest): `Setup.exe` (Installer) oder `Portable.zip` |

Die Releases sind noch nicht signiert: Vergleiche die Datei mit `SHA256SUMS.txt` derselben Version (`Get-FileHash <file> -Algorithm SHA256`).

**Voraussetzungen:** Windows 11 (Build 22000+) und Administratorrechte.

**Deinstallation:** beim Setup über Einstellungen → Apps → Installierte Apps; bei der portablen Version `uninstall.bat` ausführen. Details in der [Fehlerbehebung](docs/TROUBLESHOOTING.md#uninstall-details).

## Befehlszeile (`tp`)

```powershell
tp status                                   # läuft ThreadPilot?
tp process list --sort cpu --top 10         # aktivste Prozesse
tp process set cyberpunk2077 --priority high --affinity "P-cores" --dry-run
tp powerplan set "Ultimate Performance"
tp gameboost on
```

Lesen funktioniert in jedem Terminal; **Änderungen brauchen ein Administrator-Terminal**.

## Häufige Fragen

**SmartScreen warnt beim Installer. Ist er sicher?** Bis die SignPath-Signierung aktiv ist, sind die Releases nicht signiert. SHA-256 prüfen, dann **Weitere Informationen → Trotzdem ausführen**. Jede Version wird per CI aus diesem öffentlichen Code gebaut.

**Warum Administratorrechte?** Um Einstellungen anderer Prozesse zu ändern.

**Kann mich ein Anti-Cheat sperren?** ThreadPilot nutzt Standard-APIs von Windows und injiziert nichts. Es umgeht weder Anti-Cheat noch geschützte Prozesse und ist nicht gegen bestimmte Anti-Cheat-Systeme getestet. Verbieten die Spielregeln Eingriffe in den Prozess, lass es sein.

**Wie mache ich eine Änderung rückgängig?** **Letzte Änderung rückgängig** auf der Prozessseite, die Regel unter Regeln deaktivieren oder Game Boost unter Optimierungen ausschalten.

**Wirkt es auch, wenn ThreadPilot geschlossen ist?** Nein. Regeln gelten nur, solange die App läuft: Lass sie mit Autostart im Infobereich.

## Mehr

Galerie, Bauen aus dem Quellcode, Architektur und Mitwirken stehen in der [englischen README](README.md). Lizenz [AGPL-3.0](LICENSE).
