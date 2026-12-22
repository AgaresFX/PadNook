// Profile → Tema: ready-made looks (the same themes Claude can apply through MCP). The PC computes the themed
// profile, the editor saves it like any other change, so Ctrl+Z undoes it. Shown only when the PC announces
// the 'themes' feature.
import { useEffect, useState } from 'react';
import { tr } from '../i18n';
import { request, updateProfile } from '../net/client';
import { showToast, useCurrentProfile, useDeck } from '../state/store';
import type { Profile } from '../types';
import { Section } from './controls';

interface ThemeInfo {
  id: string;
  name: string;
  description: string;
  background: string;
  key: string;
  on: string;
  label: string;
}

export function ThemeSection() {
  const profile = useCurrentProfile();
  const hasThemes = useDeck((s) => s.features.includes('themes'));
  const [themes, setThemes] = useState<ThemeInfo[] | null>(null);
  const [busy, setBusy] = useState(false);

  useEffect(() => {
    if (!hasThemes) return;
    request({ t: 'edit.themes' })
      .then((m) => setThemes((m.themes as ThemeInfo[]) ?? []))
      .catch(() => setThemes([]));
  }, [hasThemes]);

  if (!hasThemes || !profile || !themes || themes.length === 0) return null;

  const apply = async (t: ThemeInfo) => {
    setBusy(true);
    try {
      const m = await request({ t: 'edit.theme.preview', profile, themeId: t.id });
      const themed = m.profile as Profile;
      updateProfile((p) => {
        const target = p as unknown as Record<string, unknown>;
        for (const [k, v] of Object.entries(themed)) target[k] = v;
      });
      showToast(tr('Tema «{0}» applicato: Ctrl+Z per tornare indietro', t.name));
    } catch (e) {
      showToast((e as Error).message, 'error');
    } finally {
      setBusy(false);
    }
  };

  return (
    <Section title={tr('Tema')}>
      <p className="muted small hint">{tr('Cambia colori, sfondo e forma di tutti i tasti del profilo. Testi, icone e azioni restano come sono.')}</p>
      <div className="theme-list">
        {themes.map((t) => (
          <button key={t.id} type="button" className="theme-row" disabled={busy} onClick={() => void apply(t)}>
            <span className="theme-swatch" style={{ background: t.background }}>
              <i style={{ background: t.key }} />
              <i style={{ background: t.key }} />
              <i style={{ background: t.on }} />
            </span>
            <span className="theme-name">{t.name}</span>
            <span className="theme-desc muted small">{t.description}</span>
          </button>
        ))}
      </div>
    </Section>
  );
}
