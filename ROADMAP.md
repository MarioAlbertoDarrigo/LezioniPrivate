# Roadmap del Progetto PhoneBox (Fork Personalizzato)

Questo documento definisce la roadmap di evoluzione e personalizzazione del fork di **PhoneBox** (basato su [`ersinkoc/phonebox`](https://github.com/ersinkoc/phonebox) `v0.11.2`, licenza MIT), articolata tra gli obiettivi dell'**MVP** e il **Backlog per le release successive**.

Per l'analisi dettagliata di ciò che è già presente nel codice upstream `v0.11.2`, di ciò che va adattato e per l'audit di sicurezza sulle letture di credenziali/file locali, consulta [`docs/ANALISI_FORK.md`](docs/ANALISI_FORK.md).

---

## Decisioni Architetturali e di Prodotto

1. **PC di riferimento: macOS**:
   - L'ambiente primario di sviluppo, compilazione, test e utilizzo quotidiano dell'agent desktop (`.NET 10`) è **macOS** (`osx-arm64` Apple Silicon e `osx-x64` Intel).
   - Il supporto a Windows e Linux ereditato da upstream viene mantenuto nel codice e nella CI, ma tutte le scelte UX, le azioni rapide predefinite e le verifiche manuali danno priorità a **macOS**.
2. **Telefono di test: Emulatore Android e supporto Android 5.0+ (API 21)**:
   - Lo sviluppo e la verifica funzionale dell'app Android (`Kotlin + WebView`, `minSdk = 21`) avvengono primariamente tramite **Emulatore Android** su macOS, garantendo al contempo la compatibilità per il sideload dell'APK su smartphone reali **Android 5.0+ (API 21)** con **tema scuro a card**.
3. **Connessione duale: USB (`adb reverse`) e Wi-Fi locale (LAN)**:
   - L'MVP supporta e documenta sia il collegamento via **USB (`adb reverse`)** sia il collegamento via **Wi-Fi locale (LAN)**, includendo esplicitamente gli scenari su **Emulatore Android** (`adb reverse` e connessione di rete verso l'host macOS tramite `10.0.2.2` o IP LAN con pairing tramite link incollato senza fotocamera).
4. **Regola Internet / Offline**:
   - **Tutto l'MVP deve funzionare completamente offline**.
   - L'accesso a internet è ammesso **esclusivamente per funzioni opzionali che l'utente può spegnere con un interruttore chiaro** (es. il meteo) e, ove possibile, tali richieste devono partire dall'**agent desktop** anziché direttamente dal telefono.
   - Tutte le integrazioni upstream verso assistenti di coding non utilizzati vengono **disattivate e nascoste** in modo pulito e compatibile con la struttura upstream (gli unici strumenti AI di interesse futuro nel backlog sono **Cursor** e **Grok Bot**).
5. **Identità e Licenza**:
   - Il nome e l'icona restano **PhoneBox** per il momento.
   - Pieno rispetto della licenza MIT originale (`LICENSE` con `Copyright (c) 2026 Ersin KOÇ` e `NOTICE` con `Copyright (c) Ersin KOÇ` e `Copyright (c) 2026 Mario Alberto D'Arrigo`), inclusa la visibilità delle licenze nelle build distribuite (APK e bundle/installer desktop).

---

## Obiettivi MVP

Le seguenti funzionalità costituiscono il perimetro dell'MVP e verranno rifinite/adattate in Pull Request incrementali e separate a partire dalla base upstream importata:

### 1. Dashboard Iniziale, Pagine/Widget Configurabili e Pairing Sicuro Offline (USB e Wi-Fi LAN)
- **Dashboard iniziale**: visualizzazione immediata di orologio, data, riepilogo stato sistema e media in riproduzione con tema scuro a card su griglia 12×6.
- **Pagine e widget configurabili**: gestione completa delle pagine e dei widget tramite l'editor locale dell'agent desktop (`http://127.0.0.1:8765`), con disattivazione/occultamento dei widget e dei servizi in background non pertinenti o che effettuano chiamate esterne non richieste.
- **Pairing sicuro 100% offline (USB e Wi-Fi locale)**:
  - Connessione immediata via `adb reverse` (cavo USB o emulatore Android) con chiave dedicata e certificato TLS con pinning SHA-256.
  - Pairing Wi-Fi locale (e rete emulatore `10.0.2.2` / IP LAN del Mac) tramite QR code o link di pairing incollabile (*Paste a pairing link*), eliminando qualsiasi dipendenza da pagine web esterne (`ersinkoc.github.io`) per l'apertura o la decodifica del codice di associazione.

### 2. Grafici Live CPU, GPU, RAM e Rete
- **Telemetria in tempo reale su macOS**: raccolta accurata delle metriche di sistema (carico e temperatura CPU/GPU su Apple Silicon e Intel tramite SMC/IOKit, utilizzo memoria RAM e traffico di rete download/upload).
- **Anelli temperatura/uso e storico**: visualizzazione tramite indicatori ad anello (*Gauge* / *Ring*) per uso e temperatura e grafici storici scorrevoli nelle card del pannello.

### 3. Griglia Azioni Rapide Configurabile (Default macOS + Comandi da Terminale Personalizzati)
- **Azioni rapide predefinite su macOS**:
  1. **Terminale** (apertura `Terminal.app` o terminale configurato)
  2. **Editor** (apertura di Cursor / editor di codice)
  3. **Browser** (apertura del browser predefinito)
  4. **Finder** (apertura di una finestra del Finder)
  5. **Musica** (apertura dell'app Musica / player predefinito)
  6. **Chat** (apertura dell'app di messaggistica configurata)
  7. **Screenshot** (acquisizione screenshot su macOS)
  8. **Blocco schermo** (blocco immediato della sessione macOS)
  9. **Sospendi il Mac** (*Sleep* — **protetto da conferma sul telefono**)
  10. **Riavvia il Mac** (*Restart* — **protetto da conferma sul telefono**)
  11. **Spegni il Mac** (*Shut Down* — **protetto da conferma sul telefono**)
- **Comandi da terminale personalizzati**:
  - Possibilità di aggiungere azioni rapide che eseguono comandi da terminale personalizzati.
  - **Vincolo di sicurezza**: i comandi sono **definiti e salvati esclusivamente sul Mac** nelle impostazioni dell'agent desktop (il telefono invia solo l'ID dell'azione, mai stringhe di comando) e sono **sempre protetti da un dialogo di conferma esplicita sul telefono** prima dell'esecuzione.

### 4. Controlli Media (Now Playing e Volume)
- **Card Now Playing**: titolo del brano, artista, album, avanzamento e **copertina (cover art)** letti localmente da macOS (`MediaRemote` / `nowplaying`), senza inviare richieste a server esterni non autorizzati.
- **Controlli di riproduzione e audio**: pulsanti Play/Pausa, Avanti, Indietro, regolazione del volume di sistema del Mac e Mute/Unmute.

### 5. Timer Pomodoro
- **Cicli di lavoro e pausa**: timer Pomodoro con gestione delle sessioni di concentrazione, **Pausa** e **Stop/Reset**, sincronizzato e controllabile con un tocco dalla plancia.

### 6. Process Manager con Conferma di Terminazione
- **Monitoraggio processi su macOS**: indicatore della **CPU totale**, elenco dei processi più impattanti ordinati per uso CPU o memoria RAM.
- **Terminazione sicura**: pulsante **Termina** per chiudere un processo selezionato, **obbligatoriamente protetto da conferma sul telefono** prima dell'invio del comando all'agent desktop.

### 7. Schermata Licenze nell'App Android e nell'Installer/Bundle Desktop
- Inclusione di `LICENSE`, `NOTICE` (con `Copyright (c) Ersin KOÇ` e `Copyright (c) 2026 Mario Alberto D'Arrigo`) e `THIRD-PARTY-NOTICES.txt` nel bundle macOS (`PhoneBox.app/Contents/Resources/`), negli archivi/installer desktop e negli asset dell'APK Android.
- Realizzazione di una **schermata Licenze** consultabile direttamente dall'interfaccia dell'app Android e dalla pagina impostazioni dell'agent desktop.

---

## Backlog per le Release Successive (Post-MVP)

Le seguenti funzionalità verranno affrontate esclusivamente dopo il completamento e il consolidamento dell'MVP:

### 1. Modulo Cursor (Cloud Agents API Ufficiale)
- Integrazione dedicata per monitorare lo stato e controllare i **Cloud Agent di Cursor** (avanzamento dei task, notifiche a fine lavoro, interazione rapida).
- **Implementazione sicura**: basata esclusivamente sulla **Cloud Agents API ufficiale di Cursor**, con la chiave API salvata nel **Keychain di macOS** dell'agent desktop (mai trasmessa al telefono né salvata in chiaro) e attivabile tramite interruttore esplicito (eccezione controllata alla regola offline).

### 2. Modulo Grok Bot
- Integrazione leggera e mirata per **Grok Bot**, limitata esclusivamente a:
  - **Lancio di routine tramite webhook** configurati sull'agent desktop.
  - **Apertura rapida dell'applicazione** sul Mac.
- Nessuna lettura di file di autenticazione privati o transcript interni sul disco.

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
