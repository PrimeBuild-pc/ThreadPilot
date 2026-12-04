# Diagnostica Game Boost e confronto catture

Validazione locale del piano [game-boost-diagnostics-plan.md](../design/game-boost-diagnostics-plan.md), fatta tra il 30 novembre e il 1° dicembre 2026 con base `a056818` e modifiche non committate.

## Build e hardware

- Build Release self-contained win-x64 con 0 errori. Test: 1048/1048 superati.
- Macchina: Ryzen 7 5800X3D (un solo CCD, L3 da 96 MiB), RX 6950 XT, 2560×1440 a 360 Hz e 1080×1920 a 180 Hz, 32 GB di RAM, piano energetico personalizzato.
- PresentMon console 2.6.0, verificato con hash SHA-256 prima dell'avvio con privilegi elevati.
- La macchina ha `AllowGameDVR=0` per policy.

## Risultati

| Prova | Scenario | Risultato |
| --- | --- | --- |
| Idle | Windows Sandbox, tre finestre per build, tray e finestra aperta | Tray: CPU 0–0,016 s per entrambe le build. WS 149,4–150,4 MiB per Baseline, 150,6–151,2 MiB per Candidate. Finestra: WS 214,5–215,1 MiB per Baseline, 215,2–216,2 MiB per Candidate. In tutti i casi: I/O, processi figli, recorder e sessioni ETW a 0. |
| Timer (EventPipe `active-timer-count`) | Sandbox, 3 round da 5 campioni | Valori identici per Baseline e Candidate: tray 10/10/9/9/9, finestra 11/11/10/10/10. |
| Costo dell'osservatore | Scena sintetica WARP/DXGI sull'host, ordine A/B B/A A/B, tolleranza fissata prima della prova | Mediana 15,56–15,59 ms (scarto +0,01 ms). P99 16,56–16,59 ms (scarto −0,01 ms). Picchi 0/min. PresentMon: CPU 0,016–0,06 s, picco di WS circa 14,5 MB. |
| Import CSV | File sintetici e una cattura reale | 100 righe in 49 ms. 100.000 righe in 580 ms, con picco di WS 104 MB e pausa massima della UI di 37 ms. Cattura guidata di 30 s: 1913 intervalli, mediana 15,56 ms, P99 16,57 ms. |
| Ciclo di vita del recorder | Annullamento, istanza duplicata, uscita del gioco, eseguibile mancante, crash di ThreadPilot | A fine prova 0 recorder e 0 sessioni ETW. Dopo un crash, PresentMon chiude la sessione da solo in circa 122 s (`--timed 125`). |
| Diagnosi | Host | Il rapporto mostra L3, parking, HAGS, VRAM per display, refresh e Game Mode. HAGS risulta "preferenza attiva, non supportato", corretto per RDNA2. |

## Decisioni

- A funzione spenta il costo aggiunto non è misurabile: timer, processi ed ETW sono invariati. Restano invariati anche i valori predefiniti che dipendono dall'hardware.
- Il limite dopo un crash è accettato. Terminare PresentMon con un job object lascerebbe orfana la sessione ETW, mentre `--timed` la chiude.
- S6 (attivazione diretta della registrazione in background) resta rinviato. Per ora ThreadPilot mostra lo stato e apre Impostazioni.

## Verifiche aperte su altro hardware

- Coppie CPU-bound su Intel ibrido e su AMD dual-CCD, con piano Balanced e parking dei core.
- Letture HAGS e VRAM su NVIDIA.
- Catture in giochi con launcher, anti-cheat o Vulkan (#146 è chiusa con un solo titolo DX12 GOG).

## Gioco reale (4 dicembre 2026)

Cyberpunk 2077 (GOG, DX12, fullscreen, nessun launcher), stessa macchina, build Release del branch. La GUI è stata guidata con `agent-desktop`.

| Prova | Risultato |
| --- | --- |
| Attesa prima del segmento | Con un solo budget di 2 minuti dall'aggancio la cattura scadeva: intro e caricamento di Cyberpunk durano circa 90 s. Ora l'attesa dura fino a 10 minuti, in sessioni PresentMon `--timed 125` rinnovate (verificato: nuovo processo e nuova sessione ETW a ~125 s, mai due insieme). Il segmento usa una sessione nuova `--timed 45`. |
| Catture A2/B2 (gioco in primo piano, scena ferma) | A2: 4451 intervalli, mediana 6,64 ms, P99 9,11 ms, 148 FPS, 0 scartati. B2: 4861 intervalli, mediana 6,13 ms, P99 8,17 ms, 162 FPS, 0 scartati. Hardware: Independent Flip. I numeri della finestra coincidono con un calcolo indipendente dalle CSV. |
| Gioco coperto o minimizzato | Il fullscreen esclusivo si minimizza quando si clicca *Start segment* in ThreadPilot. Se resta coperto, quasi tutti i frame risultano non mostrati (2201 su 2204, Composed: Flip) e il riepilogo lo dice. Se resta minimizzato, PresentMon segnala buffer saturi e il segmento non arriva a 30 s: messaggio di errore chiaro, nessun residuo. |
| Stessa CSV come A e B | Coppia rifiutata: l'identità della cattura è l'hash SHA-256 del file. |
| Lingua | Finestra, riepilogo, delta e scala in italiano dopo il cambio lingua; il dialogo `AppMessageBox` (impostazioni non salvate) appare a tema e localizzato. |
| Pulizia | Dopo ogni prova, riuscita o fallita: 0 processi PresentMon e 0 sessioni ETW. |
