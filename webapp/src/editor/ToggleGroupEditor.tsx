import { tr } from '../i18n';
import { useId } from 'react';
import { useCurrentProfile } from '../state/store';
import type { Key, ToggleConfig } from '../types';
import { Section, Toggle } from './controls';

type Edit = (fn: (k: Key) => void) => void;

/** Readable name of a key in lists: its label (first line), else its icon, plus the page. */
function keyName(k: Key, page: string): string {
  const label = k.style.label.text
    .split('\n')[0]
    .replace(/\{[^}]*\}/g, '')
    .trim();
  const icon = k.style.icon.kind === 'emoji' ? k.style.icon.value : '';
  return `${label || icon || tr('Tasto senza nome')} · ${page}`;
}

/**
 * Groups of toggle keys:
 * - radio group: keys with the same group name, only one ON at a time;
 * - linked keys: they follow this key's ON/OFF state (optionally running their own actions).
 */
export function ToggleGroupSection({ k, toggle, edit }: { k: Key; toggle: ToggleConfig; edit: Edit }) {
  const profile = useCurrentProfile();
  const listId = useId();
  const editT = (fn: (t: ToggleConfig) => void) =>
    edit((x) => {
      if (x.toggle) fn(x.toggle);
    });

  const others =
    profile?.pages.flatMap((p) => p.keys.filter((x) => x.kind === 'toggle' && x.id !== k.id).map((x) => ({ key: x, page: p.name }))) ?? [];
  const groups = [...new Set(others.map((o) => o.key.toggle?.group?.trim()).filter((g): g is string => !!g))];
  const group = toggle.group ?? '';
  const sameGroup = group.trim() ? others.filter((o) => o.key.toggle?.group?.trim() === group.trim()) : [];
  const links = new Set(toggle.links ?? []);

  return (
    <>
      <Section title={tr('Gruppo (uno solo acceso)')}>
        <label className="field">
          <span>{tr('Nome del gruppo')}</span>
          <input
            className="input"
            list={listId}
            value={group}
            placeholder={tr('Es. scene')}
            onChange={(e) => editT((t) => (e.target.value ? (t.group = e.target.value) : delete t.group))}
          />
          <datalist id={listId}>
            {groups.map((g) => (
              <option key={g} value={g} />
            ))}
          </datalist>
        </label>
        <p className="muted small hint">
          {group.trim()
            ? sameGroup.length
              ? tr('Quando questo tasto si accende, si spengono: {0}.', sameGroup.map((o) => keyName(o.key, o.page)).join(', '))
              : tr('Dai lo stesso nome di gruppo ad altri interruttori di questo profilo.')
            : tr(
                'Gli interruttori con lo stesso nome di gruppo funzionano come i tasti di una radio: accenderne uno spegne gli altri (solo lo stato, senza eseguire le loro azioni).',
              )}
        </p>
        {group.trim() && (
          <Toggle
            label={tr('Ripremendo il tasto acceso si spegne')}
            checked={!!toggle.groupAllowOff}
            onChange={(v) => editT((t) => (v ? (t.groupAllowOff = true) : delete t.groupAllowOff))}
          />
        )}
      </Section>

      <Section title={tr('Interruttori collegati')}>
        <p className="muted small hint">
          {tr('Gli interruttori scelti seguono questo tasto: quando si accende si accendono, quando si spegne si spengono.')}
        </p>
        {others.length === 0 ? (
          <p className="muted small">{tr('Non ci sono altri interruttori in questo profilo.')}</p>
        ) : (
          <div className="check-list">
            {others.map(({ key, page }) => (
              <Toggle
                key={key.id}
                label={keyName(key, page)}
                checked={links.has(key.id)}
                onChange={(on) =>
                  editT((t) => {
                    const next = new Set(t.links ?? []);
                    if (on) next.add(key.id);
                    else next.delete(key.id);
                    if (next.size) t.links = [...next];
                    else delete t.links;
                  })
                }
              />
            ))}
          </div>
        )}
        {links.size > 0 && (
          <Toggle
            label={tr('Esegui anche le loro azioni')}
            checked={!!toggle.linksRun}
            onChange={(v) => editT((t) => (v ? (t.linksRun = true) : delete t.linksRun))}
          />
        )}
      </Section>
    </>
  );
}
