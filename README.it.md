# ThreadPilot ✈️

[English](README.md) · **Italiano** · [Deutsch](README.de.md) · [Español](README.es.md) · [Português (Brasil)](README.pt-BR.md)

**Controllo gratuito e open source dello scheduling della CPU su Windows 11: CPU Set, priorità e regole salvate, senza limiti né finestre insistenti.** Pensato per le CPU in cui lo scheduling conta: Intel ibride e AMD X3D / multi-CCD.

**[Scarica l'ultima versione](https://github.com/PrimeBuild-pc/ThreadPilot/releases/latest)**

![Pagina Processi in tema scuro e chiaro](assets/screenshots/overview-themes.png)

## Cos'è ThreadPilot?

Un centro di controllo dei processi per Windows 11: CPU Set e affinità, priorità di CPU, memoria e I/O, modalità efficienza, piani di alimentazione, posizionamento degli interrupt dei dispositivi e regole salvate che si applicano all'avvio di un processo. Applica i controlli che scegli e mostra il risultato; non è un overlay di prestazioni.

## Perché usarlo

- Gratuito e open source (AGPL-3.0): nessuna versione a pagamento, nessun limite.
- Fatto per le CPU moderne: CPU Set dalla topologia reale (P-core/E-core Intel, CCD e gruppi L3 AMD), gruppi di processori e più di 64 CPU.
- Misura invece di indovinare: registra due prove con Intel PresentMon e confronta FPS, 1% low e P99 prima di tenere una modifica.
- Ogni modifica è visibile e reversibile: registro Attività, **Annulla ultima modifica**, e Game Boost ripristina tutto quando il gioco si chiude.
- Leggero (nella tray: meno dello 0,1% di un core e fino a 22 MB di working set in media (picchi fino a 45 MB)) e senza telemetria ([privacy](docs/PRIVACY.md)), 20 lingue, aggiornamenti tramite WinGet e Chocolatey.

ThreadPilot nasce come alternativa open source a [Process Lasso](https://bitsum.com/), uno strumento maturo con una storia molto più lunga.

## Funzioni

- **Processi:** elenco in tempo reale con filtri; priorità, priorità di memoria e I/O, modalità efficienza (EcoQoS) e scelta dei core. La priorità Alta avvisa, Tempo reale è bloccata.
- **Processi da controllare** (disattivato di default): segnala con un'icona i processi sospetti e ne spiega i motivi. Controlla solo sul tuo PC; non è un antivirus e non blocca nulla.
- **Maschere CPU:** selezioni di core riutilizzabili, applicabili anche al gioco in primo piano con una scorciatoia globale.
- **Regole:** salva la configurazione di un processo e applicala al suo avvio; cambia piano di alimentazione quando certe app si aprono o si chiudono.
- **Piani anti-stutter:** un clic copia il piano attivo e tiene il processore al 100% senza core parking, per un singolo gioco ([pro e contro](docs/anti-stutter.md)).
- **Game Boost** (disattivato di default): tiene il gioco sui core migliori, sposta le app in background e ripristina tutto alla chiusura.
- **Interrupt e latenza:** misura quale core sostiene il lavoro dei driver e quale driver lo causa, poi sposta gli interrupt dei dispositivi, con ripristino sempre disponibile.
- **Diagnostica:** rapporto sulle impostazioni di gioco e confronto tra due catture, con il nome del processo o driver che occupava la CPU durante uno stutter.
- **Area di notifica e scorciatoie:** avvio con Windows nella tray, menu, scorciatoie globali.
- **Riga di comando:** `tp` fa da terminale tutto quello che fa la finestra ([docs/cli.md](docs/cli.md)).

## Installazione

| Canale | Comando o link |
|---|---|
| WinGet | `winget install --id PrimeBuild.ThreadPilot -e` |
| Chocolatey | `choco install threadpilot` |
| GitHub | [Ultima release](https://github.com/PrimeBuild-pc/ThreadPilot/releases/latest): `Setup.exe` (installer) o `Portable.zip` |

Le release non sono ancora firmate: confronta il file con `SHA256SUMS.txt` della stessa release (`Get-FileHash <file> -Algorithm SHA256`).

**Requisiti:** Windows 11 (build 22000+) e diritti di amministratore.

**Disinstallazione:** con il Setup da Impostazioni → App → App installate; con la versione portable esegui `uninstall.bat`. Dettagli in [Troubleshooting](docs/TROUBLESHOOTING.md#uninstall-details).

## Riga di comando (`tp`)

```powershell
tp status                                   # ThreadPilot è in esecuzione?
tp process list --sort cpu --top 10         # processi più attivi
tp process set cyberpunk2077 --priority high --affinity "P-cores" --dry-run
tp powerplan set "Ultimate Performance"
tp gameboost on
```

La lettura funziona da qualsiasi terminale; **le modifiche richiedono un terminale amministratore**.

## Domande frequenti

**SmartScreen mi avvisa all'installazione. È sicuro?** Le release non sono firmate finché non sarà attiva la firma SignPath. Controlla lo SHA-256, poi **Ulteriori informazioni → Esegui comunque**. Ogni release è compilata dalla CI a partire da questo codice pubblico.

**Perché servono i diritti di amministratore?** Per modificare le impostazioni degli altri processi.

**Posso essere bannato da un anti-cheat?** Usa API standard di Windows e non inietta nulla. Non aggira anti-cheat né processi protetti, e non è testato contro specifici sistemi anti-cheat. Se le regole di un gioco vietano di toccarne il processo, non farlo.

**Come annullo una modifica?** **Annulla ultima modifica** nella pagina Processi, disattiva la regola in Regole, o spegni Game Boost in Ottimizzazioni.

**Funziona anche a ThreadPilot chiuso?** No. Le regole si applicano solo mentre è in esecuzione: lascialo nella tray con l'avvio automatico.

## Altro

Galleria, compilazione dai sorgenti, architettura e contributi sono nel [README in inglese](README.md). Licenza [AGPL-3.0](LICENSE).
