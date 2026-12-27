# Novità

## Prossima versione

- Windows: versione portatile, `PadNook-Portable.zip`. Se accanto a `PadNook.exe` c'è una cartella `data`,
  tasti, impostazioni, immagini e plugin restano lì e PadNook non chiede di essere installato

English:

- Windows: portable version, `PadNook-Portable.zip`. With a `data` folder next to `PadNook.exe`, keys,
  settings, images and plugins stay there and PadNook does not ask to be installed

## 2.2.0

- Workspace: un tasto apre insieme più programmi, siti, file e cartelle; l'elenco si può catturare da ciò
  che è aperto sul PC, con la posizione delle finestre (Windows)
- Monitor del PC (Windows): uso e temperatura della GPU, memoria video, rete, spazio su disco, temperatura
  della CPU da HWiNFO e grafico dell'ultimo minuto sul tasto
- Font dei tasti: dieci inclusi più quelli del PC, per profilo, pagina o singolo tasto
- Windows: chi ha PadNook 1.x (C#) passa a questa versione con l'aggiornamento automatico, con tasti,
  impostazioni, immagini, plugin, dispositivi associati e porta
- Gli aggiornamenti arrivano dalla repo principale, `AgaresFX/PadNook`
- Windows: la regola del firewall viene chiesta prima di aprire la porta, e toglie i blocchi che Windows aveva
  creato per PadNook e che impedivano al telefono di collegarsi

English:

- Workspaces: one key opens several programs, sites, files and folders together; the list can be captured
  from what is open on the PC, with the window positions (Windows)
- PC monitor (Windows): GPU usage and temperature, video memory, network, disk space, CPU temperature from
  HWiNFO and a graph of the last minute on the key
- Key fonts: ten included plus the ones on the PC, per profile, page or single key
- Windows: PadNook 1.x (C#) moves to this version through the automatic update, with keys, settings,
  images, plugins, paired devices and port
- Updates come from the main repository, `AgaresFX/PadNook`
- Windows: the firewall rule is requested before the port is opened, and removes the blocks Windows had
  created for PadNook, which kept the phone from connecting

## 2.1.0

- Aggiornamenti: quando esce una nuova versione si apre una finestra con le novità e i pulsanti
  Salta questa versione, Più tardi e Aggiorna ora; download e verifica si vedono nella finestra
- Windows: `PadNook-Setup.exe`, un solo file da scaricare e aprire per installare PadNook
- Windows: l'installazione è una finestra con la cartella, cosa viene creato e i pulsanti Installa,
  Annulla e Avvia senza installare, al posto della domanda Sì/No/Annulla
- All'avvio con il sistema PadNook resta nell'area di notifica senza aprire la finestra di associazione

## 2.0.1

- Windows: la domanda di installazione funziona. Sì installa, No avvia senza installare, Annulla esce;
  prima Sì chiudeva PadNook senza installarlo.

## 2.0.0

Prima release pubblica dell'edizione Rust. Su Windows fa quello che fa PadNook 1.21 (C#), e funziona
anche su macOS e Linux.

### Aggiunto rispetto alla versione di prova 0.1.0

- Twitch: accesso, marker, clip, titolo e categoria, pubblicità, chat, annunci, shoutout, raid, modalità
  della chat, sondaggi e pronostici; valori dal vivo; eventi (follow, sub, cheer, raid, punti canale) che
  possono far lampeggiare un tasto o eseguire un'azione
- Streamlabs: avvisi delle donazioni, totale e le stesse regole sugli eventi; Streamlabs Desktop tramite
  pipe o WebSocket
- Discord: microfono, audio, volumi di ingresso e uscita e canali vocali tramite l'RPC locale
- Lightroom Classic: il plugin di PadNook (si installa dall'editor), comandi di sviluppo, slider e valori dal vivo
- Soundboard: suona sulle casse del PC o nel microfono tramite VB-CABLE, con ascolto e passthrough;
  VB-CABLE si installa dall'editor
- Plugin: azioni e sorgenti a script, plugin sempre accesi (JSON su stdin/stdout), pacchetti `.pdk`,
  impostazioni con credenziali cifrate, attiva/disattiva, disinstallazione nel Cestino
- Ricerca online delle immagini per i tasti: Iconify, Wikimedia Commons e Openverse (foto e GIF)
- Installazione su Windows: solo per l'utente in `%LOCALAPPDATA%\Programs\PadNook-rs`, collegamento nel
  menu Start, voce in Impostazioni → App e `--uninstall`
- Aggiornamenti dalle release di GitHub, controllati con SHA256SUMS; su macOS e Linux il menu apre la
  pagina della release
- Server MCP per Claude, con copia di sicurezza prima di ogni modifica e annulla
- Traduzione inglese di tutti i nuovi messaggi

### Compatibilità

- Profili e impostazioni del PadNook classico vengono copiati al primo avvio e funzionano senza modifiche.
- Cartella dei dati, regola del firewall, avvio automatico e cartella di installazione sono separati da
  quelli del PadNook classico.
