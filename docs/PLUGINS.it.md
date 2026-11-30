# Scrivere plugin per PadNook

*[Read in English](PLUGINS.md)*

Un plugin aggiunge a PadNook **azioni** (quello che fa un tasto quando lo premi) e **sorgenti** (valori in tempo reale mostrati sui tasti *Dinamico*). Puoi scriverlo in qualsiasi linguaggio: PowerShell, Python, Node, C#, Go… PadNook si limita ad avviare un programma e a parlarci con del testo.

Ci sono due tipi di plugin, e un plugin può usarli entrambi:

| | Plugin a script | Plugin a servizio |
|---|---|---|
| Come funziona | Un programma parte a ogni pressione (o ogni tot secondi per una sorgente) e si chiude | Un programma parte insieme a PadNook e resta acceso |
| Adatto per | Azioni semplici, valori che cambiano lentamente | Valori in tempo reale, collegamenti ad app o API web, stato |
| Come parla con PadNook | Argomenti in ingresso, una riga in uscita | Righe JSON su stdin/stdout |

- [Dove stanno i plugin](#dove-stanno-i-plugin)
- [plugin.json](#pluginjson)
- [Plugin a script](#plugin-a-script)
- [Plugin a servizio](#plugin-a-servizio)
- [Il protocollo](#il-protocollo)
- [Esempi](#esempi)
- [Distribuzione: il file .pdk](#distribuzione-il-file-pdk)
- [Sicurezza](#sicurezza)

## Dove stanno i plugin

Ogni cartella in `%APPDATA%\PadNook\plugins` che contiene un `plugin.json` è un plugin. PadNook crea quella cartella con una breve guida (`PLUGIN.md`) e un esempio funzionante (`esempio`).

Mentre sviluppi, modifica i file lì dentro e ricarica: icona di PadNook → *Plugin → Ricarica plugin*, oppure nell'editor *Servizi → Plugin → ↻ Ricarica*.

Gli utenti installano i plugin finiti da un solo [file `.pdk`](#distribuzione-il-file-pdk).

## plugin.json

```json
{
  "id": "mio-plugin",
  "name": "Il mio plugin",
  "version": "1.0.0",
  "author": "Io",
  "description": "Cosa fa",
  "protocol": 1,
  "service": { "file": "python", "args": ["main.py"] },
  "settings": [],
  "actions": [],
  "sources": []
}
```

- `id`: unico, da 1 a 64 caratteri tra lettere, numeri, `.`, `_`, `-`. Una volta installato è anche il nome della cartella.
- `name`, `version`, `author`, `description`: compaiono nell'editor e nella conferma di installazione.
- `protocol`: la versione del protocollo usata dal servizio. Oggi è `1`.
- `service`: solo per i [plugin a servizio](#plugin-a-servizio).
- `settings`: impostazioni del plugin, mostrate nella sua scheda (*Servizi → Plugin*).
- `actions`, `sources`: quello che il plugin aggiunge.
- Il file può contenere commenti `//`.

### Campi

Le azioni hanno dei `fields`: i valori che l'utente compila quando assegna l'azione a un tasto. Le `settings` usano lo stesso formato.

```json
"fields": [
  { "id": "nome",   "label": "Nome",          "type": "text", "default": "Mondo", "placeholder": "Chi?" },
  { "id": "volte",  "label": "Quante volte",  "type": "number", "default": 1, "min": 1, "max": 10 },
  { "id": "forte",  "label": "Ad alta voce",  "type": "checkbox", "default": false },
  { "id": "lingua", "label": "Lingua",        "type": "select", "default": "it",
    "options": [["it", "Italiano"], ["en", "Inglese"]] },
  { "id": "note",   "label": "Note",          "type": "textarea" },
  { "id": "suono",  "label": "File audio",    "type": "file" }
]
```

Tipi: `text` (predefinito), `textarea`, `number`, `checkbox`, `select`, `file`. Un `select` elenca le opzioni come coppie `[valore, etichetta]`.

Nelle `settings` puoi aggiungere `"secret": true` (per token e password). PadNook salva i valori segreti cifrati con DPAPI di Windows, mai in chiaro, e l'editor non li mostra più.

## Plugin a script

Un'azione o una sorgente con un blocco `run` è uno script: PadNook avvia il programma, gli passa i valori e lo lascia chiudere.

```json
"actions": [
  {
    "id": "saluta",
    "name": "Saluta",
    "fields": [{ "id": "nome", "label": "Nome", "type": "text", "default": "Mondo" }],
    "run": {
      "file": "powershell.exe",
      "args": ["-NoProfile", "-ExecutionPolicy", "Bypass", "-File", "saluta.ps1", "-Nome", "{nome}"],
      "hidden": true,
      "wait": false,
      "timeoutSec": 30
    }
  }
],
"sources": [
  {
    "id": "disco",
    "name": "Spazio libero su C:",
    "intervalSec": 60,
    "run": { "file": "powershell.exe", "args": ["-NoProfile", "-ExecutionPolicy", "Bypass", "-File", "disco.ps1"] }
  }
]
```

- `file`: il programma. Un percorso relativo viene cercato prima nella cartella del plugin, poi nel `PATH` (`powershell.exe`, `python`, `node`…).
- `args`: un argomento per elemento, quindi spazi e virgolette non sono un problema. `{id-campo}` diventa il valore del campo; `{pluginDir}` la cartella del plugin.
- `hidden` (predefinito `true`): nasconde la finestra della console.
- `wait` (predefinito `false`): aspetta che il programma finisca; un codice di uscita diverso da 0 mostra un errore sul tasto. `timeoutSec` limita l'attesa (predefinito 30, massimo 600).
- Ogni campo è anche una variabile d'ambiente, `PADNOOK_<ID>` (per esempio `PADNOOK_NOME`), insieme a `PADNOOK_PLUGIN_DIR` e `PADNOOK_VERSION`.
- La cartella di lavoro è quella del plugin.

### Output delle sorgenti

Una sorgente viene eseguita ogni `intervalSec` secondi (predefinito 10) finché un tasto la mostra, con un limite di 15 secondi (`timeoutSec`, massimo 120). Stampa una riga di testo (`23 GB`) oppure un oggetto JSON su una riga:

```json
{ "text": "23 GB", "value": 23, "state": true, "sub": "liberi su 500 GB", "icon": "💾" }
```

| Campo | A cosa serve |
|---|---|
| `text` | Il testo sul tasto (`{text}` nell'etichetta) |
| `value` | Un numero per le regole «maggiore di» / «minore di», e `{value}` |
| `state` | Vero/falso per le regole «è attivo» / «non è attivo» |
| `sub` | Testo secondario (`{sub}`) |
| `icon` | Un'emoji mostrata se il tasto usa l'icona della sorgente |

Se `text` è un numero (anche con `%` finale), viene usato anche come `value`.

Le sorgenti funzionano anche con **condizioni** e **automazioni**: un valore del plugin può cambiare l'aspetto di un tasto o avviare altre azioni senza lavoro in più.

## Plugin a servizio

Aggiungi un blocco `service` e togli `run` dalle azioni e dalle sorgenti che deve gestire il servizio:

```json
{
  "id": "contatore",
  "name": "Contatore",
  "version": "1.0.0",
  "protocol": 1,
  "service": { "file": "python", "args": ["main.py"] },
  "settings": [
    { "id": "passo", "label": "Quanto aggiungere", "type": "number", "default": 1 },
    { "id": "token", "label": "Token API", "type": "text", "secret": true }
  ],
  "actions": [
    { "id": "piu", "name": "Aggiungi" },
    { "id": "azzera", "name": "Azzera", "wait": true, "timeoutSec": 10 }
  ],
  "sources": [{ "id": "valore", "name": "Valore del contatore" }]
}
```

- `service.file` e `service.args` funzionano come `run.file` e `run.args`. Cartella di lavoro e variabili d'ambiente sono le stesse, più `PADNOOK_PROTOCOL`.
- PadNook avvia il servizio all'apertura, quando il plugin viene attivato e dopo una ricarica.
- Se il servizio si chiude da solo, PadNook lo riavvia dopo 1 s, poi 5 s, poi 30 s. Dopo 5 chiusure in 10 minuti si ferma, e la scheda del plugin mostra l'ultimo errore con il pulsante **Riavvia**.
- Il servizio gira dentro un Job Object di Windows: se PadNook si chiude o va in crash, si chiude anche il servizio. Niente processi orfani.
- Un'azione senza `run` viene mandata al servizio. Con `"wait": true` il tasto aspetta il `result` del servizio (al massimo `timeoutSec`, predefinito 30) e ne mostra l'errore; altrimenti il tasto non aspetta.
- Una sorgente senza `run` cambia solo quando il servizio manda `set`.

## Il protocollo

Il servizio legge **stdin** e scrive **stdout**, un oggetto JSON per riga, in UTF-8. Quello che scrive su **stderr** finisce nel log di PadNook. Niente porte di rete, niente avvisi del firewall, e nessun altro programma può fingersi il tuo plugin.

**Svuota il buffer (flush) dopo ogni riga**, altrimenti PadNook riceve i messaggi in ritardo.

### Da PadNook al plugin

| Messaggio | Quando |
|---|---|
| `{"t":"hello","protocol":1,"padnook":"1.20.0","lang":"it","pluginDir":"C:\\…","settings":{…}}` | Subito dopo l'avvio |
| `{"t":"action","id":"a7","action":"piu","fields":{…}}` | È stato premuto un tasto con una tua azione |
| `{"t":"settings","settings":{…}}` | L'utente ha salvato le impostazioni del plugin |
| `{"t":"visible","sources":["valore"]}` | Quali tue sorgenti sono mostrate sui tasti (all'avvio e quando cambia) |
| `{"t":"bye"}` | PadNook si chiude o ricarica i plugin: esci entro 3 secondi |

- `settings` contiene tutte le impostazioni, segreti compresi (già decifrati).
- `lang` è la lingua dell'interfaccia di PadNook (`it` o `en`), se vuoi tradurre i tuoi testi.
- `visible` serve a risparmiare lavoro: se nessun tasto mostra una sorgente, puoi smettere di aggiornarla.
- Dopo `bye`, PadNook aspetta 3 secondi e poi chiude il processo.

### Dal plugin a PadNook

| Messaggio | A cosa serve |
|---|---|
| `{"t":"set","source":"valore","text":"12","value":12,"state":true,"sub":"…","icon":"🔢"}` | Aggiorna una sorgente (stessi campi dell'[output delle sorgenti](#output-delle-sorgenti)) |
| `{"t":"result","id":"a7","ok":false,"error":"Spotify non è aperto"}` | Esito di un'azione, tramite il suo `id` (serve solo per le azioni con `wait`) |
| `{"t":"log","level":"info","msg":"Connesso"}` | Una riga nel log di PadNook (`level` è testo libero, per esempio `info` o `error`) |
| `{"t":"ready"}` | Facoltativo, finisce solo nel log |

### Limiti

- Le righe più lunghe di 64 KB vengono scartate.
- Gli aggiornamenti della stessa sorgente vengono raggruppati: ai tasti arrivano al massimo circa 20 al secondo, sempre l'ultimo.
- Le righe che non sono JSON valido vengono ignorate.

## Esempi

I tre esempi realizzano il manifest `contatore` qui sopra.

### Python (`main.py`)

```python
import json, sys

count, step = 0, 1

def send(msg):
    print(json.dumps(msg), flush=True)

def show():
    send({"t": "set", "source": "valore", "text": str(count), "value": count})

for line in sys.stdin:
    msg = json.loads(line)
    if msg["t"] in ("hello", "settings"):
        step = int(msg["settings"].get("passo") or 1)
        show()
    elif msg["t"] == "action":
        if msg["action"] == "piu":
            count += step
        elif msg["action"] == "azzera":
            count = 0
            send({"t": "result", "id": msg["id"], "ok": True})
        show()
    elif msg["t"] == "bye":
        break
```

PadNook imposta già `PYTHONUTF8`, `PYTHONIOENCODING=utf-8` e `PYTHONUNBUFFERED`.

### Node.js (`main.js`, con `"service": { "file": "node", "args": ["main.js"] }`)

```js
const rl = require('readline').createInterface({ input: process.stdin });
let count = 0, step = 1;
const send = (m) => process.stdout.write(JSON.stringify(m) + '\n');
const show = () => send({ t: 'set', source: 'valore', text: String(count), value: count });

rl.on('line', (line) => {
  const m = JSON.parse(line);
  if (m.t === 'hello' || m.t === 'settings') {
    step = Number(m.settings.passo) || 1;
    show();
  } else if (m.t === 'action') {
    if (m.action === 'piu') count += step;
    if (m.action === 'azzera') {
      count = 0;
      send({ t: 'result', id: m.id, ok: true });
    }
    show();
  } else if (m.t === 'bye') process.exit(0);
});
```

### PowerShell (`contatore.ps1`)

PowerShell c'è su ogni PC Windows, quindi all'utente non serve installare niente. Usa `"service": { "file": "powershell.exe", "args": ["-NoProfile", "-ExecutionPolicy", "Bypass", "-File", "contatore.ps1"] }`.

```powershell
[Console]::InputEncoding = [Text.Encoding]::UTF8
[Console]::OutputEncoding = [Text.Encoding]::UTF8
$count = 0; $step = 1
function Send($m) { [Console]::Out.WriteLine(($m | ConvertTo-Json -Compress)); [Console]::Out.Flush() }

while ($null -ne ($line = [Console]::In.ReadLine())) {
  $m = $line | ConvertFrom-Json
  switch ($m.t) {
    { $_ -in 'hello', 'settings' } { if ($m.settings.passo) { $step = [int]$m.settings.passo } }
    'action' {
      if ($m.action -eq 'piu') { $count += $step }
      if ($m.action -eq 'azzera') { $count = 0; Send @{ t = 'result'; id = $m.id; ok = $true } }
    }
    'bye' { exit }
  }
  Send @{ t = 'set'; source = 'valore'; text = "$count"; value = $count }
}
```

Se lo script contiene lettere accentate o emoji, salvalo in **UTF-8 con BOM**: Windows PowerShell 5 legge i file senza BOM con la vecchia codifica di Windows.

## Distribuzione: il file .pdk

Un file `.pdk` è un archivio ZIP rinominato. Metti `plugin.json` nella radice, oppure comprimi tutta la cartella del plugin (va bene anche una sola cartella in cima con `plugin.json` dentro):

```powershell
Compress-Archive -Path .\contatore\* -DestinationPath contatore.zip
Rename-Item contatore.zip contatore.pdk
```

L'utente lo installa trascinandolo sull'editor (*Servizi → Plugin*), con **Installa plugin…** nella stessa pagina, oppure dall'icona di PadNook (*Plugin → Installa plugin…*). Prima di installare, PadNook mostra nome, autore, versione, i programmi che il plugin può avviare e un avviso di sicurezza.

- Se è già installato un plugin con lo stesso `id`, viene **aggiornato**: le impostazioni dell'utente restano e la vecchia cartella va nel Cestino.
- **Disinstalla** sposta la cartella nel Cestino ed elimina impostazioni e segreti del plugin.
- Limiti: 50 MB per file, 200 MB una volta estratto, 2000 file. I percorsi che escono dalla cartella del plugin (`..`, percorsi assoluti) vengono rifiutati.
- Anche i plugin a script si possono distribuire come `.pdk`.

Non includere un intero runtime se non serve. Se il plugin richiede Python o Node, scrivilo nel README: quando il programma non è installato PadNook mostra un errore chiaro.

## Sicurezza

Un plugin è un programma come gli altri: può fare tutto quello che l'utente può fare sul PC. PadNook controlla il formato del pacchetto, non quello che fa il codice. Installa solo plugin di persone di cui ti fidi, e pubblica il codice sorgente dei tuoi plugin così altri possono controllarlo.

Le impostazioni del plugin restano sul PC; quelle segrete sono cifrate con l'account Windows dell'utente.
