# Specifica di Sicurezza, Audit Log e Politica di Rete del Fork (`docs/SICUREZZA.md`)

> **Avvertenza importante sullo stato di questo documento (PR #1 — Importazione Upstream)**:
> In questo commit di importazione del codice upstream (`ersinkoc/phonebox` al commit `46f72ad2`), il presente documento costituisce la **specifica tecnica di sicurezza di riferimento del nostro fork** e **non è ancora implementata nel codice sorgente di questo commit**. L'implementazione effettiva del registro `security-rejections.jsonl`, delle challenge di conferma monouso lato server, del proxy/toggle meteo e della disattivazione delle connessioni e letture upstream avverrà nelle Pull Request dedicate successive.

Questo documento definisce i requisiti tassativi di sicurezza, il formato del registro degli eventi di rifiuto (`security-rejections.jsonl`) e la lista dichiarata dei domini, degli endpoint, dei dati inviati e dei relativi interruttori (toggle) che saranno applicati nel fork di **PhoneBox** (con riferimento primario a **macOS Apple Silicon `osx-arm64`**).

---

## 1. Registro di Sicurezza (`security-rejections.jsonl` — Specifica Target)

Ogni tentativo non autorizzato o privo di conferma esplicita (es. esecuzione di azioni rapide sensibili come *Sospendi*, *Riavvia*, *Spegni il Mac*, esecuzione di comandi da terminale personalizzati senza conferma/challenge valida, invocazione di azioni inesistenti o richiesta di terminazione processo senza conferma/challenge valida) sarà rifiutato dall'agent desktop e registrato in un file strutturato in formato **JSON Lines (`.jsonl`)**.

### 1.1 Percorso del File di Log
- **macOS (Piattaforma di riferimento)**:
  ```text
  ~/Library/Application Support/PhoneBox/logs/security-rejections.jsonl
  ```
- **Fallback multipiattaforma**:
  - **Linux**: `~/.local/share/PhoneBox/logs/security-rejections.jsonl` (o `$XDG_DATA_HOME/PhoneBox/logs/security-rejections.jsonl`)
  - **Windows**: `%LOCALAPPDATA%\PhoneBox\logs\security-rejections.jsonl`
- **Permessi del file**: su macOS e Linux la cartella `logs/` e il file `security-rejections.jsonl` saranno creati con permessi ristretti al solo utente proprietario (`0600` per i file, `0700` per la directory).

### 1.2 Schema Obbligatorio di Ogni Riga JSON (`.jsonl`)
Ogni evento registrato occuperà esattamente **una singola riga** valida JSON terminata da `\n` e conterrà obbligatoriamente i seguenti 5 campi:

| Campo | Tipo | Obbligatorio | Descrizione ed Esempi |
|---|---|---|---|
| `timestamp` | `string` | Sì | Data e ora dell'evento in formato **ISO-8601 UTC** (es. `"2026-12-13T20:31:00.000Z"`). |
| `eventType` | `string` | Sì | Categoria dell'evento di sicurezza rifiutato (es. `"quick_action_rejected"`, `"custom_command_rejected"`, `"process_kill_rejected"`, `"unauthorized_request"`). |
| `actionId` | `string` | Sì | Identificativo dell'azione rapida, del comando personalizzato o del `PID` del processo bersaglio (es. `"mac_shutdown"`, `"custom_deploy"`, `"pid:9310"`). |
| `reason` | `string` | Sì | Codice normalizzato che motiva il rifiuto (es. `"missing_confirmation"`, `"invalid_or_expired_challenge"`, `"unknown_action"`, `"unauthorized_custom_command"`, `"protected_process"`). |
| `device` | `string` | Sì | Identificativo del dispositivo chiamante e/o indirizzo IP di provenienza (es. `"usb:emulator-5554@127.0.0.1"`, `"lan:phone-01@192.168.1.25"`). |

#### Esempio di righe in `security-rejections.jsonl`:
```json
{"timestamp":"2026-12-13T20:31:00.120Z","eventType":"quick_action_rejected","actionId":"mac_shutdown","reason":"missing_confirmation","device":"usb:emulator-5554@127.0.0.1"}
{"timestamp":"2026-12-13T20:31:05.450Z","eventType":"custom_command_rejected","actionId":"cmd_cleanup","reason":"missing_confirmation","device":"lan:pixel-5@192.168.1.42"}
{"timestamp":"2026-12-13T20:31:12.890Z","eventType":"process_kill_rejected","actionId":"pid:14820","reason":"missing_confirmation","device":"usb:emulator-5554@127.0.0.1"}
```

### 1.3 Rotazione Automatica per Dimensione
Per evitare la crescita indefinita del file su disco:
- **Soglia di rotazione**: **5 MB** (`5 * 1024 * 1024` byte).
- **File storici conservati**: fino a **3 file** ruotati:
  - `security-rejections.jsonl.1` (più recente)
  - `security-rejections.jsonl.2`
  - `security-rejections.jsonl.3` (più vecchio, sovrascritto alla rotazione successiva)

### 1.4 Divieto Tassativo di Segreti nel Log
- Nel file `security-rejections.jsonl` (così come in `agent.log`) sarà **tassativamente vietato** scrivere:
  - Token di sessione o chiavi di pairing (`lan.token`, chiavi USB, codici di pairing).
  - Contenuto dell'header HTTP `Authorization`, cookie (`__Host-phonebox-browser`) o token webhook.
  - Chiavi API dal Keychain macOS (es. chiave Cloud Agents API di Cursor) o qualsiasi altra credenziale.

### 1.5 Protezione da Log/JSON Injection ed Escaping dei Payload Malevoli
- **Serializzazione strutturata**: ogni riga sarà generata esclusivamente tramite `System.Text.Json.JsonSerializer` su un record tipizzato, mai tramite concatenazione manuale di stringhe.
- **Escaping rigoroso**: qualsiasi carattere di ritorno a capo (`\n`, `\r`), tabulazione (`\t`), virgoletta (`"`), backslash (`\`), carattere di controllo Unicode (`U+0000`–`U+001F`, `U+007F`–`U+009F`) o separatore di riga (`U+2028`, `U+2029`) presente in `actionId` o `device` sarà neutralizzato/sottoposto a escaping JSON standard (`\uXXXX` / `\n`), garantendo che **un payload malevolo non possa mai iniettare una seconda riga JSON falsa** né corrompere il formato `.jsonl`.
- **Troncamento della lunghezza**: i campi di input non fidati (`actionId`, `device`) saranno troncati a una lunghezza massima sicura (es. **128 caratteri**) prima della serializzazione.

---

## 2. Politica di Rete Target: Lista Dichiarata di Domini, Endpoint, Dati Inviati e Toggle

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

## 3. Requisiti di Disattivazione del Traffico Esterno e delle Letture Locali Upstream (per le Prossime PR)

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
