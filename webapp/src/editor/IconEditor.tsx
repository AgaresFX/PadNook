import { tr } from '../i18n';
import { useRef, useState } from 'react';
import { rasterizeSvg, uploadBlob } from '../lib/images';
import { useLucide } from '../lib/lucide';
import { showToast } from '../state/store';
import type { IconDesign } from '../types';
import { ColorField, Segmented, Slider, Toggle } from './controls';
import { IconPicker } from './pickers';

const SIZE = 256;

export function defaultDesign(hint?: { bg?: string; glyph?: string }): IconDesign {
  return {
    shape: 'rounded',
    bg: hint?.bg && hint.bg !== '#2b2f3a' ? hint.bg : '#3b82f6',
    bg2: '#8b5cf6',
    gradient: true,
    border: 0,
    borderColor: '#ffffff',
    glyph: { kind: 'lucide', value: hint?.glyph || 'Star', color: '#ffffff', size: 0.55, dx: 0, dy: 0, rotate: 0 },
    caption: '',
    captionColor: '#ffffff',
    shadow: true,
  };
}

/** The icon as an SVG (used both for the live preview and, serialized, for the PNG export). */
function DesignSvg({ d, svgRef }: { d: IconDesign; svgRef?: React.Ref<SVGSVGElement> }) {
  const icons = useLucide();
  const g = d.glyph;
  const pad = d.shape === 'none' ? 0 : 8;
  const inner = SIZE - pad * 2;
  const r = d.shape === 'circle' ? inner / 2 : d.shape === 'rounded' ? inner * 0.22 : 0;
  const caption = d.caption.trim();
  const glyphSize = SIZE * g.size;
  // With a caption the glyph moves up a little to leave room for the text.
  const cx = SIZE / 2 + g.dx * SIZE;
  const cy = SIZE / 2 + g.dy * SIZE - (caption ? SIZE * 0.08 : 0);
  const Lucide = g.kind === 'lucide' ? icons?.[g.value] : undefined;
  const fill = d.gradient ? 'url(#pn-grad)' : d.bg;
  return (
    <svg ref={svgRef} xmlns="http://www.w3.org/2000/svg" width={SIZE} height={SIZE} viewBox={`0 0 ${SIZE} ${SIZE}`}>
      <defs>
        <linearGradient id="pn-grad" x1="0" y1="0" x2="1" y2="1">
          <stop offset="0" stopColor={d.bg} />
          <stop offset="1" stopColor={d.bg2} />
        </linearGradient>
        <filter id="pn-shadow" x="-20%" y="-20%" width="140%" height="140%">
          <feDropShadow dx="0" dy="4" stdDeviation="5" floodColor="#000" floodOpacity="0.35" />
        </filter>
      </defs>
      {d.shape !== 'none' && (
        <rect
          x={pad}
          y={pad}
          width={inner}
          height={inner}
          rx={r}
          fill={fill}
          stroke={d.border > 0 ? d.borderColor : 'none'}
          strokeWidth={d.border}
        />
      )}
      <g filter={d.shadow ? 'url(#pn-shadow)' : undefined} transform={`rotate(${g.rotate} ${cx} ${cy})`}>
        {g.kind === 'lucide' && Lucide && (
          <Lucide {...({ x: cx - glyphSize / 2, y: cy - glyphSize / 2 } as object)} size={glyphSize} color={g.color} strokeWidth={2} />
        )}
        {(g.kind === 'emoji' || g.kind === 'text') && (
          <text
            x={cx}
            y={cy}
            textAnchor="middle"
            dominantBaseline="central"
            fontSize={g.kind === 'emoji' ? glyphSize * 0.9 : glyphSize * 0.7}
            fontWeight={700}
            fontFamily="'Segoe UI', 'Segoe UI Emoji', system-ui, sans-serif"
            fill={g.color}
          >
            {g.value}
          </text>
        )}
      </g>
      {caption && (
        <text
          x={SIZE / 2}
          y={SIZE * 0.86}
          textAnchor="middle"
          dominantBaseline="central"
          fontSize={SIZE * 0.13}
          fontWeight={700}
          fontFamily="'Segoe UI', system-ui, sans-serif"
          fill={d.captionColor}
        >
          {caption}
        </text>
      )}
    </svg>
  );
}

/**
 * Icon editor: shape and background (solid or gradient), border, a glyph (icon, emoji or text) with
 * color/size/position/rotation, an optional caption. Saved as a PNG image; the design stays on the key
 * so it can be edited again.
 */
export function IconEditor({
  initial,
  onSave,
  onClose,
}: {
  initial: IconDesign;
  onSave: (imageId: string, design: IconDesign) => void;
  onClose: () => void;
}) {
  const [d, setD] = useState<IconDesign>(initial);
  const [picking, setPicking] = useState(false);
  const [saving, setSaving] = useState(false);
  const svgRef = useRef<SVGSVGElement>(null);
  const set = (patch: Partial<IconDesign>) => setD((x) => ({ ...x, ...patch }));
  const setG = (patch: Partial<IconDesign['glyph']>) => setD((x) => ({ ...x, glyph: { ...x.glyph, ...patch } }));
  const g = d.glyph;

  const save = async () => {
    if (!svgRef.current) return;
    setSaving(true);
    try {
      const xml = new XMLSerializer().serializeToString(svgRef.current);
      const png = await rasterizeSvg(new Blob([xml], { type: 'image/svg+xml' }), 512);
      onSave(await uploadBlob(png), d);
    } catch (e) {
      showToast(tr('Salvataggio non riuscito: {0}', (e as Error).message), 'error', 4000);
    } finally {
      setSaving(false);
    }
  };

  return (
    <div className="overlay center" onPointerDown={(e) => e.target === e.currentTarget && onClose()}>
      <div className="dialog icon-editor">
        <div className="panel-head">
          <div className="dialog-title">{tr('Editor di icone')}</div>
          <button className="btn ghost" onClick={onClose}>
            {tr('Chiudi')}
          </button>
        </div>
        <div className="icon-editor-body">
          <div className="icon-editor-preview">
            <div className="icon-editor-canvas">
              <DesignSvg d={d} svgRef={svgRef} />
            </div>
            <button type="button" className="btn primary" disabled={saving} onClick={() => void save()}>
              {saving ? tr('Salvataggio…') : tr('Usa questa icona')}
            </button>
          </div>
          <div className="icon-editor-controls">
            <div className="field">
              <span className="muted small">{tr('Forma')}</span>
              <Segmented
                value={d.shape}
                options={[
                  ['rounded', tr('Arrotondata')],
                  ['square', tr('Quadrata')],
                  ['circle', tr('Cerchio')],
                  ['none', tr('Nessuna')],
                ]}
                onChange={(shape) => set({ shape })}
              />
            </div>
            {d.shape !== 'none' && (
              <>
                <div className="field">
                  <span className="muted small">{d.gradient ? tr('Colore iniziale') : tr('Colore di sfondo')}</span>
                  <ColorField value={d.bg} onChange={(bg) => set({ bg })} />
                </div>
                <Toggle label={tr('Sfumatura')} checked={d.gradient} onChange={(gradient) => set({ gradient })} />
                {d.gradient && (
                  <div className="field">
                    <span className="muted small">{tr('Colore finale')}</span>
                    <ColorField value={d.bg2} onChange={(bg2) => set({ bg2 })} />
                  </div>
                )}
                <Slider label={tr('Bordo')} value={d.border} min={0} max={16} onChange={(border) => set({ border })} />
                {d.border > 0 && <ColorField value={d.borderColor} onChange={(borderColor) => set({ borderColor })} />}
              </>
            )}

            <div className="field">
              <span className="muted small">{tr('Simbolo')}</span>
              <Segmented
                value={g.kind}
                options={[
                  ['lucide', tr('Icona')],
                  ['emoji', 'Emoji'],
                  ['text', tr('Testo')],
                ]}
                onChange={(kind) => setG({ kind, value: kind === 'lucide' ? 'Star' : kind === 'emoji' ? '⭐' : 'A' })}
              />
            </div>
            {g.kind === 'lucide' ? (
              <button type="button" className="btn" onClick={() => setPicking(true)}>
                {tr('Scegli icona… ({0})', g.value)}
              </button>
            ) : (
              <input
                className={g.kind === 'emoji' ? 'input emoji-input wide' : 'input'}
                value={g.value}
                maxLength={g.kind === 'text' ? 4 : 8}
                onChange={(e) => setG({ value: e.target.value })}
              />
            )}
            {g.kind !== 'emoji' && <ColorField value={g.color} onChange={(color) => setG({ color })} />}
            <Slider
              label={tr('Dimensione')}
              unit="%"
              value={Math.round(g.size * 100)}
              min={15}
              max={100}
              onChange={(v) => setG({ size: v / 100 })}
            />
            <Slider
              label={tr('Sposta in orizzontale')}
              unit=""
              value={Math.round(g.dx * 100)}
              min={-40}
              max={40}
              onChange={(v) => setG({ dx: v / 100 })}
            />
            <Slider
              label={tr('Sposta in verticale')}
              unit=""
              value={Math.round(g.dy * 100)}
              min={-40}
              max={40}
              onChange={(v) => setG({ dy: v / 100 })}
            />
            <Slider label={tr('Rotazione')} unit="°" value={g.rotate} min={-180} max={180} onChange={(rotate) => setG({ rotate })} />
            <Toggle label={tr('Ombra')} checked={d.shadow} onChange={(shadow) => set({ shadow })} />

            <label className="field">
              <span>{tr('Scritta sotto (facoltativa)')}</span>
              <input className="input" value={d.caption} maxLength={12} onChange={(e) => set({ caption: e.target.value })} />
            </label>
            {d.caption.trim() && <ColorField value={d.captionColor} onChange={(captionColor) => set({ captionColor })} />}
          </div>
        </div>
      </div>
      {picking && (
        <IconPicker
          onPick={(name) => {
            setG({ value: name });
            setPicking(false);
          }}
          onClose={() => setPicking(false)}
        />
      )}
    </div>
  );
}
