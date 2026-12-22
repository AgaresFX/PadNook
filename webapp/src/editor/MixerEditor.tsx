import { tr } from '../i18n';
import type { Key, MixerChannel, MixerConfig } from '../types';
import { channelName } from '../deck/MixerView';
import { ColorField, Section, Segmented, Toggle } from './controls';
import { AppField } from './ExtraEditors';
import { DeviceField } from './SliderEditor';

type Edit = (fn: (k: Key) => void) => void;

const MAX_CHANNELS = 4;
const COLORS = ['#3b82f6', '#22c55e', '#8b5cf6', '#f59e0b'];

const TARGETS: [MixerChannel['target'], string][] = [
  ['vol', 'Volume'],
  ['mic', tr('Microfono')],
  ['app', 'App'],
];

export function MixerSections({ cfg, edit }: { cfg: MixerConfig; edit: Edit }) {
  const setMixer = (fn: (m: MixerConfig) => void) =>
    edit((x) => {
      const m: MixerConfig = structuredClone(x.mixer ?? cfg);
      fn(m);
      x.mixer = m;
    });
  const setChannel = (i: number, patch: Partial<MixerChannel>) =>
    setMixer((m) => {
      const prev = m.channels[i];
      const next = { ...prev, ...patch };
      // Output and input devices are different lists: switching target drops the chosen device.
      if (patch.target && patch.target !== prev.target) {
        delete next.device;
        delete next.deviceName;
      }
      m.channels[i] = next;
    });
  const move = (i: number, dir: -1 | 1) =>
    setMixer((m) => {
      const j = i + dir;
      if (j < 0 || j >= m.channels.length) return;
      [m.channels[i], m.channels[j]] = [m.channels[j], m.channels[i]];
    });

  return (
    <>
      {cfg.channels.map((ch, i) => (
        <Section
          key={i}
          title={tr('Barra {0} · {1}', i + 1, channelName(ch))}
          extra={
            <div className="inline-row">
              <button type="button" className="btn mini" disabled={i === 0} onClick={() => move(i, -1)} title={tr('Sposta a sinistra')}>
                ‹
              </button>
              <button
                type="button"
                className="btn mini"
                disabled={i === cfg.channels.length - 1}
                onClick={() => move(i, 1)}
                title={tr('Sposta a destra')}
              >
                ›
              </button>
              <button
                type="button"
                className="btn mini"
                disabled={cfg.channels.length <= 1}
                onClick={() => setMixer((m) => m.channels.splice(i, 1))}
                title={tr('Rimuovi barra')}
              >
                ✕
              </button>
            </div>
          }
        >
          <Segmented value={ch.target} options={TARGETS} onChange={(target) => setChannel(i, { target })} />
          {(ch.target === 'vol' || ch.target === 'mic') && <DeviceField cfg={ch} set={(p) => setChannel(i, p)} />}
          {ch.target === 'app' && (
            <AppField label="App" value={ch.app ?? ''} source="sessions" onChange={(app) => setChannel(i, { app })} />
          )}
          <label className="field">
            <span>{tr('Nome sotto la barra')}</span>
            <input
              className="input"
              value={ch.label ?? ''}
              placeholder={channelName({ ...ch, label: '' })}
              onChange={(e) => setChannel(i, { label: e.target.value })}
            />
          </label>
          <ColorField value={ch.color ?? COLORS[i % COLORS.length]} onChange={(color) => setChannel(i, { color })} />
        </Section>
      ))}

      <Section title={tr('Barre')}>
        <button
          type="button"
          className="btn"
          disabled={cfg.channels.length >= MAX_CHANNELS}
          onClick={() => setMixer((m) => m.channels.push({ target: 'app', app: '', color: COLORS[m.channels.length % COLORS.length] }))}
        >
          {tr('+ Aggiungi barra')}
        </button>
        <p className="muted small hint">
          {tr(
            "Fino a {0} barre. Se un'app è chiusa puoi comunque spostare la sua barra: il volume si applica appena l'app riproduce audio. Per barre più larghe allarga il tasto dalla scheda Dimensione.",
            MAX_CHANNELS,
          )}
        </p>
        <Toggle
          label={tr('Un tocco su una barra senza trascinare attiva/disattiva il muto')}
          checked={cfg.tapMute !== false}
          onChange={(v) => setMixer((m) => (m.tapMute = v))}
        />
      </Section>
    </>
  );
}
