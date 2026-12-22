// State of the MCP server (Claude): switches, paths for the setup snippets, and the AI changes that can be undone.
import { create } from 'zustand';

export interface McpBackup {
  profileId: string;
  profileName: string;
  tool: string;
  summary: string;
  at: number;
}

export interface McpInfo {
  enabled: boolean;
  http: boolean;
  exePath: string;
  port: number;
  os: 'windows' | 'mac' | 'linux';
  /** Only in the editor window of the PC. */
  token?: string;
}

interface McpState {
  info: McpInfo | null;
  /** Newest first. */
  backups: McpBackup[];
}

export const useMcp = create<McpState>(() => ({ info: null, backups: [] }));
