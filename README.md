# PadNook

PadNook trasforma un telefono o un tablet in una pulsantiera per il computer: tocchi un tasto e il PC
esegue una scorciatoia, apre un programma, spegne il microfono, cambia scena in OBS o crea una clip su
Twitch. I tasti possono anche mostrare valori dal vivo, come gli spettatori, il carico della CPU o
l'esposizione della foto aperta in Lightroom.

Funziona su Windows, macOS e Linux. Dalla 2.0 è scritto in Rust; il codice della versione C# (fino alla
1.21) è nel branch [legacy-csharp](../../tree/legacy-csharp).

[English](#english) · [Novità](CHANGELOG.md)

## Scaricare e installare

Dall'[ultima release](../../releases/latest):

| Sistema | File | Come si installa |
|---|---|---|
| Windows 10 e 11 | `PadNook-Setup.exe` | Aprilo e premi Installa. PadNook va in `%LOCALAPPDATA%\Programs\PadNook-rs` e si aggiorna da solo |
| macOS 12 o successivo | `PadNook-rs-mac.dmg` | Aprilo e trascina PadNook nella cartella Applicazioni. La prima volta: clic destro sull'app → Apri |
| Ubuntu 24.04+, Debian 13, Mint 22 | `padnook-rs_<versione>_amd64.deb` (`_arm64.deb` sui PC ARM) | Doppio clic, oppure `sudo apt install ./padnook-rs_*.deb` |
| Fedora 43 o successivo | `padnook-rs-<versione>-1.x86_64.rpm` (`.aarch64.rpm` sui PC ARM) | Doppio clic, oppure `sudo dnf install ./padnook-rs-*.rpm` |

Su Windows PadNook si installa solo per il tuo utente, in `%LOCALAPPDATA%\Programs\PadNook-rs`, senza
permessi di amministratore. Crea il collegamento nel menu Start e la voce in Impostazioni → App per
disinstallarlo, e si avvia con Windows.

La copia installata controlla su GitHub ogni 6 ore se c'è una versione nuova. Quando esce, il menu
dell'icona mostra *Aggiorna alla versione…*: PadNook la scarica, ne controlla lo SHA-256 e si riavvia.
Su macOS e Linux la stessa voce apre la pagina della release.

Il telefono o il tablet deve essere sulla stessa rete Wi-Fi del computer. Apri l'indirizzo mostrato da
PadNook (o inquadra il QR code) e aggiungi la pagina alla schermata Home.

## Se hai PadNook 1.x

Su Windows accetta l'aggiornamento proposto da PadNook: tasti, impostazioni, immagini, plugin e dispositivi
associati passano alla versione nuova, che tiene la stessa porta, quindi i telefoni si ricollegano da soli.
Windows chiede di nuovo il permesso per il firewall perché il programma cambia cartella. I dati vecchi
restano in `%APPDATA%\PadNook`.

Se invece installi la versione nuova da `PadNook-Setup.exe` accanto alla 1.x, i dati vengono copiati ma la
porta diventa la 8766: il telefono va collegato al nuovo indirizzo.

## Cosa fa

- Tasti, combinazioni, testo, mouse, tasti multimediali, programmi, siti, macro, timer, contatori e variabili
- Volume del PC, delle singole app e dei dispositivi; microfono; luminosità; spegnimento e sospensione
- OBS Studio, Streamlabs Desktop, Twitch (azioni, valori dal vivo, eventi della chat), avvisi di Streamlabs,
  voce di Discord, Lightroom Classic (comandi, slider, valori dal vivo)
- Soundboard sulle casse del PC o nel microfono tramite VB-CABLE
- Plugin a script e plugin sempre accesi (cartella `plugins`, guida in `PLUGIN.md`)
- Ricerca online delle immagini per i tasti (Iconify, Wikimedia Commons, Openverse)
- Server MCP, per creare e modificare i profili con Claude

Cosa funziona su ogni sistema: [PIATTAFORME.md](PIATTAFORME.md).

## Compilare

- Windows: `.\build.ps1` (servono rustup con la toolchain `stable-x86_64-pc-windows-gnullvm` e llvm-mingw
  in `%LOCALAPPDATA%`). L'exe e `WebView2Loader.dll` finiscono in `dist`.
- L'app del telefono e l'editor sono in `webapp` (React). `.\build.ps1 -SyncWeb` la ricompila in `web` prima
  dell'exe (serve Node.js).
- macOS: `bash build-mac.sh`. Linux: `bash build-linux.sh --deps` la prima volta, poi `bash build-linux.sh`
  (crea il .deb su Debian e Ubuntu, il .rpm su Fedora).
- Una release: `.\release.ps1 -Version 2.0.2 -NotesFile note.md`. Il tag avvia anche la compilazione per
  macOS e Linux, che aggiunge i pacchetti alla stessa release.

## Licenza

MIT, vedi [LICENSE](LICENSE). I crediti delle librerie usate sono in `assets/credits.txt`.

---

## English

PadNook turns a phone or tablet into a macro pad for the computer: tap a key and the PC runs a shortcut,
opens a program, mutes the microphone, switches an OBS scene or clips the stream on Twitch. Keys can also
show live values, like viewers, CPU load or the exposure of the photo open in Lightroom. It runs on
Windows, macOS and Linux. Since 2.0 it is written in Rust; the C# version (up to 1.21) is in the
[legacy-csharp](../../tree/legacy-csharp) branch.

From the [latest release](../../releases/latest):

- **Windows 10 and 11:** download `PadNook-Setup.exe`, open it and press Install.
  It installs for the current user in `%LOCALAPPDATA%\Programs\PadNook-rs`, with no administrator rights,
  and offers new versions from the icon menu.
- **macOS 12 or later:** open `PadNook-rs-mac.dmg` and drag PadNook to Applications. The first time,
  right-click the app and choose Open.
- **Ubuntu 24.04+, Debian 13, Mint 22:** `sudo apt install ./padnook-rs_*.deb` (amd64 or arm64).
- **Fedora 43 or later:** `sudo dnf install ./padnook-rs-*.rpm` (x86_64 or aarch64).

If you have PadNook 1.x on Windows, accept the update it offers: keys, settings, plugins and paired devices
move to the new version, and phones reconnect on the same port. Windows asks for the firewall permission again.
