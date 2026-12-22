// Last 60 seconds of a live value, for the graph of PC monitor keys. Sampled here once a second
// (the PC only sends a value when it changes), only for sources that a graph on screen shows.
import { useSyncExternalStore } from 'react';
import { useDeck } from '../state/store';

const POINTS = 60;
const series = new Map<string, number[]>();
const users = new Map<string, number>();
const listeners = new Set<() => void>();
let timer = 0;

function sample() {
  const live = useDeck.getState().live;
  for (const src of users.keys()) {
    const v = live[src]?.value;
    if (typeof v !== 'number' || !Number.isFinite(v)) continue;
    // A new array each time: React sees the change.
    const next = [...(series.get(src) ?? []), v];
    series.set(src, next.length > POINTS ? next.slice(-POINTS) : next);
  }
  listeners.forEach((l) => l());
}

function subscribe(src: string, listener: () => void) {
  users.set(src, (users.get(src) ?? 0) + 1);
  listeners.add(listener);
  if (!timer) timer = window.setInterval(sample, 1000);
  return () => {
    listeners.delete(listener);
    const n = (users.get(src) ?? 1) - 1;
    if (n > 0) users.set(src, n);
    else users.delete(src);
    if (!users.size) {
      clearInterval(timer);
      timer = 0;
    }
  };
}

const EMPTY: number[] = [];

/** History of a live source while the calling component is mounted (kept across page switches). */
export function useHistory(src: string | undefined): number[] {
  return useSyncExternalStore(
    (l) => (src ? subscribe(src, l) : () => {}),
    () => (src ? (series.get(src) ?? EMPTY) : EMPTY),
  );
}
