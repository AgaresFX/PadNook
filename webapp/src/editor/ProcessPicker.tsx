import { tr } from '../i18n';
import { useEffect, useMemo, useState } from 'react';
import { request } from '../net/client';
import { Icon } from '../ui/Icon';

export interface ProcessItem {
  /** Process name without .exe, lowercase: what actions use. */
  name: string;
  /** Program name from the exe ("Google Chrome"). */
  desc: string | null;
  path: string | null;
  icon: string | null;
  titles: string[];
  window: boolean;
  audio: boolean;
}

/**
 * The programs running on the PC, like the taskbar: icon, real name, process name and open windows.
 * "Tutti i processi" adds the background ones too. Picking returns the whole entry (name and exe path).
 */
export function ProcessPicker({
  onPick,
  onClose,
  prefer,
}: {
  onPick: (p: ProcessItem) => void;
  onClose: () => void;
  /** audio = apps playing audio first (volume keys). */
  prefer?: 'audio';
}) {
  const [all, setAll] = useState(false);
  const [items, setItems] = useState<ProcessItem[] | null>(null);
  const [error, setError] = useState('');
  const [q, setQ] = useState('');

  const load = (everything: boolean) => {
    setItems(null);
    setError('');
    request({ t: 'edit.processes', all: everything })
      .then((m) => setItems(m.items ?? []))
      .catch((e: Error) => setError(e.message));
  };
  useEffect(() => load(all), [all]);

  const shown = useMemo(() => {
    const term = q.trim().toLowerCase();
    let list = items ?? [];
    if (term)
      list = list.filter(
        (p) => p.name.includes(term) || p.desc?.toLowerCase().includes(term) || p.titles.some((t) => t.toLowerCase().includes(term)),
      );
    if (prefer === 'audio') list = [...list].sort((a, b) => Number(b.audio) - Number(a.audio));
    return list;
  }, [items, q, prefer]);

  return (
    <div className="overlay center" onPointerDown={(e) => e.target === e.currentTarget && onClose()}>
      <div className="dialog icon-dialog process-dialog">
        <div className="panel-head">
          <div className="dialog-title">{tr('Programmi aperti sul PC')}</div>
          <button className="btn ghost" onClick={onClose}>
            {tr('Chiudi')}
          </button>
        </div>
        <div className="segmented">
          <button type="button" className={!all ? 'on' : ''} onClick={() => setAll(false)}>
            {tr('Con una finestra')}
          </button>
          <button type="button" className={all ? 'on' : ''} onClick={() => setAll(true)}>
            {tr('Tutti i processi')}
          </button>
        </div>
        <div className="search-row">
          <input
            className="input"
            placeholder={tr('Cerca per nome, programma o titolo della finestra…')}
            value={q}
            onChange={(e) => setQ(e.target.value)}
            autoFocus
          />
          <button type="button" className="btn" onClick={() => load(all)} title={tr('Aggiorna')}>
            ↻
          </button>
        </div>
        {error ? (
          <p className="muted">{error}</p>
        ) : !items ? (
          <p className="muted">{tr('Lettura dei programmi…')}</p>
        ) : shown.length === 0 ? (
          <p className="muted small">{tr('Nessun programma trovato.')}</p>
        ) : (
          <div className="process-list">
            {shown.map((p) => (
              <button key={p.name} type="button" className="process-row" onClick={() => onPick(p)} title={p.path ?? p.name}>
                {p.icon ? (
                  <img src={p.icon} alt="" />
                ) : (
                  <span className="process-noicon">
                    <Icon name="app-window" />
                  </span>
                )}
                <span className="process-main">
                  <span className="process-title">
                    {p.desc || p.name}
                    {p.audio && (
                      <span className="process-badge" title={tr('Sta riproducendo audio')}>
                        <Icon name="volume-2" size={12} />
                      </span>
                    )}
                  </span>
                  <span className="process-sub">
                    <span className="mono">{p.name}</span>
                    {p.titles.length > 0 && <> · {p.titles.join(' · ')}</>}
                  </span>
                </span>
              </button>
            ))}
          </div>
        )}
        <p className="muted small">
          {tr('Le azioni usano il nome del processo (in grigio): vale per tutte le finestre di quel programma.')}
        </p>
      </div>
    </div>
  );
}
