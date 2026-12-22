// The computer running PadNook: Windows, macOS or Linux. Options and hints in the editor follow it.
import { useDeck } from '../state/store';

export type HostOs = 'windows' | 'mac' | 'linux';

/** The host's OS (reactive). */
export const useHostOs = (): HostOs => useDeck((s) => s.hostOs);

/** Non-reactive host OS, for code outside components. */
export const hostOs = (): HostOs => useDeck.getState().hostOs;

/** True when PadNook runs on a Mac (reactive). */
export const useMacHost = (): boolean => useDeck((s) => s.hostOs === 'mac');

/** Non-reactive check, for code outside components. */
export const isMacHost = (): boolean => useDeck.getState().hostOs === 'mac';

/** The text for the host's OS: Windows is the default when a variant is missing. */
export function byHost<T>(os: HostOs, v: { windows: T; mac?: T; linux?: T }): T {
  return (os === 'mac' ? v.mac : os === 'linux' ? v.linux : undefined) ?? v.windows;
}

/** How a modifier is shown: on a Mac "Win" is ⌘ Command and "Alt" is ⌥ Option, on Linux "Win" is Super. */
export function modifierLabel(m: string, os: HostOs): string {
  if (os === 'mac') return ({ Ctrl: '⌃ Control', Alt: '⌥ Option', Shift: '⇧ Shift', Win: '⌘ Command' } as Record<string, string>)[m] ?? m;
  if (os === 'linux' && m === 'Win') return 'Super';
  return m;
}

type Groups<V extends string> = [string, [V, string][]][];

/**
 * Option groups for the host: when `apply` is true, options that don't exist there are hidden (except the current
 * value, so a saved action stays readable) and some are renamed. Group titles can be renamed with the same map.
 */
export function hostGroups<V extends string>(
  groups: Groups<V>,
  apply: boolean,
  hide: V[],
  rename: Record<string, string>,
  current?: V,
): Groups<V> {
  if (!apply) return groups;
  return groups
    .map(([title, items]): [string, [V, string][]] => [
      rename[title] ?? title,
      items.filter(([v]) => v === current || !hide.includes(v)).map(([v, l]): [V, string] => [v, rename[v] ?? l]),
    ])
    .filter(([, items]) => items.length > 0);
}
