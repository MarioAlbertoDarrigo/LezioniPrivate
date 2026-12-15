# Specifica di Sicurezza, Audit Log, Politica di Rete e Licenze del Fork (`docs/SICUREZZA.md`)

This document descrive le garanzie di sicurezza, il meccanismo di conferma tramite challenge monouso emessa dal server (`ActionConfirmations` + `IUserCommandGate`, `PHO-3` / PR #3), il formato del registro degli eventi di rifiuto (`security-rejections.jsonl`), la politica **Offline-First** (zero query DNS e zero connessioni esterne a interruttore spento, `PHO-9` / PR #4), la rimozione/disattivazione permanente degli assistenti non-Cursor e delle letture di token locali, la tabella completa di tutte le integrazioni con credenziali o rete presenti nel progetto e la conformità alle licenze open source nel fork di **PhoneBox** (con riferimento primario a **macOS Apple Silicon `osx-arm64`** e **Android 5.0+ API 21 / Emulatore Android**).

---

## 1. Registro di Sicurezza (`security-rejections.jsonl` — Implementato in `PHO-3` / PR #3)

> **Nota sull'ordine di merge tra PR #3 e PR #4**: il file di log `~/Library/Application Support/PhoneBox/logs/security-rejections.jsonl` e `ActionConfirmations` sono introdotti dal modulo **Azioni rapide macOS, Terminale sicuro, Process Manager e Conferme Server-Side (PR #3)**, sopra cui la **PR #4** è ribasata e impilata.

Ogni tentativo non autorizzato o privo di conferma esplicita (es. esecuzione di azioni rapide sensibili come *Sospendi*, *Riavvia*, *Spegni il Mac*, esecuzione di comandi da terminale/script senza challenge valida, avvio di task del Control Deck senza challenge valida, invocazione di azioni inesistenti, tentativi di terminazione processo senza challenge o su processi protetti, valori malformati, trigger automatici non autorizzati o richieste prive di token valido) viene rifiutato dall'agent desktop e registrato in un file strutturato in formato **JSON Lines (`.jsonl`)**.

### 1.1 Percorso del File di Log
- **macOS (Piattaforma di riferimento)**:
  ```text
  ~/Library/Application Support/PhoneBox/logs/security-rejections.jsonl
  ```
- **Fallback multipiattaforma**:
  - **Linux**: `~/.local/share/PhoneBox/logs/security-rejections.jsonl` (o `$XDG_DATA_HOME/PhoneBox/logs/security-rejections.jsonl`)
  - **Windows**: `%LOCALAPPDATA%\PhoneBox\logs\security-rejections.jsonl`
- **Override per test o configurazione**: configurabile tramite `"securityLogPath"` in `config.json` o la variabile d'ambiente `PHONEBOX_SECURITY_LOG_PATH`.
- **Permessi del file**: su macOS e Linux la cartella `logs/` e il file `security-rejections.jsonl` (inclusi i file ruotati `.1`, `.2`, `.3`) vengono creati con permessi ristretti al solo utente proprietario (`0600` per i file, `0700` per la directory `logs/`).

### 1.2 Schema Obbligatorio di Ogni Riga JSON (`.jsonl`)
Ogni evento registrato occupa esattamente **una singola riga** valida JSON terminata da `\n` e contiene obbligatoriamente i seguenti 5 campi (oltre agli alias di compatibilità `targetId` e `clientIp`):

| Campo | Tipo | Obbligatorio | Descrizione ed Esempi |
|---|---|---|---|
| `timestamp` | `string` | Sì | Data e ora dell'evento in formato **ISO-8601 UTC** (es. `"2026-12-13T20:31:00.000Z"`). |
| `eventType` | `string` | Sì | Categoria dell'evento di sicurezza rifiutato (`"quick_action_rejected"`, `"custom_command_rejected"`, `"process_kill_rejected"`, `"unauthorized_request"`). |
| `actionId` | `string` | Sì | Identificativo dell'azione rapida, del comando/task, della rotta o del `PID` del processo bersaglio (es. `"shutdown"`, `"clean-cache"`, `"pid:9310"`, `"/api/state"`). |
| `reason` | `string` | Sì | Codice normalizzato che motiva il rifiuto (`"missing_confirmation"`, `"invalid_or_expired_confirmation"`, `"unknown_action"`, `"unauthorized_custom_command"`, `"protected_process"`, `"kill_disabled"`, `"invalid_value"`, `"invalid_action_id"`, `"automated_trigger_blocked"`, `"missing_or_invalid_token"`). |
| `device` | `string` | Sì | Identificativo del dispositivo chiamante e/o indirizzo IP di provenienza (es. `"emulator-5554"`, `"10.0.2.2"`, `"192.168.1.25"`). |

#### Esempio di righe in `security-rejections.jsonl`:
```json
{"timestamp":"2026-12-13T20:31:00.120Z","eventType":"quick_action_rejected","actionId":"shutdown","reason":"missing_confirmation","device":"emulator-5554","targetId":"shutdown","clientIp":"10.0.2.2"}
{"timestamp":"2026-12-13T20:31:05.450Z","eventType":"custom_command_rejected","actionId":"cmd_cleanup","reason":"invalid_or_expired_confirmation","device":"pixel-5","targetId":"cmd_cleanup","clientIp":"192.168.1.42"}
{"timestamp":"2026-12-13T20:31:12.890Z","eventType":"process_kill_rejected","actionId":"pid:1","reason":"protected_process","device":"emulator-5554","targetId":"pid:1","clientIp":"10.0.2.2"}
{"timestamp":"2026-12-13T20:31:18.005Z","eventType":"unauthorized_request","actionId":"/api/run/terminal","reason":"missing_or_invalid_token","device":"192.168.1.99","targetId":"/api/run/terminal","clientIp":"192.168.1.99"}
```

### 1.3 Rotazione Automatica per Dimensione
Per evitare la crescita indefinita del file su disco:
- **Soglia di rotazione**: **5 MB** (`5 * 1024 * 1024` byte).
- **File storici conservati**: fino a **3 file** ruotati (`security-rejections.jsonl.1`, `security-rejections.jsonl.2`, `security-rejections.jsonl.3`).

### 1.4 Divieto Tassativo di Segreti nel Log
- Nel file `security-rejections.jsonl` (così come in `agent.log`) è **tassativamente vietato** scrivere:
  - Token di sessione o chiavi di pairing (`lan.token`, chiavi USB, codici di pairing).
  - Contenuto dell'header HTTP `Authorization`, cookie (`__Host-phonebox-browser`) o token webhook.
  - Chiavi API dal Keychain macOS o qualsiasi altra credenziale.

### 1.5 Protezione da Log/JSON Injection, Escaping e Troncamento UTF-16 Safe
- **Serializzazione strutturata**: ogni riga viene generata esclusivamente tramite `System.Text.Json.JsonSerializer` su un record tipizzato, mai tramite concatenazione manuale di stringhe.
- **Escaping rigoroso**: qualsiasi carattere di ritorno a capo (`\n`, `\r`), tabulazione (`\t`), virgoletta (`"`), backslash (`\`), carattere di controllo Unicode (`U+0000`–`U+001F`, `U+007F`–`U+009F`) o separatore di riga (`U+2028`, `U+2029`) presente in `actionId` o `device` viene neutralizzato/sottoposto a escaping JSON standard, garantendo che **un payload malevolo non possa mai iniettare una seconda riga JSON falsa** né corrompere il formato `.jsonl`.
- **Troncamento UTF-16 safe a 128 caratteri**: i campi di input non fidati (`actionId`, `device`) vengono troncati a una lunghezza massima di **128 `char`** avendo cura di non spezzare mai a metà una coppia surrogata UTF-16 (se il carattere in posizione 127 è un high surrogate `char.IsHighSurrogate`, il taglio avviene a 127 caratteri).

---

## 2. Conferma Server-Side tramite Challenge Monouso e Blocco Trigger Automatici

### 2.1 Azioni soggette a conferma obbligatoria (`RequiresConfirmation`)
Richiedono **sempre conferma esplicita con challenge monouso emessa dal server**:
1. **Azioni distruttive di sistema**: `sleep` (*Sospendi*, `builtin:sleep`), `restart` (*Riavvia*, `builtin:restart`), `shutdown` (*Spegni il Mac*, `builtin:shutdown`) — classificate nel log con `eventType: "quick_action_rejected"`.
2. **Qualsiasi comando da terminale/shell o script/eseguibile esterno con argomenti**: **ogni comando da terminale o eseguibile con argomenti chiede sempre conferma (tocco per armare, poi conferma entro 30 s)** — qualsiasi scorciatoia, widget comando o task del Control Deck che non sia un'azione builtin non distruttiva sicura o l'apertura di un'app senza argomenti (`open -a <App>`, `Files`, `VS Code`, `Browser`, `Spotify`, `Calculator`, `Terminal` apertura app, `Grok Bot`, `screenshot`, `lock`) è classificato nel log con `eventType: "custom_command_rejected"`.
3. **Terminazione dei processi (`Termina` / `POST /api/procs/kill` e `POST /api/kill/{pid}`)**: sia per singolo PID (`?pid=<N>`) sia per nome (`?name=<nome>`) — classificata nel log con `eventType: "process_kill_rejected"`.

### 2.2 Flusso Challenge/Lease Monouso (Non Aggirabile dal Client)
- **Nessun flag statico lato client è accettato**: inviare `?confirmed=true`, `?confirm=true`, `X-PhoneBox-Confirmed: true` o `op=confirm` senza una challenge/lease monouso valida viene **sempre rifiutato** (`reason: "missing_confirmation"` quando non viene presentato alcun `lease`, oppure `reason: "invalid_or_expired_confirmation"` quando viene presentato un `lease` scaduto, già consumato, emesso per un altro `actionId`/`pid` o per un altro `device`).
- **Fase 1 — Armamento (`arm=true` / `op=arm` o risposta `428` con challenge)**:
  - Al primo tocco dell'utente sulla plancia del telefono, il client richiede al server una challenge/lease monouso (`POST /api/run/{id}?arm=true`, `POST /api/procs/kill?pid={pid}&arm=true`, oppure `POST /api/controls/command/action?id={id}&op=arm`).
  - Se il bersaglio è un processo protetto (`pid <= 4`, processo dell'agent o processo di sistema protetto), il server **non emette alcun lease** e rifiuta subito con **HTTP 403 Forbidden** (`eventType: "process_kill_rejected"`, `reason: "protected_process"`).
  - Altrimenti il server **non esegue l'azione** ed emette un token `lease` crittograficamente casuale (`ActionConfirmations`) con **TTL di 30 secondi**, vincolato all'identificativo esatto del bersaglio (`shortcut:<id>` incluso stato `hold`, `task:<id>`, `widget:<page>/<widget>`, `kill:pid:<pid>`, `kill:proc:<name>`) e al dispositivo chiamante (`X-PhoneBox-Device` / IP).
- **Fase 2 — Conferma e Consumo Monouso (`lease=<token>`)**:
  - Al secondo tocco dell'utente entro la finestra di armamento, il client invia `POST /api/run/{id}?lease=<token>` (o `POST /api/procs/kill?...&lease=<token>`, o `POST /api/controls/command/action?id={id}&op=confirm&lease=<token>`).
  - Il server verifica e **consuma atomicamente** il `lease`: se manca (`missing_confirmation`) o se è invalido/scaduto/riutilizzato/di altro target o device (`invalid_or_expired_confirmation`), il server **rifiuta** e registra il rifiuto in `security-rejections.jsonl`.

### 2.3 Blocco delle Azioni Distruttive da Trigger Automatici e Comportamento dei Profili
- I trigger automatici senza presenza umana (**Regole `RuleEngine`**, **`ChargeGuard`** e avvii automatici di task privi di lease) **non possono mai eseguire** azioni con `RequiresConfirmation` e vengono bloccati lato server registrando `reason: "automated_trigger_blocked"` in `security-rejections.jsonl`.
- Quando l'utente attiva un **Profilo del Control Deck (`ControlDeck.Profile`)** che contiene tra le sue voci un'azione o scorciatoia con `RequiresConfirmation`, il profilo applica regolarmente tutte le impostazioni audio e le voci non distruttive senza fallire, saltando l'auto-esecuzione delle voci soggette a conferma (che richiederanno conferma `arm`/`lease` solo quando premute direttamente dall'utente).

### 2.4 Azioni Rapide Predefinite su macOS: Blocco Schermo, Screenshot e Browser
- **Blocco schermo (`builtin:lock` su macOS)**:
  - Blocca immediatamente la sessione utente macOS invocando `SACLockScreenImmediate()` (`/System/Library/PrivateFrameworks/login.framework`), `/System/Library/CoreServices/Menu Extras/User.menu/Contents/Resources/CGSession -suspend` o l'evento di sistema `Ctrl+Cmd+Q` (`osascript -e 'tell application "System Events" to keystroke "q" using {control down, command down}'`) seguito da `pmset displaysleepnow`, così che la sessione risulti realmente bloccata subito indipendentemente dal ritardo configurato nelle impostazioni del salvaschermo.
- **Screenshot (`builtin:screenshot` su macOS)**:
  - Cattura l'**intera schermata in modo non interattivo**, salvando il file `.png` con nome timestampato (`Screenshot YYYY-MM-DD at HH.mm.ss.png`) nella cartella screenshot predefinita di macOS (`defaults read com.apple.screencapture location`, con fallback a `~/Desktop` se non configurata o inesistente) e copiando contestualmente l'immagine negli appunti di sistema.
- **Browser (`builtin:browser` su macOS)**:
  - Apre il **browser predefinito di macOS** rilevando il bundle handler predefinito per `https` tramite LaunchServices (`open -b <bundleId>`) senza cablare Safari e senza contattare URL esterni.

---

## 2b. Politica di Rete (Offline-First) ed Eccezioni Ammesse

Il principio cardine del fork è **Offline-First**:
- **Tutto l'MVP funziona al 100% offline sulla connessione locale (USB `adb reverse` o Wi-Fi LAN)**.
- **Per ogni funzionalità dotata di interruttore (toggle), quando l'interruttore è spento si verificano ZERO query DNS e ZERO connessioni di rete verso l'esterno**, e lo stato dell'interruttore è **persistito su disco** in `config.json` mantenendo l'effetto anche dopo il riavvio dell'agent desktop e dell'app Android.

### 2.1 Tabella delle Eccezioni Internet Ammesse (Meteo MVP e Moduli Pianificati nel Backlog)

| Modulo | Fase e Stato Attuale | Domini ed Endpoint Esatti | Dati Inviati | Archiviazione Credenziali / File Locali | Nome Toggle (`config.json`) | Stato di Default | Comportamento a Toggle Spento |
|---|---|---|---|---|---|---|---|
| **1. Modulo Meteo** | **MVP — Implementato** (`WidgetFeedProxy.cs`, `main.js`, `widgets/sky.js`) | - `https://api.open-meteo.com/v1/forecast`<br>- `https://air-quality-api.open-meteo.com/v1/air-quality`<br>- `https://geocoding-api.open-meteo.com/v1/search` *(solo ricerca città nelle impostazioni)* | Esclusivamente `latitude`, `longitude`, parametri unità (`celsius`/`fahrenheit`) e nome località cercato.<br>Tutte le richieste partono dall'**agent desktop** tramite `/api/proxy` (`main.js` e `widgets/sky.js` non effettuano più chiamate dirette dal telefono). | Solo coordinate e nome città in `config.json`. Nessuna credenziale. | `enableOptionalInternetFeatures` **AND** `weather.enabled` | **`false` (Spenti di default)** | **Zero query DNS e zero connessioni HTTP/HTTPS** verso `*.open-meteo.com` quando `enableOptionalInternetFeatures == false` oppure `weather.enabled == false` (`WidgetFeedProxy.FetchAsync` restituisce `403 Forbidden` prima di qualsiasi risoluzione DNS o socket), persistito su disco dopo il riavvio. |
| **2. Modulo Cursor (Cloud Agents API)** | **Backlog (Post-MVP) — Pianificato**<br>*(Finché il modulo non viene implementato, il toggle `cursor.cloudAgentsEnabled` è rimosso da `settings.html`, `AgentConfig`, `config.default*.json` e `/api/config`)* | Quando sarà implementato nel backlog, contatterà esclusivamente:<br>- `https://api.cursor.com` *(Cloud Agents API ufficiale)* | Quando sarà implementato nel backlog, invierà esclusivamente le richieste REST autenticate verso la Cloud Agents API ufficiale per leggere lo stato dei Cloud Agent dell'utente e inviare azioni esplicite. | Quando sarà implementato nel backlog, la chiave API sarà salvata **esclusivamente nel Keychain di macOS** dell'agent desktop.<br>**Divieto assoluto (e codice fisicamente rimosso)** di leggere `~/.cursor/projects/*/agent-transcripts`, `state.vscdb` o `~/.cursor/hooks.json`. | Quando implementato: `cursor.cloudAgentsEnabled` | **Quando implementato: `true` (`ON` di default per decisione di Mario, disattivabile dalle impostazioni)** | Quando spento (`false`), il futuro modulo effettuerà **zero query DNS e zero connessioni** verso `api.cursor.com` e **nessun accesso al Keychain**, con stato persistito in `config.json`. |
| **3. Modulo Grok Bot** | **Backlog (Post-MVP) — Pianificato**<br>*(Finché il modulo non viene implementato, il toggle `grokBot.enabled` è rimosso da `settings.html`, `AgentConfig`, `config.default*.json` e `/api/config`)* | Quando sarà implementato nel backlog, contatterà esclusivamente:<br>- L'**URL webhook configurato dall'utente** per il lancio di routine (+ apertura locale di `Grok Bot.app` sul Mac).<br>- **Nessuna connessione** a `cli-chat-proxy.grok.com`, `auth.x.ai` o `accounts.x.ai`. | Quando sarà implementato nel backlog, invierà esclusivamente il payload di trigger verso il webhook configurato dall'utente quando viene premuto il pulsante di avvio routine. | **Divieto assoluto (e codice fisicamente rimosso)** di leggere `~/.grok/auth.json`, `~/.grok/sessions` o `~/.grok/active_sessions.json`. | Quando implementato: `grokBot.enabled` | **Quando implementato: `true` (`ON` di default per decisione di Mario, disattivabile dalle impostazioni)** | Quando spento (`false`), il futuro modulo effettuerà **zero query DNS e zero chiamate HTTP/HTTPS** verso il webhook configurato, con stato persistito in `config.json`. |

---

## 3. Rimozione Fisica Completa dal Codice di Claude/Codex e di Tutto ciò che Legge Token o File Privati Locali (`K1`)

Per decisione architetturale e di sicurezza del Product Owner (`K1`), tutti i moduli, le classi, i servizi in background, gli endpoint HTTP, le proprietà di configurazione e i widget relativi a Claude Code, Codex, Cursor locale, Grok CLI locale e agli altri assistenti di coding (OpenCode, Mistral Vibe, Cline, Pi, Gentle Shell, Antigravity, Hermes, zcode, MiniMax Code, Command Code, Copilot CLI, CodexBar, Ollama/Z.ai/MiniMax cloud quotas) sono stati **rimossi fisicamente dal codice sorgente** (non solo disattivati con `const false`):

1. **Classi e servizi C# rimossi fisicamente da `agent/PhoneBox.Agent/`**:
   - `ClaudeHook.cs`, `ClaudeTranscript.cs`, `AiActivity.cs`
   - `CodexHook.cs`, `CodexBar.cs`, `CodexQuota.cs`
   - `CursorHook.cs`
   - `GrokQuota.cs`
   - `QuotaMonitor*.cs` (8 file) e `SessionMonitor*.cs` (10 file)
   - `OpenCodeApprovals.cs`, `OpenCodeServices.cs`, `OpenCodeSessions.cs`
   - `VibeApprovals.cs`, `VibeQuota.cs`, `ClineQuota.cs`, `CommandCodeQuota.cs`, `MiniMaxQuota.cs`, `OllamaQuota.cs`, `ZaiQuota.cs`
   -, `PiHook.cs`, `CopilotHook.cs`, `HookPorts.cs`, `HermesOffice.cs`, `WslHomes.cs`, `WslHookInstalls.cs`.
2. **Proprietà rimosse da `AgentConfig`, `config.default*.json` e `/api/config`**:
   - Rimossi da `Config.cs` e `ToPublic()` tutti i campi e le classi `claude`, `codex`, `codexBar`, `cursor`, `grokBot`, `opencode`, `pi`, `gentleShell`, `antigravity`, `vibe`, `zcode`, `minimaxCode`, `commandCode`, `hermes`, `cline`, `ollama`, `zai`, `minimax`.
3. **Sezioni e opzioni rimosse da `settings.html` e widget rimossi dal catalogo/client**:
   - Rimossi da `settings.html` tutti i pannelli e i controlli per AI Quotas / CodexBar, Claude Code, Codex, Cursor hooks, OpenCode, Pi, Gentle Shell, Vibe, Cline, Command Code, Hermes.
   - Rimossi da `widgets.json`, `templates.json`, `widgets/basic.js`, `widgets/pc.js`, `widgets/hermes.js` e `main.js` i widget `quotas` (`AI quotas`), `codexbar` (`CodexBar`), `quotaring` (`Quota ring`), `sessions` (`AI sessions`) e `hermes-office`, e i template `ai`, `codexbar`, `work`, `hermes`.

---

## 4. Guardia di Rete Globale (`NetworkGuard.cs`), Anti-DNS-Rebinding e Tabella Completa delle Integrazioni (`K2` / `B-K2`)

Tutte le integrazioni di rete dell'agent desktop passano attraverso la factory centralizzata **`NetworkGuard`** (`agent/PhoneBox.Agent/NetworkGuard.cs` — `CreateHttpHandler`, `CreateHttpClient`, `ConnectSocketAsync`, `ResolveAddressesAsync`, `CanConnectAsync`):
- **Servizi solo-Internet e domini pubblici (`0` query DNS)**: quando **`enableOptionalInternetFeatures == false`** (default), qualsiasi chiamata verso servizi solo-Internet (`Feeds`, `GubaFeed`, `Spotify`, `Slack`, `Discord`, `Steam`, `Trello`, `Weather`, `Lyrics`, `Stocks`, `GameCovers`, `GitHub`, `UpdateService`) o verso domini pubblici è bloccata **prima di qualsiasi risoluzione DNS** (`0` query DNS e `0` connessioni).
- **Verifica rigorosa di TUTTI gli IP risolti e connessione diretta all'`IPAddress` verificato (Anti-DNS-Rebinding)**:
  - Per le integrazioni configurabili verso un server locale (`Home Assistant`, `MQTT`, `Jellyfin`, `Gitea`, `Bambu`, `Klipper`, `OctoPrint`, `Plex`, `Immich`, `Mail`, `Calendar`, `WebsiteMonitor`, `PingMonitor`, stream `Radio` locale), a Internet spento **la forma del nome (`.lan`, `.local`, `.home.arpa`, `.internal`, nome a etichetta singola) NON basta mai per autorizzare una connessione**:
    1. Il nome viene risolto tramite il resolver controllato di `NetworkGuard` (`ResolveAddressesAsync`).
    2. Deve essere restituito almeno un IP e **TUTTI gli IP risolti (`IPAddress[]`) devono appartenere strettamente agli intervalli privati/loopback/link-local/ULA**:
       - Loopback (`127.0.0.0/8`, `::1`);
       - RFC 1918 (`10.0.0.0/8`, `172.16.0.0/12`, `192.168.0.0/16`);
       - Link-local (`169.254.0.0/16`, `fe80::/10`) e IPv6 Unique Local (`fc00::/7`).
       Se anche **un solo IP** nella risposta DNS è pubblico o riservato/non-LAN, la connessione viene **bloccata prima di aprire qualsiasi socket**.
    3. Il socket TCP viene collegato **esclusivamente a `new IPEndPoint(verifiedIp, port)`** (`ConnectSocketAsync`), senza mai passare l'hostname a `Socket.ConnectAsync(host, port)` (impedendo una seconda risoluzione DNS soggetta a DNS rebinding, mentre TLS/SNI continua a verificare l'hostname sul canale già connesso all'IP privato).
- **Redirect HTTP disabilitati e rivalidati ad ogni hop**:
  - Tutti i `SocketsHttpHandler` creati da `NetworkGuard.CreateHttpHandler` impostano **`AllowAutoRedirect = false`**.
  - `WebsiteMonitor.CheckAsync` segue fino a `MaxRedirects` hop (`301`, `302`, `303`, `307`, `308`) manualmente, **rivalidando ogni singolo URL di destinazione tramite `NetworkGuard.ResolveAddressesAsync` prima di inviare la richiesta all'hop successivo**.
- **Blocco delle forme IP alternative/ambigue e di `100.64.0.0/10` (`m5`)**:
  - `NetworkGuard.TryParseCanonicalIp` rifiuta qualsiasi notazione numerica alternativa di IP: interi decimali (`2130706433`, `16843009`), ottali/zeri iniziali (`0177.0.0.1`, `012.0.0.1`), esadecimali (`0x7f.0.0.1`, `0x7f000001`), shorthand IPv4 a 2 o 3 parti (`127.1`, `192.168.1`).
  - `NetworkGuard.IsPrivateOrLanIp` estrae `MapToIPv4()` per gli indirizzi `IsIPv4MappedToIPv6` (bloccando `::ffff:8.8.8.8`, `::ffff:0.0.0.0`, `::ffff:100.64.0.1`) e blocca sempre `0.0.0.0/8`, `::`, `255.255.255.255`, multicast (`224.0.0.0/4`, `ff00::/8`), NAT64 (`64:ff9b::/96`), 6to4 (`2002::/16`), Teredo (`2001::/32`) e **`100.64.0.0/10` (CGNAT / Tailscale)**.
- **Separazione tra integrazioni interne (`NetworkGuard` / `ToolProcess`) e comandi definiti dall'utente (`IUserCommandGate` / `UserCommandGate` -> `UserCommandProcess`)**:
  - Le integrazioni interne e i flussi media (`NetworkGuard.StartGuardedMediaProcess` e `ToolProcess`) non ricevono mai comandi o URL arbitrari dalla configurazione o dal telefono e sono vincolati all'interruttore Internet (verificato anche con analisi data-flow Roslyn + IL in `B3`).
  - **Limite noto dell'analisi statica data-flow (`m9-3` / `m10-4`) e mitigazione a runtime**: lo scanner semantico statico Roslyn (`ContainsDisallowedMediaUrlViaSemanticDataFlow` in `ForkSecurityAndLicensesTests.cs`) traccia costanti (`const`), letterali, variabili locali (`ILocalSymbol`), campi/proprietà e assegnazioni intra-procedurali nell'albero sintattico; stringhe calcolate dinamicamente a runtime o passate attraverso catene inter-procedurali arbitrarie costituiscono un confine noto dell'analisi statica, che è **integralmente mitigato e bloccato a runtime** da `NetworkGuard.ValidateMediaProcessStartInfo` (invocato obbligatoriamente sia da `CreateGuardedMediaStartInfo` sia da `StartGuardedMediaProcess`, che ispeziona ogni singolo argomento del `ProcessStartInfo` prima di `Process.Start` e solleva `NotLocalException` su qualsiasi URL non-loopback o contenente credenziali).
  - I **comandi definiti dall'utente** (scorciatoie / `Shortcuts`, task del `ControlDeck`, `Workflow` e widget comandi / `CommandRunner`, avviati esclusivamente attraverso il classificatore e gate `IUserCommandGate` / `UserCommandGate` -> `UserCommandProcess.cs`) sono definiti sul PC dall'utente, **non vengono mai eseguiti su `GET` né su una singola richiesta non confermata** (restituendo `HTTP 428 Precondition Required` con challenge monouso `ActionConfirmations` legata ad `actionId` e all'identità del dispositivo della sessione di pairing autenticata, e registrando i rifiuti in `security-rejections.jsonl`) e **non sono filtrati per contenuto** (`curl`, `ssh` e URL sono consentiti una volta autorizzati col challenge monouso, fuori dall'interruttore Internet).

| # | Integrazione / Modulo | File Principali | Domini / Endpoint Contattati | Credenziali / Token Coinvolti | Stato di Default e Condizione di Blocco (`NetworkGuard`) |
|---|---|---|---|---|---|
| 1 | **Meteo (Open-Meteo)** | `WidgetFeedProxy.cs`, `main.js`, `widgets/sky.js` | `api.open-meteo.com`, `air-quality-api.open-meteo.com`, `geocoding-api.open-meteo.com` | Nessuna credenziale (solo lat/lon e città in `config.json`). | **Spento di default** (`enableOptionalInternetFeatures = false`, `weather.enabled = false`). Bloccato con `403` e zero DNS/connessioni finché entrambi gli interruttori non sono attivi. |
| 2 | **Radio Internet (ricerca, loghi e riproduzione stream)** | `ControlDeck.RadioDirectory.cs`, `ControlDeck.RadioLogos.cs`, `ControlDeck.cs`, `Program.cs` | `*.api.radio-browser.info`, `opml.radiotime.com`, URL stream/icona radio | Nessuna credenziale. | **Spento/bloccato di default** (`enableOptionalInternetFeatures = false`). Con Internet spento sono bloccati sia la directory/loghi sia l'**avvio/riproduzione di stream radio remoti** (`ControlDeck.Act` / `StartRadio`), consentendo solo eventuali stream su host LAN privati. |
| 3 | **WidgetFeedProxy (Valute, Mercati, Crypto, Sport)** | `WidgetFeedProxy.cs`, `widgets/web.js` | `api.frankfurter.dev`, `www.cbr.ru`, `api.bcra.gob.ar`, `totoro.banrep.gov.co`, `financialmodelingprep.com`, `api.coingecko.com`, `site.api.espn.com`, `hacker-news.firebaseio.com` | Opzionale `fmpApiKey` per FMP (vuota di default). | **Spento/bloccato di default** (`enableOptionalInternetFeatures = false`). `WidgetFeedProxy.FetchAsync` restituisce `403` senza effettuare query DNS né connessioni. |
| 4 | **Testi Musicali Sincronizzati (LRCLIB)** | `LyricsService.cs`, `Program.cs` | `https://lrclib.net/api/get`, `https://lrclib.net/api/search` | Nessuna credenziale. | **Spento/bloccato di default** (`enableOptionalInternetFeatures = false` + opzione widget `lookup = false`). Zero chiamate di rete. |
| 5 | **Azioni / Borsa (`Stocks` e `Guba`)** | `Stocks.cs`, `GubaFeed.cs`, `Program.cs` | `qt.gtimg.cn`, `proxy.finance.qq.com`, `push2his.eastmoney.com`, `hq.sinajs.cn`, `guba.eastmoney.com`, `gbapi.eastmoney.com` | Nessuna credenziale (lista simboli `stocks: []` vuota di default). | **Spento/bloccato di default** (`enableOptionalInternetFeatures = false` e `stocks: []`). Zero chiamate di rete. |
| 6 | **Copertine Giochi (`GameCovers`)** | `GameCovers.cs`, `Program.cs` | `store.steampowered.com`, `shared.steamstatic.com`, `cdn.cloudflare.steamstatic.com` | Nessuna credenziale. | **Spento/bloccato di default** (`enableOptionalInternetFeatures = false` + opzione widget `storeCovers = false`). Zero chiamate di rete. |
| 7 | **GitHub PR/Notifiche e GitHub Stars** | `GitHubMonitor.cs`, `GitHubStars.cs` | `api.github.com` (tramite `gh` CLI o HTTPS) | Sessione `gh` CLI esterna (fallback `UpdateService.AllowGhTokenFallback = false` disattivato per sempre). | **Spento/bloccato di default** (`enableOptionalInternetFeatures = false` e nessun widget GitHub attivo). Zero esecuzioni di `gh` e zero chiamate a `api.github.com`. |
| 8 | **Controllo Aggiornamenti (`UpdateService`)** | `UpdateService.cs`, `Config.cs` | `api.github.com/repos/MarioAlbertoDarrigo/LezioniPrivate/releases/latest`, `github.com` | Nessuna credenziale (`AllowGhTokenFallback = false` costante). | **Spento/bloccato di default** (`enableOptionalInternetFeatures = false`, `updates.check = false`, `updates.auto = false`). |
| 9 | **Ping Monitor (`PingMonitor`)** | `PingMonitor.cs`, `Config.cs` | Host ICMP configurabile (`ping.host`) | Nessuna credenziale. | **Spento di default** (`PingMonitor.DefaultHost = ""`). Con `enableOptionalInternetFeatures = false`, `NetworkGuard.IsAllowed` consente solo host LAN privati. |
| 10 | **Spotify (`SpotifyControl`)** | `SpotifyControl.cs`, `Program.cs` | `accounts.spotify.com`, `api.spotify.com`, `i.scdn.co` | `controls.spotifyClientId`, `controls.spotifyToken` e file PKCE `config.json.spotify.json`. | **Bloccato con `enableOptionalInternetFeatures = false`** (`NetworkGuard.IsInternetAllowed` blocca `TokenRequest` e `Request` anche se un token è configurato). |
| 11 | **Discord (`DiscordMonitor`)** | `DiscordMonitor.cs`, `Config.cs` | Socket IPC locale Discord + `discord.com/api/oauth2/token`, `cdn.discordapp.com` | `discord.clientId`, `discord.clientSecret` in `config.json`. | **Bloccato con `enableOptionalInternetFeatures = false`** (`NetworkGuard.IsInternetAllowed` blocca `Exchange` e `ImageAsync` verso `discord.com`/`cdn.discordapp.com`). |
| 12 | **Slack (`SlackMonitor`)** | `SlackMonitor.cs`, `Config.cs` | `https://slack.com/api/` | `slack.token` (`xoxp-...`, write-only in `config.json`). | **Bloccato con `enableOptionalInternetFeatures = false`** (`NetworkGuard.IsInternetAllowed` blocca `Tick`, `Refresh` e `Snapshot` anche con token configurato). |
| 13 | **Steam Friends (`SteamMonitor`)** | `SteamMonitor.cs`, `Config.cs` | `api.steampowered.com`, `*.steamstatic.com`, `steamcdn-a.akamaihd.net` | `steam.apiKey`, `steam.steamId` in `config.json`. | **Bloccato con `enableOptionalInternetFeatures = false`** (`NetworkGuard.IsInternetAllowed` blocca `ExecuteAsync`, `IsActive`, `AvatarAsync` e `Snapshot`). |
| 14 | **Trello (`TrelloMonitor`)** | `TrelloMonitor.cs`, `Config.cs` | `https://api.trello.com/1/` | `trello.key`, `trello.token` (write-only in `config.json`). | **Bloccato con `enableOptionalInternetFeatures = false`** (`NetworkGuard.IsInternetAllowed` blocca `Tick`, `IsActive` e `Snapshot`). |
| 15 | **Gitea (`GiteaMonitor`)** | `GiteaMonitor.cs`, `Config.cs` | URL server Gitea configurato dall'utente (`gitea.host`) | `gitea.token` (write-only in `config.json`). | **Protetto da `NetworkGuard.IsAllowed`**: con `enableOptionalInternetFeatures = false` sono consentiti solo host LAN privati (`192.168.x.x`, `.local`, ecc.) e bloccati gli host pubblici. |
| 16 | **Bambu Lab (`BambuMonitor` / `BambuCamera`)** | `BambuMonitor.cs`, `BambuCamera.cs` | Solo IP/host LAN locale della stampante (MQTT TLS porta `8883`, RTSPS `322` / JPEG `6000`) | Utente `bblp` + `accessCode` (write-only in `config.json`) + `fingerprint` SHA-256 TLS. | **Solo LAN locale** (`NetworkGuard.IsPrivateOrLanHost` in `LocalOnlyAsync` rifiuta qualsiasi IP o dominio pubblico prima di `Dns.GetHostAddressesAsync`). |
| 17 | **Klipper / Moonraker (`KlipperMonitor`)** | `KlipperMonitor.cs`, `Config.cs` | Solo IP/host LAN locale della stampante (`http://<host>:7125`) | `apiKey` opzionale (write-only in `config.json`). | **Solo LAN locale** (`NetworkGuard.IsPrivateOrLanHost` in `LocalAddressesAsync` rifiuta qualsiasi IP o dominio pubblico prima del DNS). |
| 18 | **OctoPrint (`OctoPrintMonitor`)** | `OctoPrintMonitor.cs`, `Config.cs` | Solo IP/host LAN locale del server OctoPrint | `apiKey` (write-only in `config.json`). | **Solo LAN locale** (usa `KlipperMonitor.LocalAddressesAsync`). |
| 19 | **Home Assistant (`HomeAssistant`)** | `HomeAssistant.cs`, `Config.cs`, `Program.cs` | URL server Home Assistant configurato dall'utente (`homeAssistant.url`) | `homeAssistant.token` (Long-Lived Access Token in `config.json`). | **Protetto da `NetworkGuard.IsAllowed`**: con `enableOptionalInternetFeatures = false` sono consentiti solo host LAN privati (`192.168.1.50`, `homeassistant.local`) e bloccati prima di DNS/socket gli host pubblici (`my-ha.duckdns.org`, `8.8.8.8`). |
| 20 | **MQTT Broker (`MqttConnection`)** | `MqttConnection.cs`, `Config.cs`, `Program.cs` | Host/porta broker configurato dall'utente (`mqtt.host`) | `mqtt.username`, `mqtt.password` (write-only in `config.json`), `caFile` / `pinnedFingerprint`. | **Protetto da `NetworkGuard.IsAllowed`**: con `enableOptionalInternetFeatures = false` sono consentiti solo broker LAN privati e bloccati i broker pubblici. |
| 21 | **Jellyfin e Plex (`JellyfinMonitor`, `PlexControl`)** | `JellyfinMonitor.cs`, `PlexControl.cs` | `jellyfin.url` / `controls.plexUrl` e `controls.plexPlayerUrl` | `jellyfin.apiKey` (write-only) / `controls.plexToken` in `config.json`. | **Protetti da `NetworkGuard.IsAllowed`**: con `enableOptionalInternetFeatures = false` sono consentiti solo server LAN privati e bloccati gli host pubblici. |
| 22 | **Photo Frame — Immich (`ImmichPhotos`)** | `ImmichPhotos.cs`, `PhotoFrame.cs` | `photos.immichUrl` | `photos.immichKey` in `config.json`. | **Protetto da `NetworkGuard.IsAllowed`**: con `enableOptionalInternetFeatures = false` sono consentiti solo server Immich LAN privati. |
| 23 | **Mail IMAP (`MailMonitor`)** | `MailMonitor.cs`, `Config.cs`, `Program.cs` | Server IMAP configurati dall'utente (`mail.accounts`) su TLS/STARTTLS | `username` e `password` (write-only in `config.json`). | **Protetto da `NetworkGuard.IsAllowed`**: con `enableOptionalInternetFeatures = false` i server IMAP pubblici (`imap.gmail.com`, ecc.) sono bloccati prima di DNS/socket; consentiti solo eventuali server mail LAN privati. |
| 24 | **Feed RSS/Atom, Calendari iCal, Website Monitor** | `FeedMonitor.cs`, `CalendarMonitor.cs`, `WebsiteMonitor.cs` | URL configurati dall'utente in `feeds`, `calendars`, `websites.sites` | Nessuna (o token nell'URL configurato dall'utente). | **Protetti da `NetworkGuard.IsAllowed`**: con `enableOptionalInternetFeatures = false` gli URL pubblici sono bloccati prima di DNS/socket; consentiti solo host LAN privati. |
| 25 | **OBS Studio e llama-swap (`ObsMonitor`, `LlamaSwapMonitor`)** | `ObsMonitor.cs`, `LlamaSwapMonitor.cs` | `obs.url` (`ws://127.0.0.1:4455`) e `llamaSwap.url` | `obs.password` opzionale in `config.json`. | **Spenti di default** (`obs.enabled = false`, `llamaSwap.url = ""`). |
| 26 | **Phone Mic (`PhoneDeviceSetup` / `scrcpy-server`)** | `PhoneDeviceSetup.cs`, `Program.cs` | `https://github.com/Genymobile/scrcpy/releases/download/v5.0.1/scrcpy-server-v5.0.1` | Verifica SHA-256 del binario scaricato. | **Spento/bloccato di default** (`phoneMic.enabled = false` + download bloccato quando `enableOptionalInternetFeatures = false`). |
| 27 | **Copertine Remote Media Linux (`Unix/MediaMonitor`)** | `Unix/MediaMonitor.cs` | URL `http(s)://` pubblicato in `mpris:artUrl` dal player Linux | Nessuna credenziale (`mediaArtworkOrigin = null` di default). | **Bloccato di default** per host pubblici quando `enableOptionalInternetFeatures = false`. |

---

## 5. Pairing Wi-Fi 100% Locale (`phonebox://pair`), Codice Manuale Corto (`K3`) e Nota QR Download App

### 5.1 Schema URI Locale `phonebox://pair` e Nota sul QR `"Install the app"`
- **Generazione sull'agent desktop (`agent/PhoneBox.Agent/Pairing.cs`)**: `PairingCodes.Link()` genera esclusivamente URI con schema locale:
  ```text
  phonebox://pair?v=1&pc=<nome-mac>&fp=<sha256-cert>&port=<porta-lan>&h=<ip-lan>&c=<codice-monouso>
  ```
- **QR "Install the app" (`agent/PhoneBox.Agent/Pairing.cs`, `Program.cs`, `settings.html`)**: l'URL del QR resta **`https://github.com/MarioAlbertoDarrigo/LezioniPrivate/releases`**, accompagnato in `settings.html`, `/api/pair/start` e nella UI di onboarding/pairing da una nota esplicita che avvisa che **al momento non ci sono release pubblicate e l'APK di test si scarica dagli artefatti CI (GitHub Actions)**.
- **Validazione nell'app Android (`AgentLink.kt`, `PairingClipboard.kt`, `AndroidManifest.xml`) e iOS (`PairLink.swift`)**:
  - Accetta esclusivamente lo schema `phonebox://pair` (con parametri in query `?v=1&...` o fragment `#v=1&...`).
  - Rifiuta qualsiasi URL `http://` o `https://` esterno.

### 5.2 Codice di Abbinamento Manuale Corto a 8 Caratteri (`K3` + `S1` / `B-S1b` Anti-MITM + `Bloccante 3` Lockout per IP)
- **Protocollo Anti-MITM a 2 Fasi con `PBKDF2-HMAC-SHA256` (100.000 iterazioni) e Codice di Conferma a 6 Cifre (`SAS`) (`S1` / `B-S1b`)**:
  1. **Fase 1 (`POST /api/pair/exchange`)**: il client rileva l'impronta SHA-256 reale del certificato X.509 foglia del canale TLS (`peerCertSha256`), genera `clientNonce` (16 byte random) e deriva la chiave con `PBKDF2-HMAC-SHA256` (`100.000` iterazioni) dal codice manuale a 8 caratteri, inviando solo `clientNonce` e `clientProof = HMAC-SHA256(step1Key, "client|" + peerCertSha256 + "|" + clientNonce)` (**senza mai trasmettere il codice manuale in chiaro sulla rete**). Qualsiasi richiesta legacy con il solo `{ code }` senza `clientNonce` + `clientProof` validi viene rifiutata (`400 Bad Request` / `401 Unauthorized`) senza mai rilasciare il token (`B-S1b`). Il server verifica `clientProof` rispetto al **proprio vero certificato TLS (`serverCertSha256`)**: in presenza di un MITM con certificato diverso (`peerCertSha256 != serverCertSha256`), il server rifiuta immediatamente la richiesta (`401 Unauthorized`). Se valido, il server brucia il codice manuale a 8 caratteri, genera `serverNonce`, calcola `serverProof` e il **codice di conferma a 6 cifre (`sasCode`)** derivato simmetricamente da `HMAC-SHA256(step2Key, "sas|" + certSha256 + "|" + clientNonce + "|" + serverNonce)` (mostrato subito nella finestra di abbinamento sul PC tramite `/api/pair/status` / `#pairSasCode`) e restituisce `serverNonce` e `serverProof` (senza ancora rilasciare il token di sessione).
  2. **Verifica Client e Fase 2 (`POST /api/pair/confirm`)**: il client Android (`AgentLink.beginManualPairing` / `PairLink.verifyServerExchange`) e la WebView (`openManualPairingModal` / `deriveManualStep2Artifacts`) verificano crittograficamente `serverProof` contro `peerCertSha256` reale del socket TLS tramite `PBKDF2-HMAC-SHA256` (100.000 iterazioni) **prima di accettare il certificato**; mostrano quindi all'utente un dialogo di conferma con il **codice a 6 cifre (`sasCode`)** (`MainActivity.confirmManualSas` / `#manualPairSasCode`). Solo dopo la conferma dell'utente il client invia `confirmProof` su connessione TLS con **certificate pinning rigoroso** (`pinnedFactory(peerCertSha256)`) a `POST /api/pair/confirm`, riceve il token di sessione e salva il PC abbinato.
  3. **Registrazione distinta degli abbinamenti**: ogni abbinamento completato viene registrato e conteggiato distinguendo esplicitamente il metodo `'QR'` (`QrClaims`, log `"phone paired over Wi-Fi via QR"`) rispetto a `'manual code + SAS'` (`ManualClaims`, log `"phone paired over Wi-Fi via manual code + SAS"`).
- **Lockout per IP Sorgente, Backoff Progressivo, Indipendenza del QR e Rotazione del Codice su Soglia Globale (`Bloccante 3`)**:
  - I tentativi manuali errati sono tracciati **per IP sorgente (`remoteIp`)**: `5` errori da un IP sorgente bloccano **solo quell'IP sorgente** per 5 minuti (`LockoutMs = 300_000`), lasciando liberi gli altri IP della LAN **senza ruotare il codice manuale al lockout del singolo IP**.
  - Un contatore globale applica un **backoff progressivo asincrono** (`100ms * failures` fino a `1500ms`) che rallenta tentativi distribuiti senza mai bloccare gli IP non in lockout.
  - **L'abbinamento via QR (`POST /api/pair/claim`) è completamente indipendente** dallo stato di errore/lockout manuale e non viene mai bloccato né rallentato da tentativi manuali errati.
  - Il codice manuale a 8 caratteri viene **rigenerato automaticamente solo al superamento della soglia globale di `20` tentativi errati entro il TTL provenienti da più IP sorgente distinti** (`GlobalRotationThreshold = 20`), aggiornandosi subito in `/api/pair/status` e nella finestra di `settings.html`.

---

## 6. Conformità Licenza MIT (`LICENSE` Identico a Upstream `46f72ad2` e `NOTICE`)

- Il file `LICENSE` nella radice del repository (e in `android/app/src/main/assets/LICENSE`) è mantenuto **identico all'originale di upstream (`46f72ad2`)**, con il solo avviso originale `Copyright (c) 2026 Ersin KOÇ`.
- La riga `Copyright (c) 2026 Mario Alberto D'Arrigo` per le modifiche e personalizzazioni del fork compare in **`NOTICE`** (`NOTICE` e `android/app/src/main/assets/NOTICE`) e nella **schermata Licenze** desktop e Android (`GET /api/licenses`, `MainActivity.showLicensesDialog()`, `openLicensesModal()`), in piena coerenza con la dicitura che `LICENSE` è conservato senza modifiche.
  1. Nella directory di build e pubblicazione dell'agent desktop (`agent/PhoneBox.Agent/PhoneBox.Agent.csproj`), nel bundle macOS `PhoneBox.app/Contents/Resources/` (`tools/make-macos-dmg.sh`) e negli script di pacchettizzazione/installazione (`scripts/build.sh`, `scripts/build.ps1`, `scripts/install.sh`, `scripts/install.ps1`, `tools/make-windows-installer.ps1`, `packaging/windows/PhoneBox.iss`).
  2. Negli asset dell'APK Android (`android/app/src/main/assets/LICENSE` e `android/app/src/main/assets/NOTICE`, sincronizzati dal task Gradle `syncRootLicenses` in `android/app/build.gradle.kts`).
  3. Nell'interfaccia utente sia tramite il pulsante **"Licenze open source"** nelle Impostazioni desktop (`GET /api/licenses`) sia nell'app Android nativa (`MainActivity.showLicensesDialog()` con stringhe localizzate in `res/values*/strings.xml`, 0 warning Android Lint) e nella vista `Tutte le pagine` del pannello (`#ovLicenses`).

---

## 7. Piano di Verifica Automatica e Manuale

1. **Verifica statica e metadati di rilascio**:
   ```bash
   python3 tools/check-release.py
   ```
2. **Test unitari dell'Agent Desktop (`.NET 10`)**:
   ```bash
   dotnet test agent/PhoneBox.Agent.Tests
   ```
   Include `ForkSecurityAndLicensesTests` (verifica delle costanti `const bool = false` sugli assistenti non-Cursor e sulle letture di credenziali locali, blocco di Meteo, Radio `RadioBrowserDirectory`/`RadioLogoCache`, Lyrics, Stocks, Guba, GameCovers, GitHub, Ping e UpdateCheck a interruttore spento, URI `phonebox://pair`, link release `MarioAlbertoDarrigo/LezioniPrivate/releases` e presenza di `LICENSE`/`NOTICE`).
3. **Test unitari, Lint e Build APK Android**:
   ```bash
   ./android/gradlew -p android testDebugUnitTest lintDebug assembleDebug
   ```
   Include `LicensesAndSecurityTest` e verifica `0 errors, 0 warnings` aggiunti in Android Lint.
4. **Verifica manuale zero-traffico e pairing manuale su macOS (`osx-arm64`)**:
   - Avviare l'agent con configurazione di default (`weather.enabled = false`, `enableOptionalInternetFeatures = false`, `ping.host = ""`, `updates.check = false`).
   - Verificare con `lsof -i -n -P | grep PhoneBoxAgent` o `tcpdump` che l'agent ascolti solo su `127.0.0.1:8765` (e `8766` se LAN attiva) con **zero query DNS e zero connessioni esterne**.
   - Eseguire il pairing da Emulatore Android tramite **"Copia il link di abbinamento"** sul Mac e **"Incolla un link di abbinamento"** nell'app Android, verificando il codice di controllo TLS e l'apertura della schermata **"Licenze open source"**.
