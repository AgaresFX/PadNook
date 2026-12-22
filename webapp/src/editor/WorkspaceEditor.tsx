// Workspace: programs, sites, files and folders opened together. «Cattura» fills it with what is open on
// the PC now (programs, Explorer folders, tabs of Chrome, Edge, Brave and Vivaldi).
import { useState } from 'react';
import { tr } from '../i18n';
import { request } from '../net/client';
import { showToast } from '../state/store';
import type { WorkspaceAction, WorkspaceItem } from '../types';
import { Icon, type IconName } from '../ui/Icon';
import { Segmented, Toggle } from './controls';
import { PathInput } from './PathInput';

const KINDS: [WorkspaceItem['kind'], string, IconName][] = [
  ['app', tr('Programma'), 'app-window'],
  ['url', tr('Sito'), 'globe'],
  ['file', 'File', 'file'],
  ['folder', tr('Cartella'), 'folder'],
];

const itemKey = (i: WorkspaceItem) => `${i.kind}|${i.target.trim().replace(/[\\/]+$/, '').toLowerCase()}`;

function placeLabel(p: NonNullable<WorkspaceItem['place']>): string {
  const where = tr('Schermo {0}', p.monitor);
  return p.max ? tr('{0}, ingrandita', where) : `${where} · ${p.x}, ${p.y} · ${p.w ?? '?'}×${p.h ?? '?'}`;
}

function itemLabel(i: WorkspaceItem): string {
  if (i.name?.trim()) return i.name;
  const t = i.target.trim();
  if (!t) return tr('Da impostare');
  return i.kind === 'url' ? t.replace(/^https?:\/\//, '') : (t.replace(/[\\/]+$/, '').split(/[\\/]/).pop() ?? t);
}

export function WorkspaceEditor({ value, onChange }: { value: WorkspaceAction; onChange: (a: WorkspaceAction) => void }) {
  const [open, setOpen] = useState<number | null>(null);
  const [capturing, setCapturing] = useState(false);
  const [reading, setReading] = useState<number | null>(null);
  const items = value.items;
  const setItems = (next: WorkspaceItem[]) => onChange({ ...value, items: next });
  const update = (i: number, patch: Partial<WorkspaceItem>) => setItems(items.map((x, j) => (j === i ? { ...x, ...patch } : x)));
  const move = (i: number, d: number) => {
    const next = [...items];
    [next[i], next[i + d]] = [next[i + d], next[i]];
    setItems(next);
    if (open === i) setOpen(i + d);
  };
  const remove = (i: number) => {
    setItems(items.filter((_, j) => j !== i));
    setOpen(null);
  };
  const add = (kind: WorkspaceItem['kind']) => {
    setItems([...items, { kind, target: '' }]);
    setOpen(items.length);
  };

  const readPlace = async (i: number) => {
    setReading(i);
    try {
      const m = await request({ t: 'edit.workspace.place', item: items[i] });
      if (!m.place) {
        showToast(tr('Nessuna finestra aperta per questo elemento: aprila sul PC e riprova'), 'error');
        return;
      }
      update(i, { place: m.place as WorkspaceItem['place'], ...(m.app ? { app: m.app as string } : {}) });
    } catch (e) {
      showToast((e as Error).message, 'error');
    } finally {
      setReading(null);
    }
  };

  const capture = async () => {
    setCapturing(true);
    try {
      const m = await request({ t: 'edit.workspace.capture' }, 30000);
      const found = (m.items as WorkspaceItem[]) ?? [];
      const have = new Set(items.map(itemKey));
      const fresh = found.filter((f) => !have.has(itemKey(f)));
      setItems([...items, ...fresh]);
      showToast(fresh.length ? tr('Aggiunti {0} elementi aperti sul PC', fresh.length) : tr('Niente di nuovo da aggiungere'));
    } catch (e) {
      showToast((e as Error).message, 'error');
    } finally {
      setCapturing(false);
    }
  };

  return (
    <div className="macro">
      {items.length > 0 && (
        <ol className="macro-list">
          {items.map((item, i) => {
            const kind = KINDS.find((k) => k[0] === item.kind) ?? KINDS[0];
            return (
              <li key={i} className={`macro-row${open === i ? ' open' : ''}`}>
                <div className="macro-row-head">
                  <button type="button" className="macro-row-main" onClick={() => setOpen(open === i ? null : i)}>
                    <span className="macro-icon">
                      <Icon name={kind[2]} />
                    </span>
                    <span className="macro-text ellipsis">{itemLabel(item)}</span>
                    {item.place && <span className="macro-wait">{tr('Schermo {0}', item.place.monitor)}</span>}
                  </button>
                  <div className="macro-row-tools">
                    <button type="button" className="btn mini" disabled={i === 0} onClick={() => move(i, -1)} title={tr('Sposta su')}>
                      ↑
                    </button>
                    <button type="button" className="btn mini" disabled={i === items.length - 1} onClick={() => move(i, 1)} title={tr('Sposta giù')}>
                      ↓
                    </button>
                    <button type="button" className="btn mini" onClick={() => remove(i)} title={tr('Elimina')}>
                      ✕
                    </button>
                  </div>
                </div>
                {open === i && (
                  <div className="macro-detail">
                    <div className="field">
                      <Segmented
                        value={item.kind}
                        options={KINDS.map(([v, l]): [WorkspaceItem['kind'], string] => [v, l])}
                        onChange={(k) => update(i, { kind: k, args: k === 'app' ? item.args : undefined })}
                      />
                    </div>
                    <label className="field">
                      <span>{item.kind === 'url' ? tr('Indirizzo') : tr('Percorso')}</span>
                      {item.kind === 'url' ? (
                        <input
                          className="input mono"
                          placeholder="https://…"
                          value={item.target}
                          onChange={(e) => update(i, { target: e.target.value, name: undefined })}
                        />
                      ) : (
                        <PathInput
                          kind={item.kind === 'app' ? 'program' : item.kind}
                          value={item.target}
                          onChange={(target) => update(i, { target, name: undefined })}
                        />
                      )}
                    </label>
                    {item.kind === 'app' && (
                      <label className="field">
                        <span>{tr('Argomenti (facoltativi)')}</span>
                        <input className="input mono" value={item.args ?? ''} onChange={(e) => update(i, { args: e.target.value || undefined })} />
                      </label>
                    )}
                    {item.kind !== 'file' && (
                      <div className="field">
                        <span>{tr('Posizione della finestra')}</span>
                        <span className="muted small">{item.place ? placeLabel(item.place) : tr('Dove la mette il programma')}</span>
                        <div className="button-row">
                            <button type="button" className="btn" disabled={reading === i || !item.target.trim()} onClick={() => void readPlace(i)}>
                              {reading === i ? tr('Leggo…') : tr('Usa la posizione attuale')}
                            </button>
                            {item.place && (
                              <button type="button" className="btn" onClick={() => update(i, { place: undefined })}>
                                {tr('Togli')}
                              </button>
                            )}
                        </div>
                        {item.kind === 'url' && item.place && item.app && (
                          <p className="muted small hint">{tr('Vale per la finestra di {0} in cui si apre il sito.', item.app)}</p>
                        )}
                      </div>
                    )}
                  </div>
                )}
              </li>
            );
          })}
        </ol>
      )}

      <div className="macro-add">
        {KINDS.map(([k, label, icon]) => (
          <button key={k} type="button" className="btn" onClick={() => add(k)}>
            <Icon name={icon} />
            {label}
          </button>
        ))}
      </div>
      <button type="button" className="btn" disabled={capturing} onClick={() => void capture()}>
        <Icon name="aperture" />
        {capturing ? tr('Cerco cosa è aperto…') : tr('Cattura ciò che è aperto sul PC')}
      </button>
      <p className="muted small hint">
        {tr('Aggiunge i programmi con una finestra, le cartelle di Esplora file e le schede di Chrome, Edge, Brave e Vivaldi, con la posizione delle loro finestre.')}
      </p>
      <Toggle label={tr('Salta ciò che è già aperto')} checked={value.skipOpen !== false} onChange={(v) => onChange({ ...value, skipOpen: v ? undefined : false })} />
    </div>
  );
}
