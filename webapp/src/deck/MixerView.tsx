import { tr } from '../i18n';
import { useEffect, useRef, useState, type PointerEvent } from 'react';
import { sendSlider, tapSlider } from '../net/client';
import { useDeck } from '../state/store';
import type { Key, MixerChannel } from '../types';
import { sliderSource } from '../lib/live';

/** Name under a mixer bar: the user's label, else the app / device / target name. */
export function channelName(ch: MixerChannel): string {
  if (ch.label?.trim()) return ch.label.trim();
  if (ch.target === 'app') {
    const a = ch.app?.trim().replace(/\.exe$/i, '') ?? '';
    return a ? a.charAt(0).toUpperCase() + a.slice(1) : 'App';
  }
  if (ch.target === 'mic') return ch.deviceName ?? 'Mic';
  return ch.deviceName ?? 'Volume';
}

function flash(el: HTMLElement, cls: string) {
  el.classList.remove(cls);
  void el.offsetWidth;
  el.classList.add(cls);
}

/**
 * One bar of a mixer key. Same feel as a slider key: relative vertical drag (the whole range over at
 * least 140px), at most one update every 60 ms, the dragged value kept until the PC confirms it, tap = mute.
 */
function MixerStrip({
  keyObj,
  pageId,
  ch,
  index,
  height,
  interactive,
  tapMute,
}: {
  keyObj: Key;
  pageId: string;
  ch: MixerChannel;
  index: number;
  height: number;
  interactive: boolean;
  tapMute: boolean;
}) {
  const src = sliderSource(ch);
  const live = useDeck((st) => (src ? st.live[src] : undefined));
  const [drag, setDrag] = useState<number | null>(null);
  const [dragging, setDragging] = useState(false);
  const [muteGuess, setMuteGuess] = useState<{ muted: boolean; at: number } | null>(null);
  const d = useRef({ pointer: -1, y: 0, x: 0, start: 0, moved: false, latest: 0, lastSent: 0, timer: 0, release: 0, sent: -1 });

  const liveLevel = live?.value;
  const liveAt = live?.at ?? 0;
  useEffect(() => {
    if (drag !== null && !dragging && liveLevel !== undefined && Math.abs(liveLevel - d.current.sent) <= 1) {
      clearTimeout(d.current.release);
      setDrag(null);
    }
    if (muteGuess && liveAt > muteGuess.at) setMuteGuess(null);
  }, [liveLevel, liveAt, drag, dragging, muteGuess]);

  const send = (v: number) => {
    d.current.lastSent = Date.now();
    sendSlider(keyObj, pageId, v, index);
  };
  const down = (e: PointerEvent<HTMLDivElement>) => {
    if (!interactive || (e.pointerType === 'mouse' && e.button !== 0)) return;
    e.stopPropagation();
    try {
      e.currentTarget.setPointerCapture(e.pointerId);
    } catch {
      /* ignore */
    }
    clearTimeout(d.current.release);
    Object.assign(d.current, { pointer: e.pointerId, x: e.clientX, y: e.clientY, start: drag ?? live?.value ?? 0, moved: false });
  };
  const move = (e: PointerEvent<HTMLDivElement>) => {
    const s = d.current;
    if (s.pointer !== e.pointerId) return;
    const dy = e.clientY - s.y;
    if (!s.moved && Math.hypot(e.clientX - s.x, dy) < 6) return;
    if (!s.moved) setDragging(true);
    s.moved = true;
    const v = Math.min(100, Math.max(0, s.start + (-dy / Math.max(height, 140)) * 100));
    s.latest = v;
    setDrag(v);
    clearTimeout(s.timer);
    const wait = 60 - (Date.now() - s.lastSent);
    if (wait <= 0) send(v);
    else s.timer = window.setTimeout(() => send(s.latest), wait);
  };
  const up = (e: PointerEvent<HTMLDivElement>, commit: boolean) => {
    const s = d.current;
    if (s.pointer !== e.pointerId) return;
    s.pointer = -1;
    const el = e.currentTarget;
    if (s.moved) {
      clearTimeout(s.timer);
      send(s.latest);
      s.sent = Math.round(s.latest);
      setDragging(false);
      s.release = window.setTimeout(() => setDrag(null), 1500);
    } else if (commit && tapMute) {
      flash(el, 'tapped');
      const wasMuted = muteGuess?.muted ?? live?.state === true;
      if (tapSlider(keyObj, pageId, index)) setMuteGuess({ muted: !wasMuted, at: Date.now() });
      else flash(el, 'failed');
    }
  };

  const level = Math.min(100, Math.max(0, drag ?? live?.value ?? 0));
  const muted = drag === null && (muteGuess?.muted ?? live?.state === true);
  const text = drag !== null ? `${Math.round(drag)}%` : live?.value === undefined ? '—' : muted ? tr('Muto') : `${Math.round(live.value)}%`;
  const color = ch.color ?? '#3b82f6';
  return (
    <div
      className={`mixer-strip${muted ? ' muted' : ''}${dragging ? ' dragging-slider' : ''}`}
      title={live?.sub}
      onPointerDown={down}
      onPointerMove={move}
      onPointerUp={(e) => up(e, true)}
      onPointerCancel={(e) => up(e, false)}
    >
      <div className="mixer-track">
        <div
          className="slider-fill"
          style={{
            backgroundColor: muted ? '#5b6170' : color,
            opacity: muted ? 0.45 : 0.7,
            transform: `scaleY(${level / 100})`,
            transformOrigin: 'bottom',
          }}
        />
        <span className="mixer-value">{text}</span>
      </div>
      <span className="mixer-name">{channelName(ch)}</span>
    </div>
  );
}

/** The bars of a mixer key. interactive = false in edit mode (the key is selected / moved instead). */
export function MixerBars({ k, pageId, height, interactive }: { k: Key; pageId: string; height: number; interactive: boolean }) {
  const channels = k.mixer?.channels ?? [];
  const fontSize = Math.max(9, Math.min(13, height / 9));
  return (
    <div className="mixer-bars" style={{ fontSize }}>
      {channels.map((ch, i) => (
        <MixerStrip
          key={i}
          keyObj={k}
          pageId={pageId}
          ch={ch}
          index={i}
          height={height}
          interactive={interactive}
          tapMute={k.mixer?.tapMute !== false}
        />
      ))}
      {channels.length === 0 && <span className="muted small">{tr('Aggiungi i canali')}</span>}
    </div>
  );
}
