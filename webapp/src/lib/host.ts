// The computer running PadNook: Windows or macOS. Options and hints in the editor follow it.
import { useDeck } from '../state/store';

/** True when PadNook runs on a Mac (reactive). */
export const useMacHost = (): boolean => useDeck((s) => s.hostOs === 'mac');

/** Non-reactive check, for code outside components. */
export const isMacHost = (): boolean => useDeck.getState().hostOs === 'mac';

/** How a modifier is shown: on a Mac "Win" is ⌘ Command and "Alt" is ⌥ Option. */
export function modifierLabel(m: string, mac: boolean): string {
  if (!mac) return m;
  return ({ Ctrl: '⌃ Control', Alt: '⌥ Option', Shift: '⇧ Shift', Win: '⌘ Command' } as Record<string, string>)[m] ?? m;
}

type Groups<V extends string> = [string, [V, string][]][];

/**
 * Option groups for the host: on a Mac, options that don't exist there are hidden (except the current value,
 * so a saved action stays readable) and some are renamed. Group titles can be renamed with the same map.
 */
export function hostGroups<V extends string>(
  groups: Groups<V>,
  mac: boolean,
  hide: V[],
  rename: Record<string, string>,
  current?: V,
): Groups<V> {
  if (!mac) return groups;
  return groups
    .map(([title, items]): [string, [V, string][]] => [
      rename[title] ?? title,
      items.filter(([v]) => v === current || !hide.includes(v)).map(([v, l]): [V, string] => [v, rename[v] ?? l]),
    ])
    .filter(([, items]) => items.length > 0);
}
