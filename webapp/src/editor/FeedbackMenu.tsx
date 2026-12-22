import { useEffect, useRef, useState } from 'react';
import { tr } from '../i18n';
import { refreshPcInfo } from '../net/client';
import { useDeck } from '../state/store';
import { Icon, type IconName } from '../ui/Icon';

const REPO = 'https://github.com/AgaresFX/PadNook';
const CONTACT = 'https://www.agaresfx.it/contatti';

/** Where the person is using the editor, for the bug form. */
function device(): string {
  const ua = navigator.userAgent;
  if (/iPad|Macintosh/.test(ua) && navigator.maxTouchPoints > 1) return 'iPad';
  if (/iPhone/.test(ua)) return 'iPhone';
  if (/Android/.test(ua)) return 'Android';
  return 'PC';
}

function issueUrl(template: string, version?: string, windows?: string): string {
  const q = new URLSearchParams({ template });
  if (version) q.set('version', version);
  if (windows && template === 'bug.yml') q.set('windows', windows);
  return `${REPO}/issues/new?${q}`;
}

export function FeedbackMenu() {
  const [open, setOpen] = useState(false);
  const root = useRef<HTMLDivElement>(null);
  const info = useDeck((s) => s.pcInfo);
  const version = info?.version;
  const windows = info?.windows;

  useEffect(() => {
    if (!open) return;
    if (!info) void refreshPcInfo(true);
    const close = (e: PointerEvent) => {
      if (!root.current?.contains(e.target as Node)) setOpen(false);
    };
    const esc = (e: KeyboardEvent) => e.key === 'Escape' && setOpen(false);
    document.addEventListener('pointerdown', close);
    document.addEventListener('keydown', esc);
    return () => {
      document.removeEventListener('pointerdown', close);
      document.removeEventListener('keydown', esc);
    };
  }, [open]);

  const items: { icon: IconName; title: string; sub: string; href: string }[] = [
    {
      icon: 'bug',
      title: tr('Segnala un problema'),
      sub: tr('Qualcosa non funziona come dovrebbe'),
      href: issueUrl('bug.yml', version, windows),
    },
    {
      icon: 'lightbulb',
      title: tr('Suggerisci una funzione'),
      sub: tr('Un tasto, un’azione o un miglioramento'),
      href: issueUrl('feature.yml', version),
    },
    {
      icon: 'message-square',
      title: tr('Domanda o altro'),
      sub: tr('Non sai come fare qualcosa'),
      href: issueUrl('question.yml', version),
    },
  ];
  const os = useDeck((s) => s.hostOs);
  const system = windows && (os === 'windows' ? `Windows ${windows}` : os === 'mac' ? `macOS ${windows}` : windows);
  const meta = [version && `PadNook ${version}`, system, device()].filter(Boolean).join(' · ');
  const mail = `${CONTACT}?${new URLSearchParams({ msg: `${meta}\n\n` })}`;

  return (
    <div className="feedback" ref={root}>
      <button
        className={`btn ghost${open ? ' active' : ''}`}
        onClick={() => setOpen(!open)}
        aria-expanded={open}
        aria-haspopup="menu"
        title={tr('Segnala un problema o suggerisci una funzione')}
      >
        <Icon name="message-square" />
        <span className="hide-narrow">{tr('Feedback')}</span>
      </button>
      {open && (
        <div className="feedback-menu" role="menu">
          {items.map((it) => (
            <a
              key={it.icon}
              className="feedback-item"
              role="menuitem"
              href={it.href}
              target="_blank"
              rel="noreferrer"
              onClick={() => setOpen(false)}
            >
              <Icon name={it.icon} />
              <span className="feedback-text">
                <span>{it.title}</span>
                <span className="muted small">{it.sub}</span>
              </span>
            </a>
          ))}
          <div className="feedback-foot">
            <span className="muted small">{tr('Si apre GitHub, serve un account gratuito')}</span>
            <a className="feedback-alt small" href={mail} target="_blank" rel="noreferrer" onClick={() => setOpen(false)}>
              <Icon name="mail" />
              {tr('Non hai GitHub? Scrivimi dal sito')}
            </a>
          </div>
          {meta && <div className="feedback-meta">{meta}</div>}
        </div>
      )}
    </div>
  );
}
