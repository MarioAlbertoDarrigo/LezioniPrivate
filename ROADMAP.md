# Roadmap del Progetto PhoneBox (Fork Personalizzato)

Questo documento definisce la roadmap di evoluzione e personalizzazione del fork di **PhoneBox** (importato da [`ersinkoc/phonebox`](https://github.com/ersinkoc/phonebox) su `upstream/main` al commit `46f72ad2d6a7ddf9514c988037e67589b6cc795b`, ovvero il tag `v0.11.2` [`1296f89eeb2fc1136b3eaf543f09d3a765387662`] più 2 commit, licenza MIT), articolata tra gli obiettivi dell'**MVP** e il **Backlog per le release successive**.

Per l'analisi dettagliata di ciò che è già presente nel codice upstream importato (`46f72ad2`), di ciò che va adattato e per l'audit completo riga per riga sulle letture di credenziali/file locali e sulle chiamate Internet, consulta [`docs/ANALISI_FORK.md`](docs/ANALISI_FORK.md) e la specifica [`docs/SICUREZZA.md`](docs/SICUREZZA.md).
*(Il documento storico della roadmap originale upstream è conservato in [`docs/ROADMAP-upstream.md`](docs/ROADMAP-upstream.md) solo per riferimento).*

---

## Decisioni Architetturali e di Prodotto

1. **Base Upstream (`v0.11.2` + 2 commit = `46f72ad2d6a7ddf9514c988037e67589b6cc795b`)**:
   - Il fork parte da `upstream/main` al commit `46f72ad2d6a7ddf9514c988037e67589b6cc795b` (2 commit oltre il tag `v0.11.2`), scelto espressamente perché il commit `46f72ad2` introduce nell'app Android il pulsante **"Incolla un link di associazione"** (*Paste a pairing link*, `#988` / `#1667`), indispensabile per testare il pairing Wi-Fi sull'**Emulatore Android** senza fotocamera.
2. **PC di riferimento: macOS Apple Silicon (`osx-arm64`)**:
   - Il Mac di Mario è **Apple Silicon (`osx-arm64`)**: la priorità assoluta di sviluppo, compilazione, pacchettizzazione (`.app` / `.dmg`) e istruzioni per l'agent desktop (`.NET 10`) è assegnata a **macOS Apple Silicon (`osx-arm64`)**.
   - Il supporto agli altri target ereditati da upstream (`osx-x64`, Windows e Linux) viene mantenuto nel codice e nella CI, ma tutte le scelte UX, le azioni rapide predefinite e le verifiche danno priorità a **macOS `osx-arm64`**.
3. **Telefono di test: Emulatore Android e supporto Android 5.0+ (API 21)**:
   - Lo sviluppo e la verifica funzionale dell'app Android (`Kotlin + WebView`, `minSdk = 21`) avvengono primariamente tramite **Emulatore Android** su macOS, garantendo al contempo la compatibilità per il sideload dell'APK su smartphone reali **Android 5.0+ (API 21)** con **tema scuro a card**.
4. **Connessione duale: USB (`adb reverse`) e Wi-Fi locale (LAN)**:
   - L'MVP supporta e documenta sia il collegamento via **USB (`adb reverse`)** sia il collegamento via **Wi-Fi locale (LAN)**, includendo esplicitamente gli scenari su **Emulatore Android** (`adb reverse` e connessione di rete verso l'host macOS tramite `10.0.2.2` o IP LAN con pairing tramite link incollato senza fotocamera).
5. **Politica Internet / Offline ed Eccezioni Ammesse**:
   - **Tutto l'MVP funziona offline; per tutto il resto nessun dato deve uscire dalla rete locale**.
   - Le uniche eccezioni Internet ammesse sono:
     * **Meteo (MVP)**: opzionale e **disattivabile** tramite un interruttore chiaro nelle impostazioni, con richieste effettuate dall'**agent desktop** anziché direttamente dal telefono.
     * **Modulo Cursor (Backlog — Cloud Agents API)** e **Modulo Grok Bot (Backlog — lancio routine via webhook + apertura app)**: quando verranno implementati nel backlog, saranno **accesi di default ma disattivabili dalle impostazioni**.
   - Tutte le integrazioni upstream verso assistenti di coding non utilizzati vengono **disattivate e nascoste** in modo pulito e compatibile con la struttura upstream.
6. **Identità e Licenza**:
   - Il nome e l'icona restano **PhoneBox** per il momento.
   - Pieno rispetto della licenza MIT originale (`LICENSE` con `Copyright (c) 2026 Ersin KOÇ` e `NOTICE` con `Copyright (c) Ersin KOÇ` e `Copyright (c) 2026 Mario Alberto D'Arrigo`), con l'impegno di includere `LICENSE` e `NOTICE` nelle build distribuite (APK, DMG e installer desktop) e nella schermata Licenze dedicata.

---

## Obiettivi MVP

Le seguenti funzionalità costituiscono il perimetro dell'MVP e verranno rifinite/adattate in Pull Request incrementali e separate a partire dalla base upstream importata:

### 1. Dashboard Iniziale, Pagine/Widget Configurabili e Pairing Sicuro Offline (USB e Wi-Fi LAN)
- **Dashboard iniziale**: visualizzazione immediata di orologio, data, riepilogo stato sistema e media in riproduzione con tema scuro a card su griglia 12×6.
- **Pagine e widget configurabili**: gestione completa delle pagine e dei widget tramite l'editor locale dell'agent desktop (`http://127.0.0.1:8765`), con disattivazione/occultamento dei widget e dei servizi in background non pertinenti o che effettuano chiamate esterne non richieste.
- **Pairing sicuro 100% offline (USB e Wi-Fi locale)**:
  - Connessione immediata via `adb reverse` (cavo USB o emulatore Android) con chiave dedicata e certificato TLS con pinning SHA-256.
  - Pairing Wi-Fi locale (e rete emulatore `10.0.2.2` / IP LAN del Mac) tramite **codice manuale corto a 8 caratteri** (monouso, TTL 5 minuti, lockout dopo 5 tentativi errati su `POST /api/pair/exchange`), QR code `phonebox://pair` o link di pairing incollabile (*Paste a pairing link*), eliminando qualsiasi dipendenza da pagine web esterne per l'apertura o la decodifica del codice di associazione.

### 2. Grafici Live CPU, GPU, RAM e Rete
- **Telemetria in tempo reale su macOS**: raccolta accurata delle metriche di sistema (carico e temperatura CPU/GPU su Apple Silicon e Intel tramite SMC/IOKit, utilizzo memoria RAM e traffico di rete download/upload).
- **Anelli temperatura/uso e storico**: visualizzazione tramite indicatori ad anello (*Gauge* / *Ring*) per uso e temperatura e grafici storici scorrevoli nelle card del pannello.

### 3. Griglia Azioni Rapide Configurabile (Default macOS + Comandi da Terminale Personalizzati)
- **Azioni rapide predefinite su macOS**:
  1. **Terminale** (apertura `Terminal.app` o terminale configurato)
  2. **Editor** (**Visual Studio Code**)
  3. **Browser** (apertura del browser predefinito)
  4. **Finder** (apertura di una finestra del Finder)
  5. **Musica** (apertura dell'app `Musica` / `Music.app`)
  6. **Chat** (**app Grok Bot**)
  7. **Screenshot** (acquisizione screenshot su macOS)
  8. **Blocco schermo** (blocco immediato della sessione macOS)
  9. **Sospendi il Mac** (*Sleep* — **protetto da conferma sul telefono verificata lato server tramite challenge monouso**)
  10. **Riavvia il Mac** (*Restart* — **protetto da conferma sul telefono verificata lato server tramite challenge monouso**)
  11. **Spegni il Mac** (*Shut Down* — **protetto da conferma sul telefono verificata lato server tramite challenge monouso**)
- **Comandi da terminale personalizzati ed eseguibili esterni**:
  - Possibilità di aggiungere azioni rapide e task che eseguono comandi da terminale o script/eseguibili esterni.
  - **Vincolo di sicurezza**: i comandi sono **definiti e salvati esclusivamente sul Mac** nelle impostazioni dell'agent desktop (il telefono invia solo l'ID dell'azione, mai stringhe di comando) e **ogni comando da terminale o eseguibile esterno chiede sempre conferma (tocco per armare, poi conferma entro 30 s)** tramite challenge/lease monouso emessa dal server (legata a ID azione e dispositivo e consumata al primo uso).

### 4. Controlli Media (Now Playing e Volume)
- **Card Now Playing**: titolo del brano, artista, album, avanzamento e **copertina (cover art)** letti localmente da macOS (`MediaRemote` / `nowplaying`), senza inviare richieste a server esterni non autorizzati.
- **Controlli di riproduzione e audio**: pulsanti Play/Pausa, Avanti, Indietro, regolazione del volume di sistema del Mac e Mute/Unmute.

### 5. Timer Pomodoro
- **Cicli di lavoro e pausa**: timer Pomodoro con gestione delle sessioni di concentrazione, **Pausa** e **Stop/Reset**, sincronizzato e controllabile con un tocco dalla plancia.

### 6. Process Manager con Conferma di Terminazione
- **Monitoraggio processi su macOS**: indicatore della **CPU totale**, elenco dei processi più impattanti ordinati per uso CPU o memoria RAM.
- **Terminazione sicura**: pulsante **Termina** per chiudere un processo selezionato, **obbligatoriamente protetto da conferma sul telefono verificata lato server tramite challenge monouso** (legata a ID azione/PID e dispositivo, con TTL breve e consumata al primo uso) prima dell'esecuzione della terminazione sull'agent desktop.

### 7. Meteo Opzionale con Interruttore Esplicito e Proxy via Agent Desktop
- **Funzionalità opzionale con accesso a internet controllato**: il widget Meteo (e la riga meteo sull'orologio / AOD) deve essere governato da un **interruttore esplicito nelle impostazioni dell'agent desktop** (possibilità di spegnerlo completamente in qualsiasi momento).
- **Richieste mediate dall'Agent Desktop**: quando il meteo è abilitato dall'utente, le richieste verso il servizio meteo (`api.open-meteo.com`) devono partire dall'**agent desktop** sul Mac (tramite il proxy locale dell'agent) anziché direttamente dalla WebView del telefono, così che il telefono possa operare anche senza accesso diretto a internet.

### 8. Schermata Licenze nell'App Android e Inclusione `LICENSE` / `NOTICE` nelle Build Distribuite
- Inclusione di `LICENSE` e `NOTICE` (con `Copyright (c) Ersin KOÇ` e `Copyright (c) 2026 Mario Alberto D'Arrigo`) insieme a `THIRD-PARTY-NOTICES.txt` nel bundle macOS (`PhoneBox.app/Contents/Resources/`), negli archivi/installer desktop e negli asset dell'APK Android.
- Realizzazione di una **schermata Licenze** consultabile direttamente dall'interfaccia dell'app Android e dalla pagina impostazioni dell'agent desktop.

---

## Backlog per le Release Successive (Post-MVP)

Le seguenti funzionalità verranno affrontate esclusivamente dopo il completamento e il consolidamento dell'MVP:

### 1. Modulo Cursor (Cloud Agents API Ufficiale — Pianificato nel Backlog)
- **Stato attuale nell'MVP**: funzionalità **pianificata nel backlog post-MVP**. Finché il modulo non viene implementato, l'interruttore `cursor.cloudAgentsEnabled` è rimosso da `settings.html`, da `AgentConfig`, da `config.default*.json` e da `/api/config` (e tutte le classi di lettura locale `~/.cursor` / `CursorHook` sono state rimosse fisicamente dal codice).
- **Decisione sugli interruttori quando sarà implementato**: quando il modulo **Cursor Cloud Agents** verrà implementato nel backlog, il relativo interruttore sarà **acceso (`ON` / `true`) di default (decisione di Mario) e disattivabile dalle impostazioni**.
- **Implementazione futura e Politica Internet**: sarà basata esclusivamente sulla **Cloud Agents API ufficiale di Cursor** (`https://api.cursor.com`), con la chiave API salvata nel **Keychain di macOS** dell'agent desktop (mai trasmessa al telefono né salvata in chiaro).

### 2. Modulo Grok Bot (Pianificato nel Backlog)
- **Stato attuale nell'MVP**: funzionalità **pianificata nel backlog post-MVP**. Finché il modulo non viene implementato, l'interruttore `grokBot.enabled` è rimosso da `settings.html`, da `AgentConfig`, da `config.default*.json` e da `/api/config` (e tutte le classi `GrokQuota` / `SessionMonitor.Grok` sono state rimosse fisicamente dal codice).
- **Decisione sugli interruttori quando sarà implementato**: quando il modulo **Grok Bot** verrà implementato nel backlog, il relativo interruttore sarà **acceso (`ON` / `true`) di default (decisione di Mario) e disattivabile dalle impostazioni**.
- Quando sarà implementata nel backlog, l'integrazione per **Grok Bot** sarà limitata esclusivamente a:
  - **Lancio di routine tramite webhook** configurati sull'agent desktop.
  - **Apertura rapida dell'app Grok Bot** sul Mac.
- **Implementazione futura e Politica Internet**: rappresenterà un'eccezione Internet ammessa per il lancio delle routine via webhook, **acceso (`ON`) di default quando sarà implementato ma sempre disattivabile dalle impostazioni**. Nessuna lettura di file di autenticazione privati (`~/.grok/auth.json`) o transcript interni sul disco.

### 3. Tasti Macro Stile Stream Deck
- Pagine e griglie di tasti programmabili con scorciatoie da tastiera multi-tasto (`Cmd+Shift+...`), sequenze di azioni e cambio pagina automatico in base all'applicazione in primo piano su macOS.

### 4. Controlli Call (Teams / Zoom)
- Pulsanti rapidi per **Mute/Unmute microfono** e **Attiva/Disattiva webcam** durante le call su macOS, affiancati da una **spia "In riunione"** sulla plancia quando microfono o videocamera del Mac sono attivi.

### 5. Notifiche del Mac sul Telefono
- Inoltro locale e filtrato delle notifiche delle applicazioni macOS selezionate verso il pannello Android (solo in memoria, disattivabile con un interruttore).

### 6. Stato GitHub (PR e CI)
- Widget opzionale (disattivato di default e governato da interruttore esplicito) per controllare lo stato delle Pull Request e dei workflow di Continuous Integration tramite l'agent desktop.

### 7. Appunti Condivisi Mac-Telefono
- Sincronizzazione bidirezionale controllata degli appunti di testo tra macOS (`NSPasteboard`) e il telefono Android sul canale locale cifrato USB/Wi-Fi.

### 8. Modalità Focus Legata al Pomodoro
- Automazione che, all'avvio di una sessione di concentrazione del Pomodoro, riduce le distrazioni sulla plancia e silenzia le notifiche non essenziali.

### 9. Wake-on-LAN
- Invio di pacchetti Wake-on-LAN sulla rete locale per risvegliare computer remoti e integrazione con i comandi di alimentazione protetti da conferma.

### 10. Rifiniture Sicurezza, Lease, Rate-Limit, Audit e UI Azioni Confermate (`m2`, `m4`, `m8`, `n4`)
- **`m2` — Rate-limiting per dispositivo sull'emissione dei `lease` di armamento**: limitazione granulare per-device / per-IP della frequenza di richieste `?arm=true` / `op=arm` in `ActionConfirmations` (oltre al cap globale di 128 lease pendenti) per evitare che un singolo client possa saturare o far ruotare i lease pendenti di altri dispositivi associati.
- **`m4` — Finestra minima di tenuta/conferma e binding esteso del `lease`**: introduzione opzionale di una soglia minima di tempo tra `arm` e `consume` (analoga a `PowerConfirmations`) e binding crittografico al digest della sessione/connessione TLS oltre a `target` e `device`.
- **`m8` — Consultazione e diagnostica dell'audit log `security-rejections.jsonl` nella UI desktop**: pannello di sola lettura nelle Impostazioni desktop (`http://127.0.0.1:8765`) per ispezionare, filtrare ed esportare gli ultimi eventi registrati in `security-rejections.jsonl` e i file ruotati `.1`..`.3`.
- **`n4` — Gestione granulare nella UI degli eseguibili fidati e countdown visivo del `lease`**: indicatore visivo del conto alla rovescia del TTL del `lease` (30 s) sui tasti/task armati nel pannello touch e possibilità di approvare nella configurazione locale del Mac una lista ristretta di eseguibili/app desktop firmati esenti da conferma ripetuta.

### 11. Opzione Esplicita per Considerare Tailscale (`100.64.0.0/10`) come Rete Locale
- Nella configurazione attuale di `NetworkGuard`, l'intervallo CGNAT RFC 6598 (`100.64.0.0/10`, utilizzato anche da Tailscale ma condiviso dagli ISP) **non** è trattato come rete locale LAN.
- Nel backlog post-MVP verrà introdotta un'opzione esplicita nelle impostazioni (**"Considera Tailscale (`100.64.0.0/10`) come locale"**), **spenta (`OFF`) di default**, attivabile dall'utente qualora utilizzi Tailscale tra i propri dispositivi.

### 12. Rifinitura Accessibilità e Configurazione UX/UI
- **Controlli sotto `48 px` ereditati dall'upstream (`.deck-button`, `.deck-slider`)**: adeguamento mirato delle dimensioni di tocco (`>= 48×48 px`) dei controlli del Control Deck (`.deck-button`, `.deck-slider`) in un intervento dedicato che riprogetti il layout interno delle card `control-deck` compatte senza comprimere le tracce o le liste adiacenti.
- **Preset `old-phone` come sola configurazione**: rifattorizzazione del preset `old-phone` affinché sia espresso interamente come oggetto di configurazione dichiarativo nei dati di preset (senza logica imperativa dedicata sparsa tra `appearance.js` e `settings.html`).
- **`N4` — Area di tocco reale dei pulsanti `.pb` adiacenti sotto `48 px` quando i box visibili sono ravvicinati**: quando più pulsanti `.pb` sono affiancati o impilati con gap ridotto (`3–8 px`) e i box visibili restano alla dimensione upstream (`30–46 px`), le estensioni `::after` adiacenti si sovrappongono sul confine condiviso; da riprogettare a livello di layout dei singoli widget nel backlog per garantire `>= 48 px` di separazione tra centri senza sacrificare il quadrante.
- **`N5` — Dimensione visibile ridotta di `.mini-btn` nei contenitori compatti**: nei contenitori stretti (`<= 150 px`) `.mini-btn` riduce il padding orizzontale (`2px 5px`) per non uscire dalla card con scala font al `130%`, pur mantenendo l'area di tocco effettiva `>= 48×48 px` tramite pseudo-elemento `::after`; da rivalutare con un layout header su due righe o menu contestuale nel backlog.
- **`N6` — Valutazione futura dell'innalzamento dei chip preset del timer (`.chip-btn`) a `>= 48×48 px`**: i chip preset del widget `timer` (`1m`, `3m`, `5m`, `10m`, `15m`, `30m`) sono scorciatoie secondarie e non controlli primari ai sensi di `AC-A11Y-3`, mantenuti al requisito `N3` (`>= 35×22 px` con `42/42` punti di hit-test propri); valutare nel backlog un selettore o layout alternativo che consenta `>= 48×48 px` anche per i preset.
