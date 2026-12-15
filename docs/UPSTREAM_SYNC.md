# Sincronizzazione con il Repository Upstream (`ersinkoc/phonebox`)

Questo documento descrive come configurare il remote `upstream` e mantenere questo fork sincronizzato con il repository originale [`ersinkoc/phonebox`](https://github.com/ersinkoc/phonebox), preservando la storia Git e le personalizzazioni locali.

---

## 1. Versione e Commit Upstream Importati

L'importazione iniziale del fork è stata effettuata da `upstream/main` al commit **`46f72ad2d6a7ddf9514c988037e67589b6cc795b`**, che corrisponde al tag **`v0.11.2`** (`1296f89eeb2fc1136b3eaf543f09d3a765387662`) più i 2 commit successivi su `upstream/main`:
1. `e976075af1a72860edbd9d717448c79030abf5f8` — *"Scoop and winget manifests for 0.11.2"*
2. `46f72ad2d6a7ddf9514c988037e67589b6cc795b` — *"Pairing without a camera: paste a pairing link (#988) (#1667)"*

**Motivazione della scelta**: il commit `46f72ad2d6a7ddf9514c988037e67589b6cc795b` aggiunge nell'app Android (`PairingClipboard.kt` e `MainActivity.kt`) il pulsante **"Incolla un link di associazione"** (*Paste a pairing link*), fondamentale per effettuare il pairing Wi-Fi su un **Emulatore Android** (che non dispone di fotocamera per inquadrare il QR code) senza dover modificare i metadati di versione (`0.11.2`).

---

## 2. Configurazione del Remote `upstream`

Dopo aver clonato questo repository sul tuo Mac, aggiungi il repository originale come remote denominato `upstream`:

```bash
# Verifica i remote attualmente configurati
git remote -v

# Aggiungi il remote upstream (se non già presente)
git remote add upstream https://github.com/ersinkoc/phonebox.git

# Scarica tutti i branch e i tag da upstream (incluso v0.11.2)
git fetch upstream --tags
```

Puoi verificare il tag `v0.11.2` e il commit `46f72ad2` importato da `upstream/main` con:

```bash
git rev-parse v0.11.2^{commit}
# -> 1296f89eeb2fc1136b3eaf543f09d3a765387662

git log --oneline v0.11.2..46f72ad2d6a7ddf9514c988037e67589b6cc795b
# -> 46f72ad2 Pairing without a camera: paste a pairing link (#988) (#1667)
# -> e976075a Scoop and winget manifests for 0.11.2
```

---

## 3. Flusso di Sincronizzazione Periodica

Per integrare nuovi commit o release provenienti da `ersinkoc/phonebox` senza mai fare push diretti su `main`:

1. **Aggiorna i riferimenti remoti**:
   ```bash
   git fetch origin
   git fetch upstream --tags
   ```

2. **Crea un branch dedicato di sincronizzazione a partire da `main`**:
   ```bash
   git checkout main
   git pull origin main
   git checkout -b sync/upstream-<versione-o-data>
   ```

3. **Esegui il merge dal tag o da `upstream/main` preservando la storia Git**:
   ```bash
   # Per sincronizzarsi a un tag di release:
   git merge v0.11.2

   # Oppure per portare un commit specifico di upstream/main:
   git merge upstream/main
   ```

4. **Gestione di eventuali conflitti**:
   - Mantieni intatto il file `LICENSE` con l'avviso originale `Copyright (c) 2026 Ersin KOÇ`.
   - Conserva il file `NOTICE`, la `ROADMAP.md` italiana nella radice (tenendo la roadmap upstream separata in `docs/ROADMAP-upstream.md`) e i documenti specifici del fork (`docs/UPSTREAM_SYNC.md`, `docs/ANALISI_FORK.md`).
   - Nel `README.md`, assicurati che il blocco iniziale di selezione lingua (`<h1 align="center">PhoneBox</h1>` seguito dal `<p align="center">` con i link ai 24 file `docs/README.*.md`) e i contatori del catalogo (`**163 widgets**`, `**33 templates**` o i nuovi numeri aggiornati da `agent/PhoneBox.Agent/widgets.json` e `templates.json`) restino allineati affinché `python3 tools/check-release.py` passi.

5. **Verifica locale prima di aprire la Pull Request**:
   ```bash
   # 1. Controllo metadati, catalogo widget/modelli e traduzioni
   python3 tools/check-release.py

   # 2. Compilazione e test unitari dell'agent desktop (.NET 10)
   dotnet test agent/PhoneBox.Agent.Tests

   # 3. Compilazione e test unitari dell'app Android (Kotlin + WebView)
   cd android && ./gradlew lintDebug assembleDebug testDebugUnitTest
   ```

6. **Push del branch e apertura della Pull Request**:
   ```bash
   git push -u origin sync/upstream-<versione-o-data>
   ```
   Apri quindi una Pull Request verso `main` per la revisione.
