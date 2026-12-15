<p align="center"><img src="../agent/PhoneBox.Agent/phonebox.ico" width="72" alt="Icona PhoneBox"></p>

<h1 align="center">PhoneBox</h1>

<p align="center">
  <a href="../README.md">English</a> ·
  <a href="README.tr.md">Türkçe</a> ·
  <a href="README.de.md">Deutsch</a> ·
  <a href="README.fr.md">Français</a> ·
  <a href="README.es.md">Español</a> ·
  <b>Italiano</b> ·
  <a href="README.pt.md">Português</a> ·
  <a href="README.pt-BR.md">Português (Brasil)</a> ·
  <a href="README.ro.md">Română</a> ·
  <a href="README.nl.md">Nederlands</a> ·
  <a href="README.pl.md">Polski</a> ·
  <a href="README.ru.md">Русский</a> ·
  <a href="README.el.md">Ελληνικά</a> ·
  <a href="README.vi.md">Tiếng Việt</a> ·
  <a href="README.zh.md">中文 (简体)</a> ·
  <a href="README.ja.md">日本語</a> ·
  <a href="README.ko.md">한국어</a> ·
  <a href="README.id.md">Bahasa Indonesia</a> ·
  <a href="README.th.md">ไทย</a> ·
  <a href="README.uk.md">Українська</a> ·
  <a href="README.hi.md">हिन्दी</a> ·
  <a href="README.cs.md">Čeština</a> ·
  <a href="README.ar.md">العربية</a> ·
  <a href="README.fa.md">فارسی</a> ·
  <a href="README.zh-Hant.md">中文（繁體）</a>
</p>

<p align="center"><b>Trasforma un vecchio smartphone Android 5.0+ (o un Emulatore Android) in un pannello da scrivania per il tuo Mac.</b><br>
Statistiche di sistema in tempo reale, azioni rapide, musica, Pomodoro e gestione processi via USB (<code>adb reverse</code>) o Wi-Fi locale.<br>
Funzionamento offline-first; accesso a internet ammesso solo per funzioni opzionali disattivabili con interruttore.</p>

<p align="center">
  <a href="../ROADMAP.md"><b>Roadmap</b></a> ·
  <a href="ANALISI_FORK.md"><b>Analisi del Fork</b></a> ·
  <a href="UPSTREAM_SYNC.md"><b>Sincronizzazione Upstream</b></a> ·
  <a href="../NOTICE"><b>Notice</b></a> ·
  <a href="../LICENSE"><b>Licenza MIT</b></a>
</p>

<p align="center"><img src="hero-0.6.png" width="900" alt="PhoneBox su tre telefoni"><br>
<sub>Layout di esempio con dati dimostrativi.</sub></p>

Consulta il [`README.md`](../README.md) principale (in italiano) per le istruzioni complete su:
- Configurazione del remote `upstream` e sincronizzazione con `MarioAlbertoDarrigo/LezioniPrivate` (importato da `upstream/main` al commit `46f72ad2d6a7ddf9514c988037e67589b6cc795b`, ovvero `v0.11.2` + 2 commit).
- Compilazione ed esecuzione dell'agent desktop (`.NET 10`) su **macOS** (`osx-arm64` e `osx-x64`).
- Compilazione dell'APK Android (`Kotlin + WebView`, `minSdk = 21`) e avvio dell'**Emulatore Android** su macOS.
- Collegamento tramite **USB (`adb reverse`)** e **Wi-Fi locale** (incluso `10.0.2.2` / IP LAN per l'emulatore).

## Documentazione

| Guida | Contenuto |
|---|---|
| [Roadmap del Fork](../ROADMAP.md) | Obiettivi MVP e Backlog (Cursor Cloud Agents API, Grok Bot, macro, call, notifiche) |
| [Analisi Tecnica del Fork](ANALISI_FORK.md) | Confronto MVP vs upstream (`46f72ad2`) e audit riga per riga di file locali, token e chiamate Internet |
| [Specifica di Sicurezza e Rete](SICUREZZA.md) | Schema del log `security-rejections.jsonl` e lista dichiarata di domini, endpoint, dati inviati e toggle |
| [Sincronizzazione Upstream](UPSTREAM_SYNC.md) | Configurazione remote `upstream` e flusso di aggiornamento Git |
| [Installazione e connessioni](SETUP.md) | Documento storico upstream: opzioni, USB, Wi-Fi, aggiornamenti |
| [Sviluppo](DEVELOPMENT.md) | Documento storico upstream: architettura, demo locale, build e test |
| [Privacy](../PRIVACY.md) | Documento storico upstream: connessioni in uscita e sicurezza |

## Licenza

[MIT](../LICENSE) · [NOTICE](../NOTICE)
