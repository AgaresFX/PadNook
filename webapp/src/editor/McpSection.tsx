// Services → Claude (MCP): turn the local MCP server on, copy the setup for Claude Desktop / Claude Code,
// and see or undo the changes Claude made. Also the "undo last AI change" button of the editor bar.
// Shown only when the PC announces the 'mcp' feature (the classic PadNook does not have it).
import { useEffect, useState } from 'react';
import { tr } from '../i18n';
import { request } from '../net/client';
import { showToast, useDeck } from '../state/store';
import { useMcp, type McpBackup, type McpInfo } from '../state/mcp';
import { Icon } from '../ui/Icon';
import { Section, Toggle } from './controls';

/** True when the PC running PadNook has the MCP server (reactive). */
export const useHasMcp = () => useDeck((s) => s.features.includes('mcp'));

function applyInfo(m: { [k: string]: unknown }) {
  const info: McpInfo = {
    enabled: !!m.enabled,
    http: !!m.http,
    exePath: String(m.exePath ?? ''),
    port: Number(m.port ?? 8766),
    os: m.os === 'mac' || m.os === 'linux' ? m.os : 'windows',
    token: typeof m.token === 'string' ? m.token : undefined,
  };
  useMcp.setState({ info, backups: (m.backups as McpBackup[]) ?? [] });
}

/** Asks the PC for the MCP state (switches, token, AI changes). */
async function loadMcp() {
  try {
    applyInfo(await request({ t: 'edit.mcp.info' }));
  } catch {
    // older PC: the section and the button stay hidden
  }
}

async function copy(text: string, what: string) {
  try {
    await navigator.clipboard.writeText(text);
    showToast(tr('Copiato: {0}', what));
  } catch {
    window.prompt(tr('Copia questo testo:'), text);
  }
}

function Snippet({ title, text, what }: { title: string; text: string; what: string }) {
  return (
    <div className="snippet">
      <div className="snippet-head">
        <span>{title}</span>
        <button type="button" className="btn ghost" onClick={() => void copy(text, what)}>
          <Icon name="copy" />
          {tr('Copia')}
        </button>
      </div>
      <pre>{text}</pre>
    </div>
  );
}

const quote = (s: string) => (/[\s"]/.test(s) ? `"${s.replace(/"/g, '\\"')}"` : s);

const CONFIG_PATH: Record<McpInfo['os'], string> = {
  windows: '%LOCALAPPDATA%\\Packages\\Claude_pzs8sxrjxfjjc\\LocalCache\\Roaming\\Claude\\claude_desktop_config.json',
  mac: '~/Library/Application Support/Claude/claude_desktop_config.json',
  linux: '~/.config/Claude/claude_desktop_config.json',
};

const when = (at: number) => new Date(at).toLocaleString(undefined, { day: 'numeric', month: 'short', hour: '2-digit', minute: '2-digit' });

export function McpSection() {
  const info = useMcp((s) => s.info);
  const backups = useMcp((s) => s.backups);
  const [busy, setBusy] = useState(false);

  useEffect(() => {
    void loadMcp();
  }, []);

  const set = async (patch: { enabled?: boolean; http?: boolean }) => {
    setBusy(true);
    try {
      applyInfo(await request({ t: 'edit.mcp.set', ...patch }));
    } catch (e) {
      showToast((e as Error).message, 'error');
    } finally {
      setBusy(false);
    }
  };

  const regenerate = async () => {
    if (!window.confirm(tr('Creare un nuovo token? Le configurazioni HTTP che usano quello attuale smetteranno di funzionare.'))) return;
    try {
      applyInfo(await request({ t: 'edit.mcp.regenerate' }));
      showToast(tr('Nuovo token creato'));
    } catch (e) {
      showToast((e as Error).message, 'error');
    }
  };

  if (!info) return null;

  const exe = info.exePath;
  const desktopJson = JSON.stringify({ mcpServers: { padnook: { command: exe, args: ['--mcp'] } } }, null, 2);
  const codeCmd = `claude mcp add --scope user padnook -- ${quote(exe)} --mcp`;
  const url = `http://127.0.0.1:${info.port}/mcp`;
  const httpCmd = `claude mcp add --scope user --transport http padnook ${url} --header "Authorization: Bearer ${info.token ?? 'TOKEN'}"`;

  return (
    <>
      <Section title="Claude (MCP)">
        <p className="muted small hint">
          {tr(
            'Con il server MCP, Claude (Claude Desktop o Claude Code su questo computer) può leggere e modificare i tuoi profili: creare tasti, pagine e cartelle, spostarli, applicare un tema. Ogni modifica passa dagli stessi controlli dell’editor, arriva subito sui dispositivi e si può annullare.',
          )}
        </p>
        <Toggle label={tr('Attiva il server MCP')} checked={info.enabled} onChange={(v) => !busy && void set({ enabled: v })} />
        {info.enabled && (
          <Toggle label={tr('Accetta anche connessioni HTTP da questo computer')} checked={info.http} onChange={(v) => !busy && void set({ http: v })} />
        )}
        <p className="muted small hint">{tr('Funziona solo da questo computer: telefoni, tablet e altri PC della rete non possono usarlo.')}</p>
      </Section>

      {info.enabled && (
        <Section title={tr('Collega Claude')}>
          <Snippet title={tr('Claude Desktop: claude_desktop_config.json')} text={desktopJson} what="claude_desktop_config.json" />
          <p className="muted small hint">
            {tr('Il file è {0}. Se la cartella non c’è, aprila da Claude Desktop: Impostazioni, sezione Sviluppatore, pulsante per modificare la configurazione.', CONFIG_PATH[info.os])}
          </p>
          <p className="muted small hint">
            {tr('Se il file ha già altri server in «mcpServers», aggiungi solo la voce «padnook». Poi chiudi e riapri Claude Desktop.')}
          </p>
          <Snippet title={tr('Claude Code: esegui nel terminale')} text={codeCmd} what="claude mcp add" />
          {info.http &&
            (info.token ? (
              <>
                <Snippet title={tr('Claude Code via HTTP (senza avviare PadNook come processo)')} text={httpCmd} what="claude mcp add" />
                <div className="button-row">
                  <button type="button" className="btn" onClick={() => void regenerate()}>
                    {tr('Crea un nuovo token')}
                  </button>
                </div>
              </>
            ) : (
              <p className="muted small hint">{tr('Il token per HTTP si vede solo nell’editor aperto sul PC.')}</p>
            ))}
          <p className="muted small hint">
            {tr('PadNook deve essere aperto mentre Claude lavora. Se sposti o aggiorni PadNook in un’altra cartella, copia di nuovo la configurazione.')}
          </p>
        </Section>
      )}

      <Section title={tr('Modifiche fatte da Claude')}>
        {backups.length === 0 ? (
          <p className="muted small hint">{tr('Nessuna modifica per ora. Prima di ogni modifica PadNook salva una copia del profilo.')}</p>
        ) : (
          <>
            <ul className="ai-changes">
              {backups.slice(0, 8).map((b, i) => (
                <li key={`${b.at}-${i}`}>
                  <span>{b.summary || b.tool}</span>
                  <span className="muted small ai-change-meta">
                    {b.profileName} · {when(b.at)}
                  </span>
                </li>
              ))}
            </ul>
            <div className="button-row">
              <button type="button" className="btn" onClick={() => void undoLastAiChange()}>
                <Icon name="history" />
                {tr('Annulla ultima modifica AI')}
              </button>
            </div>
          </>
        )}
      </Section>
    </>
  );
}

async function undoLastAiChange() {
  const last = useMcp.getState().backups[0];
  if (!last) return;
  if (!window.confirm(tr('Annullare l’ultima modifica fatta da Claude?\n«{0}»', last.summary || last.tool))) return;
  try {
    const m = await request({ t: 'edit.mcp.undo' });
    showToast(String(m.summary ?? tr('Modifica annullata')));
  } catch (e) {
    showToast((e as Error).message, 'error');
  }
}

/** Editor bar: shown only while there are AI changes to undo. */
export function AiUndoButton() {
  const hasMcp = useHasMcp();
  const last = useMcp((s) => s.backups[0]);
  useEffect(() => {
    if (hasMcp) void loadMcp();
  }, [hasMcp]);
  if (!hasMcp || !last) return null;
  return (
    <button
      type="button"
      className="btn ghost ai-undo"
      onClick={() => void undoLastAiChange()}
      title={tr('Annulla l’ultima modifica fatta da Claude: {0}', last.summary || last.tool)}
    >
      <Icon name="history" />
      <span className="hide-narrow">{tr('Annulla ultima modifica AI')}</span>
    </button>
  );
}
