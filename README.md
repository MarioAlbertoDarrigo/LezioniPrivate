<p align="center"><img src="agent/PhoneBox.Agent/phonebox.ico" width="72" alt="PhoneBox icon"></p>

<h1 align="center">PhoneBox</h1>

<p align="center">
  <b>English</b> ·
  <a href="docs/README.tr.md">Türkçe</a> ·
  <a href="docs/README.de.md">Deutsch</a> ·
  <a href="docs/README.fr.md">Français</a> ·
  <a href="docs/README.es.md">Español</a> ·
  <a href="docs/README.it.md">Italiano</a> ·
  <a href="docs/README.pt.md">Português</a> ·
  <a href="docs/README.pt-BR.md">Português (Brasil)</a> ·
  <a href="docs/README.ro.md">Română</a> ·
  <a href="docs/README.nl.md">Nederlands</a> ·
  <a href="docs/README.pl.md">Polski</a> ·
  <a href="docs/README.ru.md">Русский</a> ·
  <a href="docs/README.el.md">Ελληνικά</a> ·
  <a href="docs/README.vi.md">Tiếng Việt</a> ·
  <a href="docs/README.zh.md">中文 (简体)</a> ·
  <a href="docs/README.ja.md">日本語</a> ·
  <a href="docs/README.ko.md">한국어</a> ·
  <a href="docs/README.id.md">Bahasa Indonesia</a> ·
  <a href="docs/README.th.md">ไทย</a> ·
  <a href="docs/README.uk.md">Українська</a> ·
  <a href="docs/README.hi.md">हिन्दी</a> ·
  <a href="docs/README.cs.md">Čeština</a> ·
  <a href="docs/README.ar.md">العربية</a> ·
  <a href="docs/README.fa.md">فارسی</a> ·
  <a href="docs/README.zh-Hant.md">中文（繁體）</a>
</p>

<p align="center"><b>Trasforma un telefono Android 5.0+ (o un Emulatore Android) in una plancia touch con tema scuro a card per il tuo Mac.</b><br>
Monitoraggio hardware live, azioni rapide macOS, controlli musica, Pomodoro e gestione processi via USB (<code>adb reverse</code>) o Wi-Fi locale.<br>
Progettato per funzionare <b>100% offline</b>, con accesso a internet limitato alle sole funzioni opzionali disattivabili con interruttore.</p>

<p align="center">
  <a href="ROADMAP.md"><b>Roadmap (MVP e Backlog)</b></a> ·
  <a href="docs/ANALISI_FORK.md"><b>Analisi Tecnica e Audit del Fork</b></a> ·
  <a href="docs/SICUREZZA.md"><b>Specifica di Sicurezza e Rete</b></a> ·
  <a href="docs/UPSTREAM_SYNC.md"><b>Sincronizzazione Upstream</b></a> ·
  <a href="NOTICE"><b>Notice &amp; Copyright</b></a> ·
  <a href="LICENSE"><b>Licenza MIT</b></a>
</p>

<p align="center"><img src="docs/hero-0.6.png" width="900" alt="PhoneBox"><br>
<sub>Plancia touch PhoneBox con layout a card personalizzabile (**163 widgets**, **33 templates** nel catalogo base upstream).</sub></p>

---

## Panoramica del Fork

Questo repository è un fork personalizzato di [`ersinkoc/phonebox`](https://github.com/ersinkoc/phonebox) (rilasciato sotto licenza MIT da Ersin KOÇ), importato da `upstream/main` al commit `46f72ad2d6a7ddf9514c988037e67589b6cc795b` (ovvero il tag `v0.11.2` [`1296f89eeb2fc1136b3eaf543f09d3a765387662`] più 2 commit: `e976075a` per i manifest 0.11.2 e `46f72ad2` per il pairing tramite link negli appunti senza fotocamera `#988`), preservando l'intera storia Git upstream e preparando la piattaforma per le seguenti scelte progettuali:

- **PC di riferimento: macOS Apple Silicon (`osx-arm64`)**: l'agent desktop (`.NET 10`) dà priorità assoluta a build, test, istruzioni ed esecuzione su **macOS Apple Silicon (`osx-arm64`)**, pur preservando la compatibilità per gli altri target (`osx-x64`, Windows e Linux) del codice upstream.
- **Telefono di test: Emulatore Android e Android 5.0+ (API 21)**: l'app Android (`Kotlin + WebView`, `minSdk = 21`) può essere provata direttamente nell'**Emulatore Android** su macOS oppure installata tramite sideload APK su telefoni fisici Android 5.0+.
- **Connessione USB (`adb reverse`) e Wi-Fi locale (LAN)**: entrambe le modalità sono supportate e documentate nell'MVP, incluso il caso dell'emulatore Android collegato via `adb reverse` o tramite rete virtuale verso l'host macOS (`10.0.2.2` / IP LAN).
- **Politica Internet / Offline**: tutte le funzionalità dell'MVP operano **offline** e **nessun dato esce dalla rete locale**, con le sole eccezioni del **Meteo** (opzionale e disattivabile, mediato dall'agent desktop) e, nel futuro Backlog post-MVP, dei moduli **Cursor** (Cloud Agents API) e **Grok Bot** (lancio routine via webhook + apertura app), che saranno accesi di default ma sempre disattivabili dalle impostazioni.
- **Sicurezza dei Comandi e degli Eseguibili Esterni**: ogni comando da terminale o eseguibile esterno (così come `Sospendi`, `Riavvia`, `Spegni il Mac` e `Termina` processo) **chiede sempre conferma (tocco per armare, poi conferma entro 30 s)** tramite challenge/lease monouso emessa dal server.

---

## Sincronizzazione con Upstream (`ersinkoc/phonebox`)

Per configurare il remote `upstream` e sincronizzare periodicamente questo repository con [`ersinkoc/phonebox`](https://github.com/ersinkoc/phonebox) preservando la storia Git:

```bash
git remote add upstream https://github.com/ersinkoc/phonebox.git
git fetch upstream --tags
```

La procedura passo-passo per aggiornare il fork e verificare i controlli è documentata in [`docs/UPSTREAM_SYNC.md`](docs/UPSTREAM_SYNC.md).

---

## Come Compilare e Provare su macOS (Agent Desktop + Emulatore Android)

### Prerequisiti su macOS
1. **.NET 10 SDK**: installabile tramite Homebrew (`brew install --cask dotnet-sdk`) o dal sito ufficiale Microsoft (`dotnet --version` deve riportare `10.0.x`).
2. **JDK 17** (o JDK 17–21) per la build Gradle Android (`brew install openjdk@17`).
3. **Android SDK Platform 35, Build-Tools e Android Emulator**: installabili tramite **Android Studio** (*SDK Manager* e *Virtual Device Manager*) oppure `sdkmanager` (`brew install --cask android-commandlinetools`), assicurandosi che `adb` ed `emulator` siano nel `PATH` (di default in `~/Library/Android/sdk/platform-tools` e `~/Library/Android/sdk/emulator`).
4. **Python 3** (per l'anteprima rapida nel browser e gli script di verifica).

---

### 1. Compilare e Avviare l'Agent Desktop (`.NET 10`) su macOS

Dalla radice del repository:

```bash
# Esegui i test unitari dell'agent desktop
dotnet test agent/PhoneBox.Agent.Tests

# Avvia l'agent desktop direttamente da sorgente su macOS
dotnet run --project agent/PhoneBox.Agent -f net10.0
```

Quando l'agent si avvia:
- L'interfaccia delle **Impostazioni e l'Editor del Layout** sono accessibili su: <http://127.0.0.1:8765>
- Sulla barra dei menu di macOS compare l'icona di PhoneBox.

#### Creazione del bundle `PhoneBox.app` e del `.dmg` per macOS Apple Silicon (`osx-arm64`)
Per generare il pacchetto `.dmg` pronto all'uso (`PhoneBox.app` autocontenuto per **Apple Silicon `osx-arm64`**, senza bisogno del runtime .NET installato):

```bash
# Compila per macOS Apple Silicon (osx-arm64, default su Mac M1/M2/M3/M4)
./scripts/build.sh osx-arm64

# (Opzionale: per compilare anche il target Intel osx-x64)
./scripts/build.sh osx-x64
```
Il file risultante viene salvato in `dist/PhoneBox-0.11.2-osx-arm64.dmg`.

---

### 2. Compilare l'App Android (`Kotlin + WebView`, `minSdk = 21`)

Imposta `ANDROID_HOME` (su macOS solitamente `export ANDROID_HOME="$HOME/Library/Android/sdk"`) ed esegui:

```bash
cd android
./gradlew lintDebug assembleDebug testDebugUnitTest
```

L'APK di debug viene generato in:
```text
android/app/build/outputs/apk/debug/app-debug.apk
```

---

### 3. Avviare l'Emulatore Android su macOS e Installare l'APK

Puoi avviare un dispositivo virtuale Android sia da **Android Studio** (*Tools → Device Manager → Play*) sia da **riga di comando**:

```bash
# 1. Elenca gli AVD (Android Virtual Devices) configurati sul Mac
"$HOME/Library/Android/sdk/emulator/emulator" -list-avds

# 2. Avvia l'emulatore desiderato in background
"$HOME/Library/Android/sdk/emulator/emulator" -avd <NOME_AVD> &

# 3. Attendi che l'emulatore sia rilevato da adb come "device"
adb wait-for-device
adb devices

# 4. Installa l'APK appena compilato sull'emulatore
adb install -r android/app/build/outputs/apk/debug/app-debug.apk

# 5. Avvia l'app PhoneBox sull'emulatore
adb shell am start -n net.oxog.phonebox.deskpanel/.MainActivity
```

---

### 4. Collegare l'Emulatore Android (o un Telefono Fisico) all'Agent su macOS

Sono supportate entrambe le modalità di connessione offline:

#### Modalità A: Connessione via `adb reverse` (USB / Bridge ADB dell'Emulatore)
Questa è la modalità immediata sia per un telefono collegato con cavo USB (con *Debug USB* attivo) sia per l'**Emulatore Android**:
1. Con l'emulatore avviato (`adb devices` mostra `emulator-5554 device`) e l'agent desktop in esecuzione su macOS, l'agent rileva automaticamente il dispositivo tramite il server locale `adb`, scambia la chiave USB dedicata e imposta il tunnel `adb reverse` sulla porta locale.
2. Se hai più dispositivi o emulatori collegati, apri <http://127.0.0.1:8765>, vai in **Impostazioni → Connessione telefono → Telefono da usare** e seleziona `emulator-5554` (o il seriale del telefono).
3. Il pannello sull'emulatore si connette automaticamente in locale e mostra le pagine configurate.

#### Modalità B: Connessione via Wi-Fi Locale / Rete Host dell'Emulatore
Per testare la connessione di rete locale (HTTPS con certificato TLS sottoposto a pinning SHA-256 sulla porta `8766`) su un telefono in Wi-Fi o sull'**Emulatore Android** (che non ha una fotocamera fisica per inquadrare il QR code):
1. Apri le impostazioni dell'agent su macOS (<http://127.0.0.1:8765>).
2. Vai in **Generale → Wi-Fi & Tailscale**, attiva **Consenti al telefono di connettersi senza il cavo USB**, clicca **Salva** e poi **Riavvia per applicare**.
3. *(Solo per Emulatore Android se non usi l'IP LAN del Mac)*: nel campo degli indirizzi aggiuntivi o durante il collegamento dall'emulatore, ricorda che dall'interno dell'emulatore Android l'host macOS risponde all'indirizzo speciale **`10.0.2.2`** oltre che all'indirizzo IP LAN del Mac (es. `192.168.1.x`).
4. Clicca su **Associa un telefono via Wi-Fi** nelle impostazioni dell'agent sul Mac e **copia il link di associazione** mostrato sotto il codice QR.
5. Sull'emulatore Android (con appunti condivisi con il Mac, oppure incollando il link tramite `adb shell input text`), apri la schermata **Wi-Fi** dell'app PhoneBox e tocca **"Incolla un link di associazione"** (*Paste a pairing link*, introdotto nel commit upstream `46f72ad2`), verificando che il codice di controllo del certificato coincida.

---

### 5. Anteprima Rapida nel Browser (Senza Emulatore)

Per provare rapidamente il pannello e l'editor delle impostazioni con dati simulati usando solo Python 3:

```bash
python3 tools/demo-server.py
```
Apri quindi <http://127.0.0.1:8790/panel/> (pannello) oppure <http://127.0.0.1:8790/settings/> (impostazioni).

---

## Documentazione del Progetto

| Documento | Descrizione |
|---|---|
| [`ROADMAP.md`](ROADMAP.md) | Obiettivi dell'MVP (macOS, Emulatore Android, offline-first, meteo opzionale con switch, azioni rapide, media, Pomodoro, processi, schermata Licenze) e Backlog futuro (Cursor Cloud Agents API, Grok Bot) |
| [`docs/ANALISI_FORK.md`](docs/ANALISI_FORK.md) | Analisi tecnica di cosa è già presente nel commit upstream `46f72ad2` (`v0.11.2` + 2 commit), cosa manca per l'MVP e audit riga per riga di file locali, token e chiamate Internet |
| [`docs/SICUREZZA.md`](docs/SICUREZZA.md) | Specifica del log di sicurezza JSONL (`security-rejections.jsonl`), rotazione, anti-injection e lista dichiarata di domini, endpoint, dati inviati e toggle |
| [`docs/UPSTREAM_SYNC.md`](docs/UPSTREAM_SYNC.md) | Istruzioni per configurare il remote `upstream` e sincronizzarsi con `ersinkoc/phonebox` |
| [`NOTICE`](NOTICE) | Avvisi di copyright (`Ersin KOÇ` e `Mario Alberto D'Arrigo`) e piano di inclusione nelle build APK e desktop |
| [`LICENSE`](LICENSE) | Licenza MIT originale |
| [`docs/SETUP.md`](docs/SETUP.md) | Guida storica upstream a installazione e connessioni |
| [`docs/DEVELOPMENT.md`](docs/DEVELOPMENT.md) | Architettura storica upstream, script di build e test |
| [`PRIVACY.md`](PRIVACY.md) | Documentazione storica upstream sulle connessioni e sui dati letti |

---

## Licenza e Copyright

Distribuito sotto **Licenza MIT**. Consulta [`LICENSE`](LICENSE) e [`NOTICE`](NOTICE) per i dettagli completi:
- Copyright originale upstream: `Copyright (c) 2026 Ersin KOÇ` (<https://github.com/ersinkoc/phonebox>)
- Contributi e personalizzazioni del fork: `Copyright (c) 2026 Mario Alberto D'Arrigo`
