# Specifica di Sicurezza, Audit Log e Politica di Rete del Fork (`docs/SICUREZZA.md`)

> **Stato di implementazione di questo documento (`PR #3 — PHO-3`)**:
> In questa Pull Request sono **pienamente implementati nel codice sorgente** il registro `security-rejections.jsonl` (Sezione 1), il meccanismo di conferma server-side tramite challenge/lease monouso e il blocco dei trigger automatici (Sezione 2), oltre alle 11 azioni rapide predefinite per macOS. La politica di rete sul meteo e la disattivazione delle connessioni e letture upstream (Sezioni 3 e 4) sono documentate come riferimento architetturale del fork in continuità con [`docs/ANALISI_FORK.md`](ANALISI_FORK.md).

Questo documento definisce i requisiti tassativi di sicurezza, il meccanismo di conferma tramite challenge monouso emessa dal server, il formato del registro degli eventi di rifiuto (`security-rejections.jsonl`) e la lista dichiarata dei domini, degli endpoint, dei dati inviati e dei relativi interruttori (toggle) per il fork di **PhoneBox** (con riferimento primario a **macOS Apple Silicon `osx-arm64`**).

---

## 1. Registro di Sicurezza (`security-rejections.jsonl` — Implementato in `PHO-3`)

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
- **File storici conservati**: fino a **3 file** ruotati:
  - `security-rejections.jsonl.1` (più recente)
  - `security-rejections.jsonl.2`
  - `security-rejections.jsonl.3` (più vecchio, sovrascritto alla rotazione successiva)

### 1.4 Divieto Tassativo di Segreti nel Log
- Nel file `security-rejections.jsonl` (così come in `agent.log`) è **tassativamente vietato** scrivere:
  - Token di sessione o chiavi di pairing (`lan.token`, chiavi USB, codici di pairing).
  - Contenuto dell'header HTTP `Authorization`, cookie (`__Host-phonebox-browser`) o token webhook.
  - Chiavi API dal Keychain macOS (es. chiave Cloud Agents API di Cursor) o qualsiasi altra credenziale.

### 1.5 Protezione da Log/JSON Injection, Escaping e Troncamento UTF-16 Safe
- **Serializzazione strutturata**: ogni riga viene generata esclusivamente tramite `System.Text.Json.JsonSerializer` su un record tipizzato, mai tramite concatenazione manuale di stringhe.
- **Escaping rigoroso**: qualsiasi carattere di ritorno a capo (`\n`, `\r`), tabulazione (`\t`), virgoletta (`"`), backslash (`\`), carattere di controllo Unicode (`U+0000`–`U+001F`, `U+007F`–`U+009F`) o separatore di riga (`U+2028`, `U+2029`) presente in `actionId` o `device` viene neutralizzato/sottoposto a escaping JSON standard, garantendo che **un payload malevolo non possa mai iniettare una seconda riga JSON falsa** né corrompere il formato `.jsonl`.
- **Troncamento UTF-16 safe a 128 caratteri**: i campi di input non fidati (`actionId`, `device`) vengono troncati a una lunghezza massima di **128 `char`** avendo cura di non spezzare mai a metà una coppia surrogata UTF-16 (se il carattere in posizione 127 è un high surrogate `char.IsHighSurrogate`, il taglio avviene a 127 caratteri).

---

## 2. Conferma Server-Side tramite Challenge Monouso e Blocco Trigger Automatici

### 2.1 Azioni soggette a conferma obbligatoria (`RequiresConfirmation`)
Richiedono **sempre conferma esplicita con challenge monouso emessa dal server**:
1. **Azioni distruttive di sistema**: `sleep` (*Sospendi*, `builtin:sleep`), `restart` (*Riavvia*, `builtin:restart`), `shutdown` (*Spegni il Mac*, `builtin:shutdown`) — classificate nel log con `eventType: "quick_action_rejected"`.
2. **Qualsiasi comando da terminale/shell o script/eseguibile esterno (anche senza argomenti)**: **ogni comando da terminale o eseguibile esterno chiede sempre conferma (tocco per armare, poi conferma entro 30 s)** — qualsiasi scorciatoia o task del Control Deck che non sia un'azione builtin non distruttiva sicura (o un launcher applicativo standard senza argomenti shell) è classificato nel log con `eventType: "custom_command_rejected"`.
3. **Terminazione dei processi (`Termina` / `POST /api/procs/kill` e `POST /api/kill/{pid}`)**: sia per singolo PID (`?pid=<N>`) sia per nome (`?name=<nome>`) — classificata nel log con `eventType: "process_kill_rejected"`.

### 2.2 Flusso Challenge/Lease Monouso (Non Aggirabile dal Client)
- **Nessun flag statico lato client è accettato**: inviare `?confirmed=true`, `?confirm=true`, `X-PhoneBox-Confirmed: true` o `op=confirm` senza una challenge/lease monouso valida viene **sempre rifiutato con HTTP 403 Forbidden** (`reason: "missing_confirmation"` quando non viene presentato alcun `lease`, oppure `reason: "invalid_or_expired_confirmation"` quando viene presentato un `lease` scaduto, già consumato, emesso per un altro `actionId`/`pid` o per un altro `device`).
- **Fase 1 — Armamento (`arm=true` / `op=arm`)**:
  - Al primo tocco dell'utente sulla plancia del telefono, il client richiede al server una challenge/lease monouso (`POST /api/run/{id}?arm=true`, `POST /api/procs/kill?pid={pid}&arm=true`, oppure `POST /api/controls/command/action?id={id}&op=arm`).
  - Se il bersaglio è un processo protetto (`pid <= 4`, processo dell'agent o processo di sistema protetto), il server **non emette alcun lease** e rifiuta subito con **HTTP 403 Forbidden** (`eventType: "process_kill_rejected"`, `reason: "protected_process"`).
  - Altrimenti il server **non esegue l'azione** ed emette un token `lease` crittograficamente casuale (`ActionConfirmations`) con **TTL di 30 secondi**, vincolato all'identificativo esatto del bersaglio (`shortcut:<id>` incluso stato `hold`, `task:<id>`, `kill:pid:<pid>`, `kill:proc:<name>`) e al dispositivo chiamante (`X-PhoneBox-Device` / IP).
- **Fase 2 — Conferma e Consumo Monouso (`lease=<token>`)**:
  - Al secondo tocco dell'utente entro la finestra di armamento, il client invia `POST /api/run/{id}?lease=<token>` (o `POST /api/procs/kill?...&lease=<token>`, o `POST /api/controls/command/action?id={id}&op=confirm&lease=<token>`).
  - Il server verifica e **consuma atomicamente** il `lease`: se manca (`missing_confirmation`) o se è invalido/scaduto/riutilizzato/di altro target o device (`invalid_or_expired_confirmation`), il server **rifiuta con HTTP 403 Forbidden** e registra il rifiuto in `security-rejections.jsonl`.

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

## 3. Politica di Rete Target: Lista Dichiarata di Domini, Endpoint, Dati Inviati e Toggle

Il principio cardine del fork è **Offline-First**:
- **Tutto l'MVP dovrà funzionare offline sulla connessione locale (USB `adb reverse` o Wi-Fi LAN)**.
- **Per ogni funzionalità dotata di interruttore (toggle), quando il toggle è spento dovranno verificarsi ZERO query DNS e ZERO connessioni di rete verso l'esterno**, e lo stato del toggle sarà **persistito su disco** in `config.json` mantenendo l'effetto anche dopo il riavvio dell'agent desktop e dell'app Android.

### Tabella Riassuntiva delle Uniche Connessioni Esterne Ammesse nella Specifica del Fork

| Modulo | Fase | Domini ed Endpoint Esatti | Stato nel Codice Upstream Importato (`PR #1`) vs Requisito Target del Fork | Archiviazione Credenziali / File Locali | Nome Toggle Target | Comportamento Richiesto a Toggle Spento |
|---|---|---|---|---|---|---|
| **1. Modulo Meteo** | **MVP** (Opzionale) | - `https://api.open-meteo.com/v1/forecast`<br>- `https://geocoding-api.open-meteo.com/v1/search` *(solo durante la ricerca manuale della città nelle impostazioni, `settings.html:6749`)* | - **Stato attuale nel commit di import**: la chiamata meteo parte **direttamente dal telefono** in `android/app/src/main/assets/www/main.js:959` tramite `safeFetch` (`main.js:189–205`, che invoca `fetch()` diretto a riga `191` e usa il proxy `/api/proxy` a riga `194` solo come fallback), senza un interruttore globale per spegnerlo.<br>- **Requisito della specifica del fork**: aggiungere il toggle `weather.enabled` e **spostare/veicolare le richieste meteo tramite l'agent desktop** (inviando solo `latitude`/`longitude` o il nome località cercato, senza alcun identificativo utente/dispositivo). | Solo coordinate e nome città in `config.json`. | `weather.enabled`<br>*(Opzionale e disattivabile in qualsiasi momento dalle impostazioni)* | **Zero query DNS e zero connessioni HTTP/HTTPS** verso `*.open-meteo.com` (sia dall'agent che dal telefono), persistito anche dopo riavvio. |
| **2. Modulo Cursor** | **Backlog** (Post-MVP, nuova implementazione) | - Esclusivamente `https://api.cursor.com` *(Cloud Agents API ufficiale)* | - **Stato attuale nel commit di import**: `SessionMonitor.cs:1329–1541` legge i file `.jsonl` in `~/.cursor/projects/*/agent-transcripts` e `CursorHook.cs` modifica `~/.cursor/hooks.json`.<br>- **Requisito della specifica del fork**: disattivare le letture locali e implementare nel backlog solo le chiamate alla Cloud Agents API ufficiale. | Chiave API salvata **esclusivamente nel Keychain di macOS** dell'agent desktop.<br>**Divieto assoluto** di leggere `~/.cursor/projects` (`agent-transcripts`) o di leggere/scrivere `~/.cursor/hooks.json`. | `cursorCloudAgents.enabled`<br>*(Quando sarà implementato nel backlog: **acceso di default ma disattivabile** dalle impostazioni)* | **Zero query DNS e zero connessioni** verso `api.cursor.com` e **nessun accesso al Keychain**, persistito anche dopo riavvio. |
| **3. Modulo Grok Bot** | **Backlog** (Post-MVP, nuova implementazione) | - Esclusivamente l'**URL webhook configurato dall'utente** per il lancio di routine (+ apertura locale di `Grok Bot.app` sul Mac).<br>- **Nessuna connessione** a `cli-chat-proxy.grok.com`, `auth.x.ai` o `accounts.x.ai`. | - **Stato attuale nel commit di import**: `GrokQuota.cs` / `QuotaMonitor.Grok.cs` leggono `~/.grok/auth.json` e contattano `cli-chat-proxy.grok.com`; `SessionMonitor.Grok.cs` legge `~/.grok/sessions` ogni 2 s.<br>- **Requisito della specifica del fork**: disattivare tutte le letture e chiamate Grok CLI e limitare il modulo backlog al solo invio dell'id/payload di trigger verso il webhook configurato dall'utente e all'apertura dell'app. | **Divieto assoluto** di leggere `~/.grok/auth.json`, `~/.grok/sessions` o `~/.grok/active_sessions.json`. | `grokBot.enabled`<br>*(Quando sarà implementato nel backlog: **acceso di default ma disattivabile** dalle impostazioni)* | **Zero query DNS e zero chiamate HTTP/HTTPS** verso il webhook configurato, persistito anche dopo riavvio. |

---

## 4. Requisiti di Disattivazione del Traffico Esterno e delle Letture Locali Upstream (per le Prossime PR)

Nel codice upstream importato in questa PR #1 sono presenti diverse chiamate di rete esterne e letture di file/credenziali locali (tutte mappate riga per riga nella **Parte 2** e nella **Parte 3** di [`docs/ANALISI_FORK.md`](ANALISI_FORK.md)).

Nelle successive Pull Request di personalizzazione del fork **saranno disattivate o rimosse** tutte le seguenti connessioni e letture esterne non ammesse dalla presente specifica:

1. **Connessioni di sistema e background attive di default in upstream**:
   - **Ping di connettività (`PingMonitor.cs:13,26–52`)**: sarà disattivato l'invio automatico di pacchetti ICMP Echo verso `1.1.1.1` ogni 5 secondi (impostando l'host di ping vuoto di default).
   - **Controllo aggiornamenti e prefetch APK (`UpdateService.cs:101–156,339–376,758–838`)**: saranno disattivate le chiamate automatiche verso `api.github.com` e `github.com` / `release-assets.githubusercontent.com` e sarà rimossa l'invocazione di `gh auth token`.
   - **Monitoraggio GitHub (`GitHubMonitor.cs:55–103`, `GitHubStars.cs:53,155–168`, `widgets/github-stars.js:60–95`)**: sarà disattivata l'esecuzione automatica di `gh api graphql` / `gh api notifications` ogni 3 minuti e le chiamate a `api.github.com/repos/...`.
   - **Link di pairing Wi-Fi (`Pairing.cs:89–95`)**: l'URL `https://ersinkoc.github.io/phonebox/pair/#v=1...` sarà sostituito con uno schema URI / formato locale 100% offline che non contatti mai `ersinkoc.github.io`.
2. **Assistenti di coding e quote AI upstream (Parte 2 di [`docs/ANALISI_FORK.md`](ANALISI_FORK.md))**:
   - Saranno disattivati tutti i loop e gli endpoint relativi a:
     * **Claude Code** (`QuotaMonitor.cs:67,117–133,654–918` verso `api.anthropic.com`, `~/.claude/.credentials.json` e Keychain `"Claude Code-credentials"`; `SessionMonitor.cs:141–143,934–1038`; `ClaudeTranscript.cs`; `ClaudeHook.cs`; `AiActivity.cs`).
     * **Grok CLI** (`GrokQuota.cs`, `QuotaMonitor.Grok.cs` verso `cli-chat-proxy.grok.com` e `~/.grok/auth.json`; `SessionMonitor.Grok.cs` su `~/.grok/sessions`).
     * **Cursor locale** (`SessionMonitor.cs:1329–1541` su `~/.cursor/projects/*/agent-transcripts` e `CursorHook.cs` su `~/.cursor/hooks.json`).
     * **Codex CLI e CodexBar** (`CodexQuota.cs`, `CodexBar.cs`, `CodexHook.cs:11–31`, `QuotaMonitor.cs:400–485,534–558,1112–1303`, `SessionMonitor.cs:144,1057–1279`).
     * **Mistral Vibe, Cline, Command Code, OpenCode, Antigravity, WorkBuddy, Pi, Gentle Shell, zcode, MiniMax, Z.ai, Ollama, Hermes Agent, Copilot CLI e gestione porte hook** (`VibeQuota.cs`, `QuotaMonitor.Vibe.cs` verso `api.mistral.ai`, `VibeApprovals.cs`, `ClineQuota.cs` e `QuotaMonitor.Cline.cs` verso `api.cline.bot`, `CommandCodeQuota.cs`, `OpenCodeApprovals.cs`, `OpenCodeServices.cs`, `OpenCodeSessions.cs`, `QuotaMonitor.Antigravity.cs`, `WorkBuddy*.cs`, `PiHook.cs`, `SessionMonitor.*.cs`, `HermesOffice.cs`, `OllamaQuota.cs` verso `ollama.com`, `ZaiQuota.cs` verso `api.z.ai`, `MiniMaxQuota.cs` verso `minimax.io` / `minimaxi.com`, `CopilotHook.cs`, `HookPorts.cs`, `WslHookInstalls.cs`, `WslHomes.cs`).
3. **Widget e servizi esterni non appartenenti all'MVP (Parte 3 di [`docs/ANALISI_FORK.md`](ANALISI_FORK.md))**:
   - Saranno disattivati/nascosti tutti gli altri servizi che contattano host esterni:
     * Lato WebView (`widgets/sky.js:95` verso `air-quality-api.open-meteo.com`, `widgets/web.js` verso `hacker-news.firebaseio.com`, `api.frankfurter.dev`, `www.cbr.ru`, `api.bcra.gob.ar`, `totoro.banrep.gov.co`, `api.coingecko.com`).
     * Lato Agent Desktop (`LyricsService.cs` verso `lrclib.net`, `Stocks.cs` verso `qt.gtimg.cn` e `proxy.finance.qq.com`, `GubaFeed.cs` verso `guba.eastmoney.com` e `gbapi.eastmoney.com`, `GameCovers.cs` verso `store.steampowered.com` e `shared.steamstatic.com`, `ControlDeck.RadioDirectory.cs` / `RadioLogos.cs` verso `*.api.radio-browser.info` e `opml.radiotime.com`, `SpotifyControl.cs` verso `accounts.spotify.com` e `api.spotify.com`, `TrelloMonitor.cs` verso `api.trello.com`, `SlackMonitor.cs` verso `slack.com/api`, `SteamMonitor.cs` verso `api.steampowered.com` e `*.steamstatic.com`, `DiscordMonitor.cs` verso `discord.com` e `cdn.discordapp.com`, `GiteaMonitor.cs`, `FeedMonitor.cs`, `CalendarMonitor.cs`, `WebsiteMonitor.cs`, `MailMonitor.cs`, `ImmichPhotos.cs`, `PlexControl.cs`, `JellyfinMonitor.cs`, `HomeAssistant.cs`, `MqttConnection.cs`, `PhoneDeviceSetup.cs:15,73` verso `github.com/Genymobile/scrcpy`, `Unix/MediaMonitor.cs:815–870`).
