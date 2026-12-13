# Sincronizzazione con il Repository Upstream (`ersinkoc/phonebox`)

Questo documento descrive come configurare il remote `upstream` e mantenere questo fork sincronizzato con il repository originale [`ersinkoc/phonebox`](https://github.com/ersinkoc/phonebox), preservando la storia Git e le personalizzazioni locali.

---

## 1. Configurazione del Remote `upstream`

Dopo aver clonato questo repository sul tuo Mac, aggiungi il repository originale come remote denominato `upstream`:

```bash
# Verifica i remote attualmente configurati
git remote -v

# Aggiungi il remote upstream (se non già presente)
git remote add upstream https://github.com/ersinkoc/phonebox.git

# Scarica tutti i branch e i tag da upstream (incluso v0.11.2)
git fetch upstream --tags
```

Puoi verificare che il tag `v0.11.2` e il branch `upstream/main` siano presenti localmente con:

```bash
git tag -l "v0.11.*"
git log --oneline -n 5 upstream/main
```

---

## 2. Flusso di Sincronizzazione Periodica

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
   # Per sincronizzarsi a una release specifica (consigliato):
   git merge v0.11.2

   # Oppure per portare gli ultimi commit di upstream/main:
   git merge upstream/main
   ```

4. **Gestione di eventuali conflitti**:
   - Mantieni intatto il file `LICENSE` con l'avviso originale `Copyright (c) 2026 Ersin KOÇ`.
   - Conserva il file `NOTICE`, la `ROADMAP.md` italiana e i documenti specifici del fork (`docs/UPSTREAM_SYNC.md`, `docs/ANALISI_FORK.md`).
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
   Apri quindi una Pull Request verso `main` e attendi il completamento dei controlli GitHub Actions prima della revisione.
