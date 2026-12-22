import { tr } from '../i18n';
import { useEffect, useId, useRef, useState } from 'react';
import { request } from '../net/client';
import { showToast, useCurrentProfile } from '../state/store';
import type { Action, Automation, Condition, IfAction, Key, VariableAction } from '../types';
import { newId } from '../lib/platform';
import { ActionEditor } from './ActionEditor';
import { Section, Segmented, Toggle } from './controls';
import { AppField } from './ExtraEditors';

// ---- Shared data: variables known on the PC -------------------------------------------------

interface AutomationsMsg {
  automations: Automation[];
  status: Record<string, { at: string; error: string | null }>;
  variables: Record<string, string>;
}

let varNames: string[] = [];
const varListeners = new Set<(v: string[]) => void>();
function setVarNames(vars: Record<string, string>) {
  varNames = Object.keys(vars).sort((a, b) => a.localeCompare(b));
  varListeners.forEach((l) => l(varNames));
}

/** Names of the variables saved on the PC (for suggestions). */
function useVarNames(): string[] {
  const [names, setNames] = useState(varNames);
  useEffect(() => {
    varListeners.add(setNames);
    if (!varNames.length)
      request({ t: 'edit.automations.get' })
        .then((m) => setVarNames((m as unknown as AutomationsMsg).variables ?? {}))
        .catch(() => {});
    return () => void varListeners.delete(setNames);
  }, []);
  return names;
}

function VarNameInput({ value, onChange, label }: { value: string; onChange: (v: string) => void; label: string }) {
  const names = useVarNames();
  const id = useId();
  return (
    <label className="field">
      <span>{label}</span>
      <input
        className="input mono"
        list={id}
        value={value}
        placeholder={tr('es. morti, scena, in_live')}
        onChange={(e) => onChange(e.target.value)}
      />
      <datalist id={id}>
        {names.map((n) => (
          <option key={n} value={n} />
        ))}
      </datalist>
    </label>
  );
}

// ---- "Variabile" action ---------------------------------------------------------------------

const VAR_OPS: [VariableAction['op'], string][] = [
  ['set', tr('Imposta')],
  ['add', '+'],
  ['sub', '−'],
  ['toggle', tr('Sì/No')],
  ['reset', tr('Cancella')],
];

export function VariableActionEditor({ value, onChange }: { value: VariableAction; onChange: (a: Action) => void }) {
  return (
    <>
      <VarNameInput label={tr('Nome della variabile')} value={value.name} onChange={(name) => onChange({ ...value, name })} />
      <Segmented value={value.op} options={VAR_OPS} onChange={(op) => onChange({ ...value, op })} />
      {(value.op === 'set' || value.op === 'add' || value.op === 'sub') && (
        <label className="field">
          <span>{value.op === 'set' ? tr('Valore (numero, testo, sì o no)') : tr('Di quanto (vuoto = 1)')}</span>
          <input className="input" value={value.value ?? ''} onChange={(e) => onChange({ ...value, value: e.target.value })} />
        </label>
      )}
      <p className="muted small hint">
        {value.op === 'toggle'
          ? tr('Alterna la variabile tra sì e no.')
          : tr('Mostrala su un tasto scrivendo {var:NOME} nel testo, o usala nelle condizioni e nelle automazioni.')}
      </p>
    </>
  );
}

// ---- Conditions -------------------------------------------------------------------------------

type Kind =
  | 'var'
  | 'counter'
  | 'toggle'
  | 'mic'
  | 'vol'
  | 'appvol'
  | 'app.fg'
  | 'app.open'
  | 'time'
  | 'weekday'
  | 'obs.stream'
  | 'obs.rec'
  | 'media'
  | 'live';

const KINDS: [Kind, string][] = [
  ['var', tr('Una variabile')],
  ['counter', tr('Un contatore')],
  ['toggle', tr('Un interruttore')],
  ['mic', tr('Il microfono')],
  ['vol', tr('Il volume generale')],
  ['appvol', tr("Il volume di un'app")],
  ['app.fg', tr("L'app in primo piano")],
  ['app.open', tr("Un'app aperta")],
  ['time', tr("L'ora")],
  ['weekday', tr('Il giorno della settimana')],
  ['obs.stream', tr('OBS: diretta')],
  ['obs.rec', tr('OBS: registrazione')],
  ['media', tr('Musica / video in riproduzione')],
  ['live', tr('Un altro dato in tempo reale')],
];

function kindOf(subject: string): Kind {
  for (const p of ['var:', 'counter:', 'toggle:', 'appvol:', 'app.open:'] as const)
    if (subject.startsWith(p)) return p.slice(0, -1) as Kind;
  return (KINDS.find(([k]) => k === subject)?.[0] as Kind) ?? 'live';
}
const argOf = (subject: string) => subject.slice(subject.indexOf(':') + 1);

function defaultCondition(kind: Kind): Condition {
  switch (kind) {
    case 'var':
      return { subject: 'var:', op: 'eq', value: '' };
    case 'counter':
      return { subject: 'counter:', op: 'gt', value: '0' };
    case 'toggle':
      return { subject: 'toggle:', op: 'on' };
    case 'mic':
      return { subject: 'mic', op: 'on' };
    case 'vol':
      return { subject: 'vol', op: 'gt', value: '50' };
    case 'appvol':
      return { subject: 'appvol:', op: 'gt', value: '50' };
    case 'app.fg':
      return { subject: 'app.fg', op: 'eq', value: '' };
    case 'app.open':
      return { subject: 'app.open:', op: 'on' };
    case 'time':
      return { subject: 'time', op: 'between', value: '09:00', value2: '18:00' };
    case 'weekday':
      return { subject: 'weekday', op: 'in', value: '1,2,3,4,5' };
    case 'obs.stream':
    case 'obs.rec':
    case 'media':
      return { subject: kind, op: 'on' };
    default:
      return { subject: 'cpu', op: 'gt', value: '80' };
  }
}

const OPS: Record<Kind, [Condition['op'], string][]> = {
  var: [
    ['eq', tr('è uguale a')],
    ['ne', tr('è diversa da')],
    ['gt', tr('è maggiore di')],
    ['lt', tr('è minore di')],
    ['contains', tr('contiene')],
    ['on', tr('è sì')],
    ['off', tr('è no')],
  ],
  counter: [
    ['eq', tr('è uguale a')],
    ['ne', tr('è diverso da')],
    ['gt', tr('è maggiore di')],
    ['lt', tr('è minore di')],
  ],
  toggle: [
    ['on', tr('è acceso')],
    ['off', tr('è spento')],
  ],
  mic: [
    ['on', tr('è muto')],
    ['off', tr('è attivo')],
  ],
  vol: [
    ['gt', tr('è sopra il')],
    ['lt', tr('è sotto il')],
  ],
  appvol: [
    ['gt', tr('è sopra il')],
    ['lt', tr('è sotto il')],
  ],
  'app.fg': [
    ['eq', tr('è')],
    ['ne', tr('non è')],
  ],
  'app.open': [
    ['on', tr('è aperta')],
    ['off', tr('è chiusa')],
  ],
  time: [
    ['between', tr('è tra')],
    ['gt', tr('è dopo le')],
    ['lt', tr('è prima delle')],
  ],
  weekday: [['in', tr('è uno di')]],
  'obs.stream': [
    ['on', tr('è in diretta')],
    ['off', tr('non è in diretta')],
  ],
  'obs.rec': [
    ['on', tr('sta registrando')],
    ['off', tr('non sta registrando')],
  ],
  media: [
    ['on', tr('sta suonando')],
    ['off', tr('è in pausa / ferma')],
    ['contains', tr('il titolo contiene')],
  ],
  live: [
    ['eq', tr('è uguale a')],
    ['ne', tr('è diverso da')],
    ['gt', tr('è maggiore di')],
    ['lt', tr('è minore di')],
    ['contains', tr('contiene')],
    ['on', tr('è vero / acceso')],
    ['off', tr('è falso / spento')],
  ],
};

const DAYS: [string, string][] = [
  ['1', tr('Lun')],
  ['2', tr('Mar')],
  ['3', tr('Mer')],
  ['4', tr('Gio')],
  ['5', tr('Ven')],
  ['6', tr('Sab')],
  ['7', tr('Dom')],
];

function DayPicker({ value, onChange }: { value: string[]; onChange: (v: string[]) => void }) {
  return (
    <div className="day-picker">
      {DAYS.map(([d, l]) => (
        <button
          key={d}
          type="button"
          className={`chip${value.includes(d) ? ' on' : ''}`}
          onClick={() => onChange(value.includes(d) ? value.filter((x) => x !== d) : [...value, d].sort())}
        >
          {l}
        </button>
      ))}
    </div>
  );
}

/** Toggle keys of the current profile, by label. */
function useToggleKeys(): { id: string; name: string }[] {
  const profile = useCurrentProfile();
  return (
    profile?.pages.flatMap((p) =>
      p.keys
        .filter((k: Key) => k.kind === 'toggle')
        .map((k) => ({ id: k.id, name: `${k.style.label.text.split('\n')[0].trim() || tr('Tasto senza nome')} · ${p.name}` })),
    ) ?? []
  );
}

export function ConditionEditor({ value, onChange }: { value: Condition; onChange: (c: Condition) => void }) {
  const kind = kindOf(value.subject);
  const toggles = useToggleKeys();
  const ops = OPS[kind];
  const op = ops.some(([o]) => o === value.op) ? value.op : ops[0][0];
  const needsValue = !['on', 'off'].includes(op) && kind !== 'weekday';
  const set = (patch: Partial<Condition>) => onChange({ ...value, op, ...patch });

  return (
    <div className="condition">
      <select className="input" value={kind} onChange={(e) => onChange(defaultCondition(e.target.value as Kind))}>
        {KINDS.map(([k, l]) => (
          <option key={k} value={k}>
            {l}
          </option>
        ))}
      </select>

      {(kind === 'var' || kind === 'counter') &&
        (kind === 'var' ? (
          <VarNameInput label={tr('Nome')} value={argOf(value.subject)} onChange={(n) => set({ subject: `var:${n}` })} />
        ) : (
          <label className="field">
            <span>{tr('Nome del contatore')}</span>
            <input className="input" value={argOf(value.subject)} onChange={(e) => set({ subject: `counter:${e.target.value}` })} />
          </label>
        ))}
      {kind === 'toggle' && (
        <select className="input" value={argOf(value.subject)} onChange={(e) => set({ subject: `toggle:${e.target.value}` })}>
          <option value="">{tr('Scegli un interruttore…')}</option>
          {toggles.map((t) => (
            <option key={t.id} value={t.id}>
              {t.name}
            </option>
          ))}
        </select>
      )}
      {(kind === 'appvol' || kind === 'app.open') && (
        <AppField
          label="App"
          value={argOf(value.subject)}
          source={kind === 'appvol' ? 'sessions' : 'apps'}
          onChange={(a) => set({ subject: `${kind}:${a}` })}
        />
      )}
      {kind === 'live' && (
        <label className="field">
          <span>{tr('Dato (es. cpu, ram, obs.scene, media, weather:…)')}</span>
          <input className="input mono" value={value.subject} onChange={(e) => set({ subject: e.target.value })} />
        </label>
      )}

      <select className="input" value={op} onChange={(e) => set({ op: e.target.value as Condition['op'] })}>
        {ops.map(([o, l]) => (
          <option key={o} value={o}>
            {l}
          </option>
        ))}
      </select>

      {kind === 'weekday' && (
        <DayPicker value={(value.value ?? '').split(',').filter(Boolean)} onChange={(d) => set({ value: d.join(',') })} />
      )}
      {kind === 'app.fg' && <AppField label="App" value={value.value ?? ''} source="apps" onChange={(v) => set({ value: v })} />}
      {kind === 'time' && (
        <div className="inline-row">
          <input className="input" type="time" value={value.value ?? ''} onChange={(e) => set({ value: e.target.value })} />
          {op === 'between' && (
            <>
              <span className="muted">{tr('e')}</span>
              <input className="input" type="time" value={value.value2 ?? ''} onChange={(e) => set({ value2: e.target.value })} />
            </>
          )}
        </div>
      )}
      {needsValue && kind !== 'app.fg' && kind !== 'time' && (
        <div className="inline-row">
          <input
            className="input"
            value={value.value ?? ''}
            inputMode={['vol', 'appvol', 'counter'].includes(kind) ? 'decimal' : undefined}
            onChange={(e) => set({ value: e.target.value })}
          />
          {(kind === 'vol' || kind === 'appvol') && <span className="muted">%</span>}
        </div>
      )}
    </div>
  );
}

export function ConditionList({
  conditions,
  match,
  onChange,
}: {
  conditions: Condition[];
  match?: 'all' | 'any';
  onChange: (c: Condition[], match: 'all' | 'any') => void;
}) {
  const m = match ?? 'all';
  return (
    <div className="condition-list">
      {conditions.length > 1 && (
        <Segmented
          value={m}
          options={[
            ['all', tr('Tutte vere')],
            ['any', tr('Almeno una vera')],
          ]}
          onChange={(v) => onChange(conditions, v)}
        />
      )}
      {conditions.map((c, i) => (
        <div key={i} className="condition-card">
          <div className="condition-head">
            <span className="muted small">{i === 0 ? tr('Se') : m === 'all' ? tr('e') : tr('oppure')}</span>
            <button
              type="button"
              className="btn mini"
              title={tr('Rimuovi condizione')}
              onClick={() =>
                onChange(
                  conditions.filter((_, j) => j !== i),
                  m,
                )
              }
            >
              ✕
            </button>
          </div>
          <ConditionEditor
            value={c}
            onChange={(nc) =>
              onChange(
                conditions.map((x, j) => (j === i ? nc : x)),
                m,
              )
            }
          />
        </div>
      ))}
      <button type="button" className="btn" onClick={() => onChange([...conditions, defaultCondition('var')], m)}>
        {tr('+ Aggiungi condizione')}
      </button>
    </div>
  );
}

// ---- "Se… allora… altrimenti" action ----------------------------------------------------------

export function IfActionEditor({
  value,
  onChange,
  nested,
  serverOnly,
}: {
  value: IfAction;
  onChange: (a: Action) => void;
  nested?: boolean;
  serverOnly?: boolean;
}) {
  return (
    <div className="if-editor">
      <ConditionList
        conditions={value.conditions}
        match={value.match}
        onChange={(conditions, match) => onChange({ ...value, conditions, match })}
      />
      <div className="if-branch">
        <div className="if-branch-title">{tr('Allora')}</div>
        <ActionEditor value={value.then} nested={nested} serverOnly={serverOnly} onChange={(a) => onChange({ ...value, then: a })} />
      </div>
      <div className="if-branch else">
        <div className="if-branch-title">{tr('Altrimenti (facoltativo)')}</div>
        <ActionEditor value={value.else} nested={nested} serverOnly={serverOnly} onChange={(a) => onChange({ ...value, else: a })} />
      </div>
      <p className="muted small hint">{tr('Per fare più cose in un ramo scegli «Macro (sequenza di passi)».')}</p>
    </div>
  );
}

// ---- Automations panel ------------------------------------------------------------------------

const TRIGGERS: [Automation['trigger']['kind'], string][] = [
  ['condition', tr('Evento')],
  ['time', tr('Orario')],
  ['startup', tr('Avvio PC')],
];

function newAutomation(): Automation {
  return {
    id: newId('au'),
    name: tr('Nuova automazione'),
    enabled: true,
    trigger: { kind: 'condition', condition: defaultCondition('app.open') },
    action: null,
  };
}

function AutomationCard({
  a,
  status,
  onChange,
  onDelete,
  onRun,
}: {
  a: Automation;
  status?: { at: string; error: string | null };
  onChange: (a: Automation) => void;
  onDelete: () => void;
  onRun: () => void;
}) {
  const [open, setOpen] = useState(!a.action);
  const t = a.trigger;
  return (
    <div className={`automation-card${a.enabled ? '' : ' disabled'}`}>
      <div className="automation-head">
        <button type="button" className="automation-toggle" onClick={() => setOpen(!open)} aria-expanded={open}>
          <span className={`chev${open ? ' open' : ''}`}>›</span>
          <span className="automation-name">{a.name || tr('Senza nome')}</span>
        </button>
        <Toggle label="" checked={a.enabled} onChange={(enabled) => onChange({ ...a, enabled })} />
      </div>
      {status && (
        <p className={`muted small${status.error ? ' error-text' : ''}`}>
          {status.error
            ? tr('Ultima esecuzione {0}: {1}', new Date(status.at).toLocaleTimeString(), status.error)
            : tr('Ultima esecuzione: {0}', new Date(status.at).toLocaleString())}
        </p>
      )}
      {open && (
        <div className="automation-body">
          <label className="field">
            <span>{tr('Nome')}</span>
            <input className="input" value={a.name} onChange={(e) => onChange({ ...a, name: e.target.value })} />
          </label>
          <div className="field">
            <span className="muted small">{tr('Quando')}</span>
            <Segmented
              value={t.kind}
              options={TRIGGERS}
              onChange={(kind) =>
                onChange({
                  ...a,
                  trigger:
                    kind === 'time'
                      ? { kind, time: '09:00', days: [1, 2, 3, 4, 5] }
                      : kind === 'condition'
                        ? { kind, condition: defaultCondition('app.open') }
                        : { kind },
                })
              }
            />
          </div>
          {t.kind === 'condition' && (
            <>
              <ConditionEditor
                value={t.condition ?? defaultCondition('var')}
                onChange={(condition) => onChange({ ...a, trigger: { ...t, condition } })}
              />
              <p className="muted small hint">{tr('Parte nel momento in cui la condizione diventa vera (una volta, non di continuo).')}</p>
            </>
          )}
          {t.kind === 'time' && (
            <>
              <input
                className="input"
                type="time"
                value={t.time ?? ''}
                onChange={(e) => onChange({ ...a, trigger: { ...t, time: e.target.value } })}
              />
              <DayPicker value={(t.days ?? []).map(String)} onChange={(d) => onChange({ ...a, trigger: { ...t, days: d.map(Number) } })} />
              <p className="muted small hint">{tr('Nessun giorno scelto = tutti i giorni.')}</p>
            </>
          )}
          {t.kind === 'startup' && <p className="muted small hint">{tr('Parte una volta, pochi secondi dopo l’avvio di PadNook.')}</p>}

          <details className="automation-only-if" open={!!a.conditions?.length}>
            <summary>{tr('Solo se… (facoltativo)')}</summary>
            <ConditionList
              conditions={a.conditions ?? []}
              match={a.match}
              onChange={(conditions, match) => onChange({ ...a, conditions, match })}
            />
          </details>

          <div className="field">
            <span className="muted small">{tr('Fai')}</span>
            <ActionEditor value={a.action} serverOnly onChange={(action) => onChange({ ...a, action })} />
          </div>

          <div className="inline-row">
            <button type="button" className="btn" disabled={!a.action} onClick={onRun}>
              {tr('Prova adesso')}
            </button>
            <div className="spacer" />
            <button
              type="button"
              className="btn danger"
              onClick={() => confirm(tr('Eliminare l’automazione «{0}»?', a.name)) && onDelete()}
            >
              {tr('Elimina')}
            </button>
          </div>
        </div>
      )}
    </div>
  );
}

function VariablesSection({ vars, onSet }: { vars: Record<string, string>; onSet: (name: string, op: string, value?: string) => void }) {
  const [name, setName] = useState('');
  const shown = (v: string) => (v === 'true' ? tr('Sì') : v === 'false' ? tr('No') : v);
  const entries = Object.entries(vars).sort(([a], [b]) => a.localeCompare(b));
  return (
    <Section title={tr('Variabili')}>
      <p className="muted small hint">
        {tr(
          'Valori con un nome, salvati sul PC e uguali su tutti i dispositivi. Si cambiano con l’azione «Variabile» e si mostrano sui tasti con {var:NOME}.',
        )}
      </p>
      {entries.length === 0 && <p className="muted small">{tr('Ancora nessuna variabile.')}</p>}
      {entries.map(([n, v]) => (
        <div key={n} className="var-row">
          <span className="mono var-name">{n}</span>
          <input
            className="input"
            defaultValue={shown(v)}
            onBlur={(e) => e.target.value !== shown(v) && onSet(n, 'set', e.target.value)}
            onKeyDown={(e) => e.key === 'Enter' && (e.target as HTMLInputElement).blur()}
          />
          <button type="button" className="btn mini" title={tr('Elimina variabile')} onClick={() => onSet(n, 'delete')}>
            ✕
          </button>
        </div>
      ))}
      <div className="inline-row">
        <input className="input mono" placeholder={tr('nuova_variabile')} value={name} onChange={(e) => setName(e.target.value)} />
        <button
          type="button"
          className="btn"
          disabled={!name.trim()}
          onClick={() => {
            onSet(name.trim(), 'set', '0');
            setName('');
          }}
        >
          {tr('Aggiungi')}
        </button>
      </div>
    </Section>
  );
}

/** "Automazioni" tab: things the PC does by itself, plus the variables. Saved shortly after each change. */
export function AutomationsPanel() {
  const [data, setData] = useState<AutomationsMsg | null>(null);
  const [error, setError] = useState('');
  const saveTimer = useRef(0);
  const latest = useRef<Automation[]>([]);

  const apply = (m: AutomationsMsg) => {
    setData(m);
    latest.current = m.automations ?? [];
    setVarNames(m.variables ?? {});
  };
  useEffect(() => {
    request({ t: 'edit.automations.get' })
      .then((m) => apply(m as unknown as AutomationsMsg))
      .catch((e: Error) => setError(e.message));
    const timer = window.setInterval(() => {
      request({ t: 'edit.automations.get' })
        .then((m) =>
          setData((d) =>
            d ? { ...d, status: (m as unknown as AutomationsMsg).status, variables: (m as unknown as AutomationsMsg).variables } : d,
          ),
        )
        .catch(() => {});
    }, 4000);
    return () => {
      clearInterval(timer);
      // Leaving the tab: save what is pending right away.
      if (saveTimer.current) {
        clearTimeout(saveTimer.current);
        void request({ t: 'edit.automations.put', automations: latest.current });
      }
    };
  }, []);

  const update = (list: Automation[]) => {
    latest.current = list;
    setData((d) => (d ? { ...d, automations: list } : d));
    clearTimeout(saveTimer.current);
    saveTimer.current = window.setTimeout(() => {
      saveTimer.current = 0;
      request({ t: 'edit.automations.put', automations: list }).catch((e: Error) => showToast(e.message, 'error'));
    }, 500);
  };

  if (error) return <p className="muted">{error}</p>;
  if (!data) return <p className="muted">{tr('Caricamento…')}</p>;
  const list = data.automations ?? [];

  return (
    <>
      <Section title={tr('Automazioni')}>
        <p className="muted small hint">
          {tr('Azioni che il PC fa da solo, senza premere tasti: quando si apre un’app, a un orario, quando cambia una variabile…')}
        </p>
        {list.map((a) => (
          <AutomationCard
            key={a.id}
            a={a}
            status={data.status?.[a.id]}
            onChange={(na) => update(list.map((x) => (x.id === a.id ? na : x)))}
            onDelete={() => update(list.filter((x) => x.id !== a.id))}
            onRun={async () => {
              clearTimeout(saveTimer.current);
              await request({ t: 'edit.automations.put', automations: latest.current });
              const m = await request({ t: 'edit.automation.run', id: a.id }).catch((e: Error) => {
                showToast(e.message, 'error');
                return null;
              });
              if (m) setData((d) => (d ? { ...d, status: (m as unknown as AutomationsMsg).status } : d));
            }}
          />
        ))}
        <button type="button" className="btn primary" onClick={() => update([...list, newAutomation()])}>
          {tr('+ Nuova automazione')}
        </button>
      </Section>
      <VariablesSection
        vars={data.variables ?? {}}
        onSet={(name, op, value) =>
          request({ t: 'edit.var.set', name, op, value })
            .then((m) => apply({ ...(m as unknown as AutomationsMsg), automations: latest.current }))
            .catch((e: Error) => showToast(e.message, 'error'))
        }
      />
    </>
  );
}
