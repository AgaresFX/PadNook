// Fonts for key labels. The built-in ones ship with PadNook (latin subset, SIL Open Font License), so they
// look the same on every phone; the browser downloads a font only when a key uses it. PC fonts come from
// the PC and show only on devices that have them, otherwise the label falls back to the system font.
import '@fontsource/inter/latin-600.css';
import '@fontsource/inter/latin-700.css';
import '@fontsource/montserrat/latin-600.css';
import '@fontsource/montserrat/latin-700.css';
import '@fontsource/poppins/latin-600.css';
import '@fontsource/poppins/latin-700.css';
import '@fontsource/oswald/latin-600.css';
import '@fontsource/oswald/latin-700.css';
import '@fontsource/roboto-slab/latin-600.css';
import '@fontsource/roboto-slab/latin-700.css';
import '@fontsource/jetbrains-mono/latin-600.css';
import '@fontsource/jetbrains-mono/latin-700.css';
import '@fontsource/orbitron/latin-600.css';
import '@fontsource/orbitron/latin-700.css';
import '@fontsource/bebas-neue/latin-400.css';
import '@fontsource/press-start-2p/latin-400.css';
import '@fontsource/permanent-marker/latin-400.css';

export const BUILTIN_FONTS = [
  'Inter',
  'Montserrat',
  'Poppins',
  'Oswald',
  'Bebas Neue',
  'Roboto Slab',
  'JetBrains Mono',
  'Orbitron',
  'Press Start 2P',
  'Permanent Marker',
];

/** CSS font-family for a label font; undefined = the default font. */
export function fontStack(family?: string | null): string | undefined {
  const f = family?.replace(/["\\]/g, '').trim();
  return f ? `"${f}", system-ui, sans-serif` : undefined;
}
