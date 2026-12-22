// Services → Plugin: installed plugins (status, settings, on/off, restart, uninstall) and .pdk install.
import { useEffect, useState, type DragEvent } from 'react';
import { tr } from '../i18n';
import { request } from '../net/client';
import { socket } from '../net/socket';
import { browse, droppedPaths, isDesktop } from '../lib/desktop';
import { showToast, useDeck } from '../state/store';
import type { PluginInfo, PluginPackageInfo, PluginSetting } from '../types';
import { Section } from './controls';
import { PluginFieldInput } from './ExtraEditors';
import { hostOs, isMacHost } from '../lib/host';

const errText = (e: unknown) => (e instanceof Error ? e.message : String(e));

export function PluginsSection() {
  const plugins = useDeck((s) => s.plugins);
  const errors = useDeck((s) => s.pluginErrors);
  const [pending, setPending] = useState<{ path: string; info: PluginPackageInfo } | null>(null);
  const [busy, setBusy] = useState(false);
  const [over, setOver] = useState(false);

  const inspect = async (path: string) => {
    try {
      const m = await request({ t: 'edit.plugins.inspect', path });
      setPending({ path, info: m.info as PluginPackageInfo });
    } catch (e) {
      showToast(errText(e), 'error', 5000);
    }
  };

  const pick = async () => {
    const path = await browse('plugin');
    if (path) await inspect(path);
  };

  const onDrop = async (e: DragEvent) => {
    e.preventDefault();
    setOver(false);
    const [path] = await droppedPaths(e.dataTransfer.files);
    if (path) await inspect(path);
  };

  const install = async () => {
    if (!pending) return;
    setBusy(true);
    try {
      await request({ t: 'edit.plugins.install', path: pending.path }, 60000);
      showToast(pending.info.installedVersion ? tr('Plugin aggiornato') : tr('Plugin installato'));
      setPending(null);
    } catch (e) {
      showToast(errText(e), 'error', 6000);
    } finally {
      setBusy(false);
    }
  };

  return (
    <Section title="Plugin">
      {isDesktop ? (
        <div
          className={`plugin-drop${over ? ' drop-over' : ''}`}
          onDragOver={(e) => {
            e.preventDefault();
            setOver(true);
          }}
          onDragLeave={() => setOver(false)}
          onDrop={onDrop}
        >
          <span className="muted small">{tr('Trascina qui un file .pdk oppure')}</span>
          <button type="button" className="btn" onClick={pick}>
            {tr('Installa plugin…')}
          </button>
        </div>
      ) : (
        <p className="muted small hint">{tr('Per installare un plugin apri l’editor sul PC.')}</p>
      )}

      {pending && <InstallConfirm info={pending.info} busy={busy} onInstall={install} onCancel={() => setPending(null)} />}

      {plugins.map((p) => (
        <PluginCard key={p.id} plugin={p} />
      ))}
      {plugins.length === 0 && <p className="muted small">{tr('Nessun plugin installato.')}</p>}
      {errors.map((e) => (
        <p key={e} className="small error-text">
          {e}
        </p>
      ))}
      <div className="button-row">
        <button type="button" className="btn" onClick={() => socket.send({ t: 'edit.plugins.reload' })}>
          {tr('↻ Ricarica')}
        </button>
        <button type="button" className="btn" onClick={() => socket.send({ t: 'edit.plugins.openFolder' })}>
          {tr('Apri cartella sul PC')}
        </button>
      </div>
      <p className="muted small hint">
        {hostOs() === 'linux'
          ? tr(
              'Ogni plugin è una cartella con un file plugin.json in ~/.config/PadNook-rs/plugins: la guida (PLUGIN.md) e un esempio sono già lì.',
            )
          : isMacHost()
          ? tr(
              'Ogni plugin è una cartella con un file plugin.json in ~/Library/Application Support/PadNook/plugins: la guida (PLUGIN.md) e un esempio sono già lì.',
            )
          : tr(
              'Ogni plugin è una cartella con un file plugin.json in %APPDATA%\\PadNook\\plugins: la guida (PLUGIN.md) e un esempio sono già lì.',
            )}
      </p>
    </Section>
  );
}

function InstallConfirm({
  info,
  busy,
  onInstall,
  onCancel,
}: {
  info: PluginPackageInfo;
  busy: boolean;
  onInstall: () => void;
  onCancel: () => void;
}) {
  const update = !!info.installedVersion;
  return (
    <div className="plugin-card plugin-confirm">
      <div>
        <b>{info.name}</b> <span className="muted small">{[info.version, info.author].filter(Boolean).join(' · ')}</span>
      </div>
      {info.description && <div className="muted small">{info.description}</div>}
      <div className="muted small">
        {tr('{0} azioni · {1} sorgenti dinamiche', info.actions, info.sources)}
        {info.service ? ` · ${tr('resta acceso in background')}` : ''}
      </div>
      {info.programs.length > 0 && (
        <>
          <div className="small">{tr('Programmi che può avviare:')}</div>
          <ul className="plugin-programs">
            {info.programs.map((p) => (
              <li key={p}>
                <code>{p}</code>
              </li>
            ))}
          </ul>
        </>
      )}
      <p className="small warn-text">
        {tr('Un plugin può fare tutto quello che puoi fare tu sul PC. Installa solo plugin di persone di cui ti fidi.')}
      </p>
      {update && (
        <p className="small">
          {tr('È già installato: verrà aggiornato dalla versione {0} alla {1}.', info.installedVersion!, info.version ?? '?')}
        </p>
      )}
      <div className="button-row">
        <button type="button" className="btn primary" disabled={busy} onClick={onInstall}>
          {busy ? tr('Installazione…') : update ? tr('Aggiorna@@plugin') : tr('Installa')}
        </button>
        <button type="button" className="btn" disabled={busy} onClick={onCancel}>
          {tr('Annulla')}
        </button>
      </div>
    </div>
  );
}

function statusOf(p: PluginInfo): { led: string; text: string } | null {
  if (p.enabled === false) return { led: '', text: tr('Disattivato') };
  if (!p.hasService || !p.service) return null;
  switch (p.service.status) {
    case 'running':
      return { led: 'ok', text: tr('In esecuzione') };
    case 'starting':
      return { led: 'warn', text: tr('Avvio…') };
    case 'restarting':
      return { led: 'warn', text: tr('Riavvio…') };
    case 'failed':
      return { led: 'bad', text: tr('Fermo per un errore') };
    default:
      return { led: '', text: tr('Fermo') };
  }
}

function PluginCard({ plugin: p }: { plugin: PluginInfo }) {
  const enabled = p.enabled !== false;
  const status = statusOf(p);
  const error = enabled ? p.service?.error : null;

  const act = async (msg: object, done?: string) => {
    try {
      await request(msg, 60000);
      if (done) showToast(done);
    } catch (e) {
      showToast(errText(e), 'error', 6000);
    }
  };

  const uninstall = () => {
    if (!confirm(tr('Disinstallare «{0}»? La cartella del plugin va nel Cestino e le sue impostazioni vengono eliminate.', p.name))) return;
    void act({ t: 'edit.plugins.uninstall', plugin: p.id }, tr('Plugin disinstallato'));
  };

  return (
    <div className={`plugin-card${enabled ? '' : ' off'}`}>
      <div className="plugin-head">
        <div>
          <b>{p.name}</b> <span className="muted small">{[p.version, p.author].filter(Boolean).join(' · ')}</span>
        </div>
        {status && (
          <span className="status-line small">
            <span className={`led ${status.led}`} />
            {status.text}
          </span>
        )}
      </div>
      {p.description && <div className="muted small">{p.description}</div>}
      <div className="muted small">{tr('{0} azioni · {1} sorgenti dinamiche', p.actions.length, p.sources.length)}</div>
      {error && <div className="small error-text">{error}</div>}
      {enabled && (p.settings?.length ?? 0) > 0 && <PluginSettings plugin={p} />}
      <div className="button-row">
        {enabled && p.hasService && (
          <button type="button" className="btn" onClick={() => act({ t: 'edit.plugins.restart', plugin: p.id })}>
            {tr('↻ Riavvia')}
          </button>
        )}
        <button type="button" className="btn" onClick={() => act({ t: 'edit.plugins.enable', plugin: p.id, enabled: !enabled })}>
          {enabled ? tr('Disattiva@@plugin') : tr('Attiva@@plugin')}
        </button>
        <button type="button" className="btn danger" onClick={uninstall}>
          {tr('Disinstalla')}
        </button>
      </div>
    </div>
  );
}

type Value = string | number | boolean;

function initialValues(settings: PluginSetting[]): Record<string, Value> {
  const o: Record<string, Value> = {};
  for (const f of settings) o[f.id] = f.secret ? '' : (f.value ?? f.default ?? (f.type === 'checkbox' ? false : ''));
  return o;
}

function PluginSettings({ plugin: p }: { plugin: PluginInfo }) {
  const settings = p.settings ?? [];
  const [values, setValues] = useState(() => initialValues(settings));
  const [dirty, setDirty] = useState(false);
  const key = JSON.stringify(settings);
  // New values from the PC (another editor, reload) replace the form unless the user is typing.
  useEffect(() => {
    if (!dirty) setValues(initialValues(settings));
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [key]);

  const set = (id: string, v: Value) => {
    setValues((o) => ({ ...o, [id]: v }));
    setDirty(true);
  };

  const save = async () => {
    // Secrets left empty keep the saved value.
    const out: Record<string, Value> = {};
    for (const f of settings) if (!f.secret || values[f.id] !== '') out[f.id] = values[f.id];
    try {
      await request({ t: 'edit.plugins.settings', plugin: p.id, values: out });
      setDirty(false);
      setValues((o) => Object.fromEntries(Object.entries(o).map(([k, v]) => [k, settings.find((f) => f.id === k)?.secret ? '' : v])));
      showToast(tr('Impostazioni salvate'));
    } catch (e) {
      showToast(errText(e), 'error', 5000);
    }
  };

  return (
    <div className="plugin-settings">
      {settings.map((f) =>
        f.secret ? (
          <label key={f.id} className="field">
            <span>{f.label ?? f.id}</span>
            <input
              className="input"
              type="password"
              autoComplete="off"
              value={String(values[f.id] ?? '')}
              placeholder={f.isSet ? tr('Salvato · lascia vuoto per non cambiarlo') : f.placeholder}
              onChange={(e) => set(f.id, e.target.value)}
            />
          </label>
        ) : (
          <PluginFieldInput key={f.id} field={f} value={values[f.id] ?? ''} onChange={(v) => set(f.id, v)} />
        ),
      )}
      <div className="button-row">
        <button type="button" className="btn primary" disabled={!dirty} onClick={save}>
          {tr('Salva impostazioni')}
        </button>
      </div>
    </div>
  );
}
