# Piano per Game Boost e diagnosi per gioco

28 novembre 2026 · ThreadPilot al commit `178dddb`

ThreadPilot deve aiutare a scegliere e verificare le proprie ottimizzazioni. L'analisi per gioco risponde a una domanda precisa: **questa configurazione di Game Boost migliora i frametime su questo PC e in questa scena?** L'utente può partire da due catture esterne e, in una fase successiva, avviare una prova guidata da ThreadPilot.

Sono già confermati il collaudo Game Boost acceso/spento, lo stato della registrazione in background di Windows con collegamento a Catture, il confronto CSV in Performance e la diagnosi del parking sui Ryzen dual-CCD. Le 27 selezioni aggiuntive sono valutate sotto. [Analisi di FlatLine e screenshot](../validation/flatline-threadpilot-2026-11-28.md) · [FlatLine](https://code.fileshare.shadowliveservices.com/erock/FlatLine)

## Dove agisce ogni funzione

- **Game Boost automatico.** Continua ad applicare politiche temporanee di scheduling ai processi della sessione. Riusa regole, precedenze, selezione del background e journal esistenti. Una nuova raccomandazione basata sui test può diventare **Usa per questo gioco** dopo conferma. Le sessioni successive riapplicano solo le scelte autorizzate e compatibili con lo stato rilevato. La regola esplicita dell'utente ha precedenza. [Politica CPU](../../Services/GameBoostPolicy.cs) · [Servizio di sessione](../../Services/GameSessionService.cs) · [Regola persistente](../../Models/PersistentProcessRule.cs)
- **Diagnosi per gioco.** Raccoglie su richiesta stato hardware e Windows, dati della sessione e modifiche effettive di Game Boost. Le schede mostrano l'evidenza, il grado di certezza e l'azione disponibile. Una differenza nei frametime può motivare un test o un suggerimento. Per attribuire un problema a driver, cache shader, streaming o altro servono segnali specifici.
- **Tweak manuali.** Le modifiche globali richiedono un'azione esplicita. Ogni nuovo toggle deve leggere lo stato effettivo, distinguere lo stato sconosciuto da quello gestito da policy e verificare il ripristino dei valori precedenti, inclusi i valori assenti. Le azioni guidate riusano le pagine Windows o i servizi di ThreadPilot. [Catalogo Tweak](../../Services/ISystemTweaksService.cs) · [Tweak nella UI](../../ViewModels/SystemTweaksViewModel.cs)

L'analisi per gioco parte disattivata e si usa su richiesta. Se disattivata o inutilizzata, introduce zero timer, polling, sessioni ETW e processi ausiliari. L'attivazione della diagnosi e l'autorizzazione ad applicare un profilo durante il gioco sono scelte indipendenti. L'uso professionale continua a passare dalle regole per processo.

## Fasi implementative

### 1. Baseline Game Boost e prima scheda diagnostica

1. Con PresentMon upstream, registrare un gioco realmente CPU-bound su Intel ibrido e su Ryzen dual-CCD, preferibilmente uno con L3 asimmetrico. Aggiungere un Ryzen simmetrico prima di cambiare la sua politica predefinita. Usare la stessa scena, impostazioni e piano per ogni coppia. Fare almeno tre coppie con ordine bilanciato, controllando warm-up, cache, cap e frame generation. Annotare impostazioni, versione, condizioni e qualsiasi cambio di CPU Sets durante la prova.
2. Nella pagina Tweak, aggiungere lo stato della registrazione in background e il collegamento a Catture. Leggere su apertura o refresh. Affiancare il conteggio delle impostazioni pertinenti alla diagnosi del gioco usando gli stessi dati. Valutare il toggle separatamente dopo le prove di lettura, scrittura e ripristino.
3. Nella diagnosi AMD, mostrare gruppi L3, piano attivo, Game Mode, stato driver e parking effettivo quando leggibile. Distinguere CPU Sets richiesti da quelli effettivamente utili e marcare lo stato sconosciuto quando i dati non bastano. Verificare con Balanced e con parking/unparking su hardware compatibile prima di intervenire sulla policy. Le rilevazioni durante una prova riusano la sessione Game Boost esistente. [Verifica Intel i9-12900K](../validation/intel-hybrid-12900k.md) · [Verifica Ryzen 5800X3D](../validation/game-boost-benchmarks-2026-11-28.md)

**Condizione per cambiare l'automatico.** Riprodurre il problema a cui risponde la modifica, misurare un vantaggio oltre la variabilità tra prove e verificare che audio, streaming e background selezionato restino utilizzabili. Se il CCD di destinazione viene effettivamente parcheggiato e la collocazione ne risente, sospendere solo le assegnazioni temporanee possedute da Game Boost e rivalutarle dopo l'unparking. La saturazione del gruppo del gioco resta un segnale distinto. Il primo confronto Intel aggiuntivo è *solo offload del background* contro l'attuale confinamento del gioco, con invariati gli altri parametri.

### 2. Confronto di due catture e suggerimenti

In Performance, aggiungere **Confronta due catture**. Prima versione con CSV PresentMon elaborati all'import, supporto esplicito alle versioni testate e scelta di processo/swap chain se ambigua. Mostrare mediana e P99 in millisecondi, FPS medi, picchi al minuto con soglia dichiarata e condizioni del confronto. Conservare i picchi nella riduzione dei dati per disegnare il grafico. Distinguere frame resi, mostrati e scartati se disponibili e segnalare campioni troppo brevi o non confrontabili. Nessun vincitore automatico quando l'effetto è dentro la variabilità.

Riutilizzare la timeline e l'audit per spiegare regole, modalità, CPU Sets e piano effettivamente applicati. Con catture esterne senza marker allineabili, mostrare il contesto annotato dall'utente. Se emerge un vantaggio ripetibile, offrire la configurazione compatibile tramite le regole o i controlli già esistenti. Una sessione può terminare con un suggerimento, con una scelta confermata da ricordare per gioco o con esito inconcludente. [Metriche correnti](../../Services/IPerformanceMonitoringService.cs) · [Timeline](../../ViewModels/PerformanceViewModel.cs) · [Formato CSV PresentMon](https://github.com/GameTechDev/PresentMon/blob/main/README-ConsoleApplication.md)

### 3. Cattura guidata a richiesta

Scegliere il gioco, armare una prova, aprire il gioco come al solito, riconoscere il processo effettivo e mostrare **In attesa dei frame**. Riutilizzare il rilevamento esistente dove identifica affidabilmente l'eseguibile. Distinguere launcher, processo di gioco, PID riutilizzato e più istanze. Avviare PresentMon upstream filtrando il processo e contare dal primo frame valido osservato. L'utente può iniziare il tratto misurato dopo il caricamento per ripetere la stessa scena. Mostrare quando il rilevamento tardivo perde l'inizio o quando arrivano zero frame.

Limitare attesa e durata e chiudere il recorder su timeout, annullamento, uscita dal gioco, chiusura dell'app o errore. Verificare l'assenza di sessioni ETW o processi residui anche in caso di interruzione. Un'acquisizione armata prima dell'avvio potrebbe ridurre la latenza di rilevamento. Va valutata solo se il primo approccio perde frame rilevanti e l'overhead durante l'attesa è accettabile. Le prove di questa fase restano locali e possono essere cancellate dall'utente.

Il riferimento SCSKiller è l'esperienza di una prova armata che parte quando l'utente avvia il gioco e arrivano i frame. Per ThreadPilot il backend proposto è PresentMon esterno, con rilevamento e controllo nel processo di ThreadPilot. La preparazione delle cache shader rimane una funzione di SCSKiller. [Flusso SCSKiller](https://github.com/BlueHeisenberg/SCSKiller/blob/05205ef1f6c3914b1f1245d133ebc710e2d30b52/src/SCSKiller.App/BeforeAfterUi.cs#L120) · [Documentazione PresentMon](https://github.com/GameTechDev/PresentMon/blob/main/README-ConsoleApplication.md)

## Decisione sulle 27 selezioni

La fattibilità è una stima di implementazione e collaudo. Il valore dei tweak rimane da misurare sul gioco e sull'hardware pertinenti.

| Selezione | Decisione | Fattibilità e condizione |
| --- | --- | --- |
| C1 · Solo P-core su Intel ibridi | **Game Boost, già presente.** Mostrare il perché nella diagnosi e confrontare con scheduling libero per gioco. | Bassa per visibilità, media per una scelta per gioco. Verificare su Intel con topologie diverse e, se disponibile, APO. |
| C2 · Solo CCD con 3D V-Cache | **Game Boost, già presente.** Rendere visibili gruppo scelto e differenza L3. Misurare V-Cache contro scheduling libero dove utile. | Bassa per visibilità, media per collaudo su AMD asimmetrico. |
| C3 · Solo un CCD con L3 equivalenti | **Game Boost, già presente in Isolation.** Presenza come configurazione da confrontare per giochi sensibili al passaggio tra CCD. | Bassa per spiegazione, media per collaudo. Controllare la regressione sui titoli che sfruttano più core. |
| C4 · Background su E-core o altro CCD | **Game Boost, già presente su elenco selettivo.** Prima introdurre diagnosi parking, poi provare l'offload come unica modifica quando serve. | Media. Conservare esclusioni, regole esplicite e ripristino. |
| C5 · High al gioco, Below Normal al background | **Manuale, riusando le priorità e le regole.** Testare High solo sul gioco scelto. Provare Below Normal separatamente su uno specifico processo in contesa. | Bassa con le regole esistenti. Above Normal resta l'opzione prudente di Game Boost. Una nuova politica automatica richiede risultati ripetibili. |
| U1 · Distribuire il lavoro di streaming | **Esperimento manuale per titolo.** È il primo tweak Unreal che proverei con un problema di traversal ripetibile. | Media per il test, alta per la manutenzione di un editor generalizzato. Verificare frametime e pop-in. |
| U2 · Diradare la garbage collection | **Rimandare.** | Alta per un risultato affidabile. Richiede sessioni lunghe, RAM e picchi di GC osservabili. |
| U3 · Pool texture a metà VRAM | **Suggerimento condizionale** se la pressione sulla memoria video è osservabile. Valori manuali per titolo. | Media per rilevare la pressione, alta per un preset sicuro. La metà della VRAM non è un budget universale. |
| U4 · Cache shader e PSO tra sessioni | **Indicazione per titolo e rimando a SCSKiller** dove supportato. | Media come guida verificata. Cache a freddo e a caldo sono due prove distinte. |
| U5 · Disattivare il frame smoothing di Unreal | **Manuale** per titoli verificati quando il limite del gioco entra in conflitto con un altro cap. | Bassa per una guida con evidenza, alta come intervento generico. |
| S1 · Attivare Windows Game Mode | **Tweak già presente.** Riportare stato e collegare l'azione esistente dalla diagnosi. | Bassa. Distinguere valore assente e comportamento predefinito di Windows. |
| S2 · Ottimizzazioni per giochi in finestra | **Tweak guidato già presente.** Aggiungere stato e suggerimento solo quando leggibili e pertinenti, soprattutto DX10/11 in finestra o borderless. | Bassa per guida, media per stato affidabile con Auto HDR e override per app. |
| S4 · Disattivare il cap globale NVIDIA | **Diagnosi e azione manuale.** Evidenziare il possibile conflitto e indicare il percorso NVIDIA. | Media per lettura documentata e affidabile su driver diversi. Le scritture DRS globali restano rinviate. |
| S5 · Piano Bilanciato per Ryzen X3D | **Suggerimento su topologia e driver pertinenti.** Per l'azione riusare il selettore piani di ThreadPilot. | Bassa per mostrare il piano, media per validare la raccomandazione. Mantenere le associazioni per app esplicite. |
| S6 · Disattivare direttamente la registrazione in background con ripristino | **Secondo passo dopo stato e collegamento.** Toggle manuale solo per configurazioni supportate e non governate da policy. | Media. Verificare stato effettivo, valore assente, utente corretto, riavvio se richiesto e modifiche esterne prima di Undo. |
| D1 · Stato driver AMD 3D V-Cache Optimizer | **Diagnosi Ryzen dual-CCD**, prima fase. | Bassa–media. Mostrare presenza/versione e stato sconosciuto se non ricavabile. |
| D2 · Microcode Intel Core 13ª/14ª gen | **Diagnosi informativa**, dopo l'inventario di base. | Media. Servono identificazione CPU e fonte attendibile. Per soglie e azioni rimandare a Intel/OEM, con valori aggiornabili. |
| D3 · Stato HAGS | **Diagnosi informativa** accanto all'azione guidata esistente. | Media per distinguere abilitato, disabilitato, non supportato e sconosciuto. |
| D4 · Stato HVCI | **Già presente.** Riutilizzare in diagnosi come informazione di sicurezza. | Bassa. |
| D5 · V-Sync NVIDIA | **Diagnosi opzionale** se utile per spiegare una cattura limitata. | Media. Distinguere configurato da effettivo e globale da per gioco. |
| D6 · Modalità bassa latenza NVIDIA | **Diagnosi opzionale** come contesto della cattura. | Media. Etichettare il valore di profilo e tenerlo distinto da Reflex o dal comportamento misurato. |
| D7 · Gestione energia NVIDIA | **Diagnosi opzionale** dopo le letture più utili. | Media. Mostrare il valore del profilo, senza dedurre un beneficio da quello solo. |
| D8 · Refresh e G-SYNC/FreeSync | **Diagnosi della cattura.** Refresh per monitor; VRR da dichiarare o mostrare come sconosciuto quando manca conferma. | Bassa per refresh, media per correlare monitor, driver e modalità di presentazione. |
| D9 · CPU, GPU, VRAM, RAM e monitor | **Riepilogo a richiesta** nella diagnosi. | Bassa–media. Riutilizzare inventario e topologia. Nei sistemi multi-GPU identificare quale adattatore viene effettivamente usato solo se osservabile. |
| D10 · Export diagnostico | **Manuale** dopo la prima versione della diagnosi. | Bassa–media. Anteprima, salvataggio locale e possibilità di escludere percorsi, nomi o dati non pertinenti. |
| A1 · Applica/annulla cap RTSS per gioco | **Rimando a FlatLine o al limiter configurato dall'utente.** ThreadPilot può registrare il cap dichiarato come condizione del test. | Il valore incrementale di gestione e rollback RTSS è basso rispetto a compatibilità e supporto. |
| A4 · Fix manuali per titoli, compreso Batman: Arkham City | **Rimando a guide per titolo.** Possibile collegamento contestuale se serve a interpretare una diagnosi già supportata. | Bassa per un collegamento verificato. Alta per mantenere un catalogo e installare componenti nei giochi. |

Per U1–U5, se una prova manuale mostra un beneficio ripetibile, il primo deliverable è una guida per quel titolo. Qualunque scrittura futura in `Engine.ini` richiede il gioco chiuso, anteprima della modifica, backup fedele con codifica e commenti, scrittura atomica e ripristino che preservi gli interventi successivi dell'utente. [Configurazione texture streaming di Epic](https://dev.epicgames.com/documentation/en-us/unreal-engine/texture-streaming-configuration-in-unreal-engine) · [Cache PSO di Epic](https://dev.epicgames.com/documentation/en-us/unreal-engine/manually-creating-bundled-pso-caches-in-unreal-engine)

## Verifica prestazionale per ogni fase

| Scenario | Misura e condizione di accettazione |
| --- | --- |
| Tray, funzioni disattivate | Confrontare build di riferimento e candidata sulla stessa macchina, con almeno tre finestre a regime per build. Misurare CPU in secondi, risvegli, private bytes/working set, I/O, timer e processi. Zero nuova attività periodica o processi. Gli altri costi a riposo devono stare nella variabilità osservata della baseline. |
| Funzioni disponibili e inutilizzate | Ripetere la prova fuori dal tray con la UI aperta, poi nel tray. Verificare che la navigazione in Tweak esegua solo le letture richieste e le rilasci all'uscita. Nessuna sessione di cattura senza armamento. |
| Import CSV | Provare catture piccole, grandi, malformate e annullate. Registrare durata, picco di memoria e reattività della UI. Verificare che i picchi restino visibili e che le risorse tornino al livello atteso terminato l'import. |
| Gioco, costo della misura | Confrontare la stessa sessione sotto un osservatore esterno in entrambi i casi, con e senza workflow di cattura ThreadPilot. Usare prove separate se due recorder interferiscono. Confrontare frametime P99, picchi al minuto, CPU/memoria/I/O del recorder e frame persi all'avvio. Definire la tolleranza pratica sul riferimento prima di giudicare il risultato. |
| Game Boost acceso/spento e nuove policy | Usare identica strumentazione nei due bracci. Registrare mediane e dispersione, priorità/CPU Sets effettivi, comportamento durante alt-tab, esclusioni e carico concorrente. Ripetere su Intel ibrido e AMD dual-CCD prima di cambiare i default. Una scena GPU-bound serve come controllo. |
| Fine sessione e ripristino | Annullamento, timeout, uscita gioco, arresto anomalo, riconnessione, regole concorrenti e permessi insufficienti. Verificare assenza di recorder/sessioni residue e ripristino delle sole impostazioni possedute da ThreadPilot. |

Il report di collaudo per ciascuna fase deve riportare build, hardware, scenario, risultati grezzi e decisione. Per la prima consegna bastano il collaudo baseline, lo stato della registrazione in background e i dati diagnostici sul parking che risultano verificabili. Il confronto CSV e il recorder guidato seguono come due consegne misurabili separatamente.
