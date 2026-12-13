# Specifica di Sicurezza, Audit Log e Politica di Rete del Fork (`docs/SICUREZZA.md`)

Questo documento definisce i requisiti tassativi di sicurezza, il formato del registro degli eventi di rifiuto (`security-rejections.jsonl`) e la lista dichiarata dei domini, degli endpoint, dei dati inviati e dei relativi interruttori (toggle) per il fork di **PhoneBox** (con riferimento primario a **macOS Apple Silicon `osx-arm64`**).

---

## 1. Registro di Sicurezza (`security-rejections.jsonl`)

Ogni tentativo non autorizzato o privo di conferma esplicita (es. esecuzione di azioni rapide sensibili come *Sospendi*, *Riavvia*, *Spegni il Mac*, esecuzione di comandi da terminale personalizzati senza conferma, invocazione di azioni inesistenti o richiesta di terminazione processo senza conferma) viene rifiutato dall'agent desktop e registrato in un file strutturato in formato **JSON Lines (`.jsonl`)**.

### 1.1 Percorso del File di Log
- **macOS (Piattaforma di riferimento)**:
  ```text
  ~/Library/Application Support/PhoneBox/logs/security-rejections.jsonl
  ```
- **Fallback multipiattaforma**:
  - **Linux**: `~/.local/share/PhoneBox/logs/security-rejections.jsonl` (o `$XDG_DATA_HOME/PhoneBox/logs/security-rejections.jsonl`)
  - **Windows**: `%LOCALAPPDATA%\PhoneBox\logs\security-rejections.jsonl`
- **Permessi del file**: su macOS e Linux la cartella `logs/` e il file `security-rejections.jsonl` vengono creati con permessi ristretti al solo utente proprietario (`0600` per i file, `0700` per la directory).

### 1.2 Schema Obbligatorio di Ogni Riga JSON (`.jsonl`)
Ogni evento registrato occupa esattamente **una singola riga** valida JSON terminata da `\n` e contiene obbligatoriamente i seguenti 5 campi:

| Campo | Tipo | Obbligatorio | Descrizione ed Esempi |
|---|---|---|---|
| `timestamp` | `string` | Sì | Data e ora dell'evento in formato **ISO-8601 UTC** (es. `"2026-12-13T20:31:00.000Z"`). |
| `eventType` | `string` | Sì | Categoria dell'evento di sicurezza rifiutato (es. `"quick_action_rejected"`, `"custom_command_rejected"`, `"process_kill_rejected"`, `"unauthorized_request"`). |
| `actionId` | `string` | Sì | Identificativo dell'azione rapida, del comando personalizzato o del `PID` del processo bersaglio (es. `"mac_shutdown"`, `"custom_deploy"`, `"pid:9310"`). |
| `reason` | `string` | Sì | Codice normalizzato che motiva il rifiuto (es. `"missing_confirmation"`, `"unknown_action"`, `"unauthorized_custom_command"`, `"protected_process"`). |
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
- Nel file `security-rejections.jsonl` (così come in `agent.log`) è **tassativamente vietato** scrivere:
  - Token di sessione o chiavi di pairing (`lan.token`, chiavi USB, codici di pairing).
  - Contenuto dell'header HTTP `Authorization`, cookie (`__Host-phonebox-browser`) o token webhook.
  - Chiavi API dal Keychain macOS (es. chiave Cloud Agents API di Cursor) o qualsiasi altra credenziale.

### 1.5 Protezione da Log/JSON Injection ed Escaping dei Payload Malevoli
- **Serializzazione strutturata**: ogni riga viene generata esclusivamente tramite `System.Text.Json.JsonSerializer` su un record tipizzato, mai tramite concatenazione manuale di stringhe.
- **Escaping rigoroso**: qualsiasi carattere di ritorno a capo (`\n`, `\r`), tabulazione (`\t`), virgoletta (`"`), backslash (`\`), carattere di controllo Unicode (`U+0000`–`U+001F`, `U+007F`–`U+009F`) o separatore di riga (`U+2028`, `U+2029`) presente in `actionId` o `device` viene neutralizzato/sottoposto a escaping JSON standard (`\uXXXX` / `\n`), garantendo che **un payload malevolo non possa mai iniettare una seconda riga JSON falsa** né corrompere il formato `.jsonl`.
- **Troncamento della lunghezza**: i campi di input non fidati (`actionId`, `device`) vengono troncati a una lunghezza massima sicura (es. **128 caratteri**) prima della serializzazione.

---

## 2. Politica di Rete: Lista Dichiarata di Domini, Endpoint, Dati Inviati e Toggle

Il principio cardine del fork è **Offline-First**:
- **Tutto l'MVP funziona offline sulla connessione locale (USB `adb reverse` o Wi-Fi LAN)**.
- **Per ogni funzionalità dotata di interruttore (toggle), quando il toggle è spento devono verificarsi ZERO query DNS e ZERO connessioni di rete verso l'esterno**, e lo stato del toggle viene **persistito su disco** in `config.json` mantenendo l'effetto anche dopo il riavvio dell'agent desktop e dell'app Android.

### Tabella Riassuntiva delle Uniche Connessioni Esterne Ammesse

| Modulo | Fase | Domini ed Endpoint Esatti | Dati Inviati | Archiviazione Credenziali / File Locali | Nome Toggle e Stato Default | Comportamento a Toggle Spento |
|---|---|---|---|---|---|---|
| **1. Modulo Meteo** | **MVP** (Opzionale) | - `https://api.open-meteo.com/v1/forecast`<br>- `https://geocoding-api.open-meteo.com/v1/search` *(solo durante la ricerca manuale della città nelle impostazioni)* | Esclusivamente le coordinate (`latitude`, `longitude`) o il nome della località cercata; **nessun identificativo utente o dispositivo**. Le richieste partono dall'**agent desktop** (mai direttamente dal telefono). | Solo coordinate e nome città in `config.json`. | `weather.enabled`<br>*(Opzionale e disattivabile in qualsiasi momento dalle impostazioni)* | **Zero query DNS e zero connessioni HTTP/HTTPS** verso `*.open-meteo.com` (sia dall'agent che dal telefono), persistito anche dopo riavvio. |
| **2. Modulo Cursor** | **Backlog** (Post-MVP, nuova implementazione) | - Esclusivamente `https://api.cursor.com` *(Cloud Agents API ufficiale)* | Richieste API autenticate per leggere lo stato e controllare i Cloud Agent di Cursor. | Chiave API salvata **esclusivamente nel Keychain di macOS** dell'agent desktop.<br>**Divieto assoluto** di leggere `~/.cursor/projects` (`agent-transcripts`) o di leggere/scrivere `~/.cursor/hooks.json`. | `cursorCloudAgents.enabled`<br>*(Quando implementato nel backlog: **acceso di default ma disattivabile** dalle impostazioni)* | **Zero query DNS e zero connessioni** verso `api.cursor.com` e **nessun accesso al Keychain**, persistito anche dopo riavvio. |
| **3. Modulo Grok Bot** | **Backlog** (Post-MVP, nuova implementazione) | - Esclusivamente l'**URL webhook configurato dall'utente** per il lancio di routine (+ apertura locale di `Grok Bot.app` sul Mac).<br>- **Nessuna connessione** a `cli-chat-proxy.grok.com`, `auth.x.ai` o `accounts.x.ai`. | Solo l'identificativo / payload di trigger della routine inviato all'URL webhook configurato dall'utente. | **Divieto assoluto** di leggere `~/.grok/auth.json`, `~/.grok/sessions` o `~/.grok/active_sessions.json`. | `grokBot.enabled`<br>*(Quando implementato nel backlog: **acceso di default ma disattivabile** dalle impostazioni)* | **Zero query DNS e zero chiamate HTTP/HTTPS** verso il webhook configurato, persistito anche dopo riavvio. |

---

## 3. Traffico Esterno Vietato / Disattivato nel Fork

Al di fuori dei tre moduli sopra elencati (Meteo nell'MVP; Cursor Cloud Agents API e Grok Bot Webhook nel Backlog), **nessun dato deve uscire dalla rete locale**:

1. **Nessun ping automatico verso Internet**: `PingMonitor` non deve contattare `1.1.1.1` (host di ping vuoto di default).
2. **Nessun controllo o download automatico da GitHub all'avvio**: `UpdateService` e `GitHubMonitor` non devono contattare `api.github.com` o `github.com` in background, né eseguire `gh auth token`.
3. **Nessun link esterno nel pairing Wi-Fi**: il QR code e il link di associazione non devono puntare a `https://ersinkoc.github.io/phonebox/pair/...`, ma utilizzare esclusivamente uno schema/formato locale 100% offline.
4. **Nessun invio dei brani in riproduzione a terze parti**: `LyricsService` (`lrclib.net`) e i fallback di copertine esterne sono disattivati.
5. **Nessuna lettura o chiamata verso assistenti di coding non utilizzati**: Claude Code (`api.anthropic.com`, `~/.claude/*`, Keychain `"Claude Code-credentials"`), Codex (`~/.codex/*`), CodexBar, Antigravity, Mistral Vibe (`api.mistral.ai`, `~/.vibe/*`), Cline (`api.cline.bot`, `~/.cline/*`), Command Code, OpenCode, WorkBuddy (`~/.workbuddy/*`), Pi, Gentle Shell, zcode, MiniMax (`minimax.io`, `~/.minimax/*`), Z.ai (`api.z.ai`), Ollama (`ollama.com`) e Hermes Agent (`~/.hermes/*`) sono completamente disattivati.
