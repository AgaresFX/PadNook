# Writing PadNook plugins

*[Leggi in italiano](PLUGINS.it.md)*

A plugin adds **actions** (things a key does when pressed) and **sources** (live values shown on *Dynamic* keys) to PadNook. You can write it in any language: PowerShell, Python, Node, C#, Go… PadNook only starts a program and talks to it through text.

There are two kinds of plugin, and one plugin can mix both:

| | Script plugin | Service plugin |
|---|---|---|
| How it runs | A program starts on every key press (or every few seconds for a source) and exits | One program starts with PadNook and stays running |
| Good for | Simple actions, slow-changing values | Real-time values, connections to apps or web APIs, state |
| Talks to PadNook | Command-line arguments in, one line of output | JSON lines on stdin/stdout |

- [Where plugins live](#where-plugins-live)
- [plugin.json](#pluginjson)
- [Script plugins](#script-plugins)
- [Service plugins](#service-plugins)
- [The protocol](#the-protocol)
- [Examples](#examples)
- [Packaging: the .pdk file](#packaging-the-pdk-file)
- [Security](#security)

## Where plugins live

Every folder in `%APPDATA%\PadNook\plugins` that contains a `plugin.json` is a plugin. PadNook creates that folder with a short guide (`PLUGIN.md`) and a working example (`esempio`).

While you develop, edit the files in place and reload: tray icon → *Plugin → Reload plugins*, or in the editor *Services → Plugin → ↻ Reload*.

Users install finished plugins from a single [`.pdk` file](#packaging-the-pdk-file).

## plugin.json

```json
{
  "id": "my-plugin",
  "name": "My plugin",
  "version": "1.0.0",
  "author": "Me",
  "description": "What it does",
  "protocol": 1,
  "service": { "file": "python", "args": ["main.py"] },
  "settings": [],
  "actions": [],
  "sources": []
}
```

- `id`: unique, 1–64 characters, letters, digits, `.`, `_`, `-`. It is also the folder name once installed.
- `name`, `version`, `author`, `description`: shown in the editor and in the install confirmation.
- `protocol`: the protocol version your service speaks. Today it is `1`.
- `service`: only for [service plugins](#service-plugins).
- `settings`: plugin-wide settings, shown on the plugin's card (*Services → Plugin*).
- `actions`, `sources`: what the plugin adds.
- The file may contain `//` comments.

### Fields

Actions have `fields`: the values the user fills in when they assign the action to a key. `settings` use the same format.

```json
"fields": [
  { "id": "name",   "label": "Name",        "type": "text", "default": "World", "placeholder": "Who?" },
  { "id": "times",  "label": "How many",    "type": "number", "default": 1, "min": 1, "max": 10 },
  { "id": "loud",   "label": "Loud",        "type": "checkbox", "default": false },
  { "id": "lang",   "label": "Language",    "type": "select", "default": "en",
    "options": [["en", "English"], ["it", "Italian"]] },
  { "id": "notes",  "label": "Notes",       "type": "textarea" },
  { "id": "sound",  "label": "Sound file",  "type": "file" }
]
```

Types: `text` (default), `textarea`, `number`, `checkbox`, `select`, `file`. A `select` lists its options as `[value, label]` pairs.

In `settings` you can add `"secret": true` (for tokens and passwords). PadNook stores secret values encrypted with Windows DPAPI, never in plain text, and the editor never shows them again.

## Script plugins

An action or source with a `run` block is a script: PadNook starts the program, passes it the values, and lets it exit.

```json
"actions": [
  {
    "id": "hello",
    "name": "Say hello",
    "fields": [{ "id": "name", "label": "Name", "type": "text", "default": "World" }],
    "run": {
      "file": "powershell.exe",
      "args": ["-NoProfile", "-ExecutionPolicy", "Bypass", "-File", "hello.ps1", "-Name", "{name}"],
      "hidden": true,
      "wait": false,
      "timeoutSec": 30
    }
  }
],
"sources": [
  {
    "id": "disk",
    "name": "Free space on C:",
    "intervalSec": 60,
    "run": { "file": "powershell.exe", "args": ["-NoProfile", "-ExecutionPolicy", "Bypass", "-File", "disk.ps1"] }
  }
]
```

- `file`: the program. A relative path is looked up in the plugin folder first, then in `PATH` (`powershell.exe`, `python`, `node`…).
- `args`: one argument per item, so spaces and quotes are not a problem. `{field-id}` becomes the field's value; `{pluginDir}` becomes the plugin folder.
- `hidden` (default `true`): hides the console window.
- `wait` (default `false`): wait for the program to exit; a non-zero exit code shows an error on the key. `timeoutSec` limits the wait (default 30, max 600).
- Every field is also an environment variable, `PADNOOK_<ID>` (for example `PADNOOK_NAME`), together with `PADNOOK_PLUGIN_DIR` and `PADNOOK_VERSION`.
- The working directory is the plugin folder.

### Source output

A source runs every `intervalSec` seconds (default 10) while a key shows it, with a 15-second time limit (`timeoutSec`, max 120). It prints either one line of text (`23 GB`) or a one-line JSON object:

```json
{ "text": "23 GB", "value": 23, "state": true, "sub": "free of 500 GB", "icon": "💾" }
```

| Field | Used for |
|---|---|
| `text` | The text on the key (`{text}` in the key label) |
| `value` | A number for rules such as "greater than" / "less than", and `{value}` |
| `state` | true/false for rules such as "is on" / "is off" |
| `sub` | Secondary text (`{sub}`) |
| `icon` | An emoji shown when the key uses the source's icon |

If `text` is a number (a trailing `%` is fine), it is used as `value` too.

Sources also drive **conditions** and **automations**, so a plugin value can change a key's look or trigger other actions without extra work.

## Service plugins

Add a `service` block, and leave `run` out of the actions and sources that the service should handle:

```json
{
  "id": "counter",
  "name": "Counter",
  "version": "1.0.0",
  "protocol": 1,
  "service": { "file": "python", "args": ["main.py"] },
  "settings": [
    { "id": "step", "label": "Step", "type": "number", "default": 1 },
    { "id": "token", "label": "API token", "type": "text", "secret": true }
  ],
  "actions": [
    { "id": "add", "name": "Add" },
    { "id": "reset", "name": "Reset", "wait": true, "timeoutSec": 10 }
  ],
  "sources": [{ "id": "value", "name": "Counter value" }]
}
```

- `service.file` and `service.args` work like `run.file` and `run.args`. The working directory and environment variables are the same, plus `PADNOOK_PROTOCOL`.
- PadNook starts the service when it opens, when the plugin is enabled and after a reload.
- If the service exits on its own, PadNook restarts it after 1 s, then 5 s, then 30 s. After 5 exits within 10 minutes it gives up, and the plugin card shows the last error with a **Restart** button.
- The service runs inside a Windows Job Object: if PadNook closes or crashes, the service is closed too. No orphan processes.
- An action without `run` is sent to the service. With `"wait": true` the key waits for the service's `result` (up to `timeoutSec`, default 30) and shows its error; otherwise the key does not wait.
- A source without `run` changes only when the service sends `set`.

## The protocol

The service reads **stdin** and writes **stdout**, one JSON object per line, in UTF-8. Anything written to **stderr** goes to the PadNook log. No network ports, no firewall prompts, and no other program can pretend to be your plugin.

**Flush stdout after every line**, or PadNook will receive your messages late.

### From PadNook to the plugin

| Message | When |
|---|---|
| `{"t":"hello","protocol":1,"padnook":"1.20.0","lang":"en","pluginDir":"C:\\…","settings":{…}}` | Right after start |
| `{"t":"action","id":"a7","action":"add","fields":{…}}` | A key with one of your actions was pressed |
| `{"t":"settings","settings":{…}}` | The user saved the plugin's settings |
| `{"t":"visible","sources":["value"]}` | Which of your sources are shown on keys (at start and whenever it changes) |
| `{"t":"bye"}` | PadNook is closing or reloading plugins: exit within 3 seconds |

- `settings` holds every setting, secrets included (already decrypted).
- `lang` is the language of PadNook's interface (`it` or `en`), if you want to translate your texts.
- `visible` lets you save work: if no key shows a source, you can stop polling for it.
- After `bye`, PadNook waits 3 seconds and then ends the process.

### From the plugin to PadNook

| Message | Purpose |
|---|---|
| `{"t":"set","source":"value","text":"12","value":12,"state":true,"sub":"…","icon":"🔢"}` | Update a source (same fields as [source output](#source-output)) |
| `{"t":"result","id":"a7","ok":false,"error":"Spotify is not open"}` | Outcome of an action, by its `id` (needed only for actions with `wait`) |
| `{"t":"log","level":"info","msg":"Connected"}` | A line in the PadNook log (`level` is free text, for example `info` or `error`) |
| `{"t":"ready"}` | Optional, only written to the log |

### Limits

- Lines longer than 64 KB are dropped.
- Updates for the same source are merged: at most about 20 per second reach the keys, always the latest one.
- Lines that are not valid JSON are ignored.

## Examples

All three examples implement the `counter` manifest above.

### Python (`main.py`)

```python
import json, sys

count, step = 0, 1

def send(msg):
    print(json.dumps(msg), flush=True)

def show():
    send({"t": "set", "source": "value", "text": str(count), "value": count})

for line in sys.stdin:
    msg = json.loads(line)
    if msg["t"] in ("hello", "settings"):
        step = int(msg["settings"].get("step") or 1)
        show()
    elif msg["t"] == "action":
        if msg["action"] == "add":
            count += step
        elif msg["action"] == "reset":
            count = 0
            send({"t": "result", "id": msg["id"], "ok": True})
        show()
    elif msg["t"] == "bye":
        break
```

PadNook sets `PYTHONUTF8`, `PYTHONIOENCODING=utf-8` and `PYTHONUNBUFFERED` for you.

### Node.js (`main.js`, with `"service": { "file": "node", "args": ["main.js"] }`)

```js
const rl = require('readline').createInterface({ input: process.stdin });
let count = 0, step = 1;
const send = (m) => process.stdout.write(JSON.stringify(m) + '\n');
const show = () => send({ t: 'set', source: 'value', text: String(count), value: count });

rl.on('line', (line) => {
  const m = JSON.parse(line);
  if (m.t === 'hello' || m.t === 'settings') {
    step = Number(m.settings.step) || 1;
    show();
  } else if (m.t === 'action') {
    if (m.action === 'add') count += step;
    if (m.action === 'reset') {
      count = 0;
      send({ t: 'result', id: m.id, ok: true });
    }
    show();
  } else if (m.t === 'bye') process.exit(0);
});
```

### PowerShell (`counter.ps1`)

PowerShell is on every Windows PC, so users need nothing else. Use `"service": { "file": "powershell.exe", "args": ["-NoProfile", "-ExecutionPolicy", "Bypass", "-File", "counter.ps1"] }`.

```powershell
[Console]::InputEncoding = [Text.Encoding]::UTF8
[Console]::OutputEncoding = [Text.Encoding]::UTF8
$count = 0; $step = 1
function Send($m) { [Console]::Out.WriteLine(($m | ConvertTo-Json -Compress)); [Console]::Out.Flush() }

while ($null -ne ($line = [Console]::In.ReadLine())) {
  $m = $line | ConvertFrom-Json
  switch ($m.t) {
    { $_ -in 'hello', 'settings' } { if ($m.settings.step) { $step = [int]$m.settings.step } }
    'action' {
      if ($m.action -eq 'add') { $count += $step }
      if ($m.action -eq 'reset') { $count = 0; Send @{ t = 'result'; id = $m.id; ok = $true } }
    }
    'bye' { exit }
  }
  Send @{ t = 'set'; source = 'value'; text = "$count"; value = $count }
}
```

If the script contains non-ASCII characters (accents, emoji), save it as **UTF-8 with BOM**: Windows PowerShell 5 reads files without a BOM in the legacy Windows code page.

## Packaging: the .pdk file

A `.pdk` file is a ZIP archive renamed. Put `plugin.json` at the root, or zip the whole plugin folder (one top folder with `plugin.json` inside is fine too):

```powershell
Compress-Archive -Path .\counter\* -DestinationPath counter.zip
Rename-Item counter.zip counter.pdk
```

Users install it by dragging it onto the editor (*Services → Plugin*), with **Install plugin…** on the same page, or from the tray icon (*Plugin → Install plugin…*). Before installing, PadNook shows the name, author, version, the programs the plugin can start and a security warning.

- If a plugin with the same `id` is installed, it is **updated**: the user's settings are kept and the old folder goes to the Recycle Bin.
- **Uninstall** moves the folder to the Recycle Bin and deletes the plugin's settings and secrets.
- Limits: 50 MB per file, 200 MB unpacked, 2000 files. Paths that leave the plugin folder (`..`, absolute paths) are rejected.
- Script plugins can be shipped as `.pdk` too.

Do not bundle a whole runtime unless you have to. If your plugin needs Python or Node, say so in your README: PadNook shows a clear error when the program is not installed.

## Security

A plugin is a normal program: it can do anything the user can do on their PC. PadNook checks the package format, not what the code does. Only install plugins from people you trust, and publish your source code so others can check it.

The plugin's settings are local to the PC; secret settings are encrypted with the user's Windows account.
