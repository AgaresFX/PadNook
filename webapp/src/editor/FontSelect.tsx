import { useEffect, useState } from 'react';
import { tr } from '../i18n';
import { BUILTIN_FONTS, fontStack } from '../lib/fonts';
import { request } from '../net/client';

// The PC's font list is asked once per session.
let pcFonts: Promise<string[]> | null = null;
const loadPcFonts = () =>
  (pcFonts ??= request({ t: 'edit.fonts' })
    .then((m) => ((m.fonts as string[]) ?? []).filter((f) => !BUILTIN_FONTS.includes(f)))
    .catch(() => {
      pcFonts = null;
      return [];
    }));

/** Font picker for key labels: '' = inherited (the label of the first option says from where). */
export function FontSelect({ value, onChange, inheritLabel }: { value: string; onChange: (v: string) => void; inheritLabel: string }) {
  const [pc, setPc] = useState<string[]>([]);
  useEffect(() => {
    let alive = true;
    void loadPcFonts().then((f) => alive && setPc(f));
    return () => {
      alive = false;
    };
  }, []);
  const unknown = value && !BUILTIN_FONTS.includes(value) && !pc.includes(value);
  return (
    <select className="input compact" value={value} style={{ fontFamily: fontStack(value) }} onChange={(e) => onChange(e.target.value)}>
      <option value="">{inheritLabel}</option>
      {unknown && <option value={value}>{value}</option>}
      <optgroup label={tr('Inclusi in PadNook')}>
        {BUILTIN_FONTS.map((f) => (
          <option key={f} value={f} style={{ fontFamily: fontStack(f) }}>
            {f}
          </option>
        ))}
      </optgroup>
      {pc.length > 0 && (
        <optgroup label={tr('Font del PC (solo dove sono installati)')}>
          {pc.map((f) => (
            <option key={f} value={f} style={{ fontFamily: fontStack(f) }}>
              {f}
            </option>
          ))}
        </optgroup>
      )}
    </select>
  );
}
