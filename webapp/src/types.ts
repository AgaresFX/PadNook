// Canonical configuration schema (the server stores profiles as raw JSON).

export type Orientation = 'portrait' | 'landscape';
export type Align = 'start' | 'center' | 'end';

export interface GridSize {
  rows: number;
  cols: number;
}

export interface Insets {
  top: number;
  right: number;
  bottom: number;
  left: number;
}

export interface Layout {
  portrait: GridSize;
  landscape: GridSize;
  gapX: number;
  gapY: number;
  margin: Insets;
  keyShape: 'square' | 'fill';
  cornerRadius: number;
  align: { h: Align; v: Align };
  minKeySize: number;
  /** Font family of the key labels (a key's own label.font wins). */
  font?: string;
}

export interface Background {
  color?: string;
  imageId?: string | null;
  fit?: 'cover' | 'contain' | 'tile';
}

export interface LabelStyle {
  text: string;
  size: number;
  color: string;
  position: 'top' | 'center' | 'bottom' | 'hidden';
  align?: 'left' | 'center' | 'right';
  bold?: boolean;
  /** Font family; empty = the font of the profile or page. */
  font?: string;
}

export interface IconStyle {
  kind: 'none' | 'emoji' | 'lucide' | 'image';
  value: string;
  color?: string;
  scale?: number;
  /** Image made with the icon editor: its design, to edit it again. */
  design?: IconDesign;
}

/** Icon editor design (rendered to a PNG image). Positions and sizes are fractions of the icon. */
export interface IconDesign {
  shape: 'rounded' | 'square' | 'circle' | 'none';
  bg: string;
  bg2: string;
  gradient: boolean;
  border: number;
  borderColor: string;
  glyph: { kind: 'lucide' | 'emoji' | 'text'; value: string; color: string; size: number; dx: number; dy: number; rotate: number };
  caption: string;
  captionColor: string;
  shadow: boolean;
}

export interface KeyStyle {
  label: LabelStyle;
  icon: IconStyle;
  bg: { color: string; imageId?: string | null; /** Runtime only: image from a live source (song cover). */ url?: string };
  cornerRadius?: number | null;
  /** Animation when the key is pressed. Default 'scale'. */
  pressAnim?: PressAnim;
}

export type PressAnim = 'scale' | 'bounce' | 'ripple' | 'glow' | 'pulse' | 'none';

export interface Cell {
  r: number;
  c: number;
}

export type MediaCommand =
  | 'playPause'
  | 'next'
  | 'prev'
  | 'stop'
  | 'volUp'
  | 'volDown'
  | 'volSet'
  | 'mute'
  | 'appVolUp'
  | 'appVolDown'
  | 'appVolSet'
  | 'appMute'
  | 'micMute'
  | 'output';

export interface HotkeyAction {
  type: 'hotkey';
  keys: string[];
  /** onPress only: the keys stay down while the finger is on the key. */
  hold?: boolean;
}
export interface LaunchAction {
  type: 'launch';
  target: string;
  args?: string;
  cwd?: string;
  /** What to do when the app already has a window open (default 'new'). */
  ifOpen?: 'new' | 'focus' | 'close';
  /** Process to check for ifOpen; defaults to the launched .exe. */
  app?: string;
}
export interface MediaAction {
  type: 'media';
  command: MediaCommand;
  step?: number;
  /** volSet / appVolSet: 0..100 */
  level?: number;
  /** Per-app commands: process name, e.g. "spotify". */
  app?: string;
  /** micMute: toggle (default), on = mute, off = unmute. */
  mode?: 'toggle' | 'on' | 'off';
  /** output: one device = select it, more = cycle. */
  devices?: { id: string; name: string }[];
}
export interface SoundAction {
  type: 'sound';
  command?: 'play' | 'stopAll';
  file: string;
  volume?: number;
  mode?: 'restart' | 'toggle' | 'overlap';
}
export type SystemCommand =
  | 'lock'
  | 'sleep'
  | 'hibernate'
  | 'shutdown'
  | 'restart'
  | 'cancelShutdown'
  | 'logoff'
  | 'screenshot'
  | 'snip'
  | 'desktopNext'
  | 'desktopPrev'
  | 'desktopNew'
  | 'desktopClose'
  | 'taskView'
  | 'showDesktop'
  | 'brightnessUp'
  | 'brightnessDown'
  | 'brightnessSet';
export interface SystemAction {
  type: 'system';
  command: SystemCommand;
  /** Ask on the device before running (shutdown, restart…). */
  confirm?: boolean;
  delaySec?: number;
  step?: number;
  level?: number;
  area?: 'all' | 'primary' | 'window';
  target?: 'file' | 'clipboard' | 'both';
  folder?: string;
}
export type WindowCommand =
  'maximize' | 'minimize' | 'restore' | 'toggleMax' | 'close' | 'focus' | 'topmost' | 'nextMonitor' | 'snap' | 'move';
export interface WindowAction {
  type: 'window';
  command: WindowCommand;
  /** Empty = the active window on the PC. */
  app?: string;
  /** focus: program to open if the app is not running. */
  launch?: string;
  region?: string;
  /** move: monitor (1-based, 0 = the current one), position in its work area, size (empty = keep). */
  monitor?: number;
  x?: number;
  y?: number;
  w?: number | null;
  h?: number | null;
}
export interface CounterAction {
  type: 'counter';
  name: string;
  op: 'inc' | 'dec' | 'reset' | 'set';
  step?: number;
  value?: number;
}
export interface TimerAction {
  type: 'timer';
  name: string;
  op: 'toggle' | 'start' | 'pause' | 'reset';
  mode?: 'countdown' | 'stopwatch';
  durationSec?: number;
  /** Countdown end: Windows notification on the PC (default on). */
  alertPc?: boolean;
  /** Countdown end: sound + vibration on the devices (default on). */
  alertPhone?: boolean;
}
export type ObsCommand =
  | 'streamToggle'
  | 'streamStart'
  | 'streamStop'
  | 'recordToggle'
  | 'recordPause'
  | 'replaySave'
  | 'replayToggle'
  | 'virtualCam'
  | 'scene'
  | 'muteToggle';
export interface ObsAction {
  type: 'obs';
  /** Which program: OBS Studio (default) or Streamlabs Desktop. */
  app?: 'obs' | 'slobs';
  command: ObsCommand;
  scene?: string;
  input?: string;
}
/** An HTTP request. Text fields may contain {ora} {data} {appunti} {contatore:N} {timer:N} {segreto:N}. */
export interface HttpRequestSpec {
  method: 'GET' | 'POST' | 'PUT' | 'PATCH' | 'DELETE' | 'HEAD';
  url: string;
  headers?: { name: string; value: string }[];
  bodyType?: 'none' | 'json' | 'text' | 'form';
  body?: string;
  timeoutSec?: number;
}
export interface HttpAction extends HttpRequestSpec {
  type: 'http';
}
/** HTTP dynamic keys (source "http:KEYID"): polled every intervalSec, value picked by a JSON path. */
export interface LiveHttpConfig extends HttpRequestSpec {
  intervalSec: number;
  /** e.g. current.temperature, items[0].name; empty = whole response. */
  path?: string;
}
export type TwitchCommand =
  | 'marker'
  | 'clip'
  | 'channel'
  | 'commercial'
  | 'chat'
  | 'announce'
  | 'shoutout'
  | 'raid'
  | 'raidCancel'
  | 'chatMode'
  | 'poll'
  | 'pollEnd'
  | 'prediction'
  | 'predictionLock'
  | 'predictionResolve'
  | 'predictionCancel';
export interface TwitchAction {
  type: 'twitch';
  command: TwitchCommand;
  description?: string;
  /** channel: title / category (gameId + gameName for the editor) / tags. */
  title?: string;
  gameId?: string;
  gameName?: string;
  tags?: string[];
  length?: number;
  message?: string;
  color?: 'primary' | 'blue' | 'green' | 'orange' | 'purple';
  /** shoutout / raid: channel name. */
  channel?: string;
  mode?: 'slow' | 'follower' | 'sub' | 'emote';
  set?: 'toggle' | 'on' | 'off';
  seconds?: number;
  minutes?: number;
  choices?: string[];
  durationSec?: number;
  archive?: boolean;
  outcomes?: string[];
  windowSec?: number;
  /** predictionResolve: winning outcome, 1-based. */
  outcome?: number;
}
export type StreamEventKind =
  'follow' | 'sub' | 'gift' | 'resub' | 'raid' | 'cheer' | 'redeem' | 'online' | 'offline' | 'donation' | 'superchat';
/** Streamlabs account: custom alert on the alert box, reset of the session donation total. */
export interface StreamlabsAction {
  type: 'streamlabs';
  command: 'alert' | 'resetTotal';
  alertType?: 'follow' | 'subscription' | 'donation' | 'host';
  message?: string;
  userMessage?: string;
  imageHref?: string;
  soundHref?: string;
  color?: string;
  durationMs?: number;
}
/** When an event happens: flash a key and/or run an action. */
export interface EventRule {
  id: string;
  event: StreamEventKind;
  /** redeem: reward title contains; cheer/raid/gift/resub: minimum amount. */
  filter?: string;
  flashKeyId?: string;
  flashColor?: string;
  flashSec?: number;
  action?: Action | null;
}
export type LrParam =
  | 'Exposure'
  | 'Contrast'
  | 'Highlights'
  | 'Shadows'
  | 'Whites'
  | 'Blacks'
  | 'Temperature'
  | 'Tint'
  | 'Vibrance'
  | 'Saturation'
  | 'Texture'
  | 'Clarity'
  | 'Dehaze';
export type LightroomCommand =
  | 'inc'
  | 'dec'
  | 'reset'
  | 'set'
  | 'resetAll'
  | 'autoTone'
  | 'copy'
  | 'paste'
  | 'sync'
  | 'preset'
  | 'beforeAfter'
  | 'undo'
  | 'redo'
  | 'rating'
  | 'flag'
  | 'label'
  | 'next'
  | 'prev'
  | 'module';
/** Lightroom Classic through the PadNook plugin. */
export interface LightroomAction {
  type: 'lightroom';
  command: LightroomCommand;
  param?: LrParam;
  step?: number;
  value?: number;
  preset?: string;
  rating?: number;
  flag?: 'pick' | 'reject' | 'none';
  label?: 'red' | 'yellow' | 'green' | 'blue' | 'purple' | 'none';
  module?: 'library' | 'develop' | 'map' | 'book' | 'slideshow' | 'print' | 'web';
}
export interface PluginAction {
  type: 'plugin';
  plugin: string;
  action: string;
  fields: Record<string, string | number | boolean>;
}
export interface NavigateAction {
  type: 'navigate';
  target: 'page' | 'profile' | 'back' | 'home';
  id?: string;
}

export interface TextAction {
  type: 'text';
  text: string;
}
export interface CommandAction {
  type: 'command';
  shell: 'cmd' | 'powershell';
  command: string;
  hidden: boolean;
  cwd?: string;
}
export interface MacroStep {
  action: Action | null;
  delayMs: number;
}
export interface MouseAction {
  type: 'mouse';
  op: 'click' | 'down' | 'up' | 'move' | 'moveBy' | 'scroll';
  button?: 'left' | 'right' | 'middle';
  /** click: 1 = single, 2 = double. */
  count?: number;
  /** Screen point in physical pixels; optional for click/down/up/scroll (= where the cursor is). */
  x?: number;
  y?: number;
  /** moveBy: offset in pixels. */
  dx?: number;
  dy?: number;
  /** scroll: notches, positive = up / right. */
  amount?: number;
  horizontal?: boolean;
}
export type DiscordCommand =
  'toggleMute' | 'mute' | 'unmute' | 'toggleDeaf' | 'deaf' | 'undeaf' | 'togglePtt' | 'inputVolume' | 'outputVolume' | 'join' | 'leave';
export interface DiscordAction {
  type: 'discord';
  command: DiscordCommand;
  /** inputVolume 0..100, outputVolume 0..200 */
  level?: number;
  /** join: voice channel id (Developer Mode → Copy Channel ID). */
  channelId?: string;
}
export interface DiscordInfo {
  enabled: boolean;
  clientId: string;
  hasSecret: boolean;
  hasToken: boolean;
  connected: boolean;
  authorized: boolean;
  loginPending: boolean;
  user?: string | null;
  error?: string | null;
  redirectUri: string;
}
export interface WorkspaceItem {
  kind: 'app' | 'url' | 'file' | 'folder';
  target: string;
  /** Programs only. */
  args?: string;
  /** Shown in the list (set by the capture: window or tab title). */
  name?: string;
  /** Sites: the browser process whose window gets the place. */
  app?: string;
  /** Where the window goes: monitor (1-based), offset in its work area, size; an open window is moved. */
  place?: { monitor: number; x: number; y: number; w?: number; h?: number; max?: boolean };
}
/** Programs, sites, files and folders opened together. skipOpen (default true): leave out what is already open. */
export interface WorkspaceAction {
  type: 'workspace';
  items: WorkspaceItem[];
  skipOpen?: boolean;
}
export interface MacroAction {
  type: 'macro';
  steps: MacroStep[];
  /** Starts over until the key is pressed again. */
  repeat?: boolean;
}

export type Action =
  | HotkeyAction
  | LaunchAction
  | MediaAction
  | NavigateAction
  | TextAction
  | CommandAction
  | MacroAction
  | WorkspaceAction
  | MouseAction
  | DiscordAction
  | SoundAction
  | SystemAction
  | WindowAction
  | CounterAction
  | TimerAction
  | ObsAction
  | HttpAction
  | TwitchAction
  | StreamlabsAction
  | LightroomAction
  | PluginAction
  | VariableAction
  | IfAction;

/** Sets a named variable (shared by all devices, saved on the PC). */
export interface VariableAction {
  type: 'variable';
  name: string;
  op: 'set' | 'add' | 'sub' | 'toggle' | 'reset';
  value?: string;
}

/** What a condition looks at: var:NAME, counter:NAME, toggle:KEYID, mic, vol, appvol:NAME, app.fg, app.open:NAME, time, weekday, or a live source. */
export interface Condition {
  subject: string;
  op: 'on' | 'off' | 'eq' | 'ne' | 'gt' | 'lt' | 'contains' | 'between' | 'in';
  value?: string;
  value2?: string;
}

/** Runs `then` or `else` depending on the conditions. */
export interface IfAction {
  type: 'if';
  conditions: Condition[];
  match?: 'all' | 'any';
  then: Action | null;
  else: Action | null;
}

/** An action the PC runs by itself (settings.automations). */
export interface Automation {
  id: string;
  name: string;
  enabled: boolean;
  trigger: { kind: 'condition' | 'time' | 'startup'; condition?: Condition; time?: string; days?: number[] };
  conditions?: Condition[];
  match?: 'all' | 'any';
  action: Action | null;
}

/** Value of a live source, as sent by the server. */
export interface LiveValue {
  text?: string;
  value?: number;
  state?: boolean;
  sub?: string;
  icon?: string;
  /** startedAtMs: absolute start (Twitch uptime), used instead of elapsedMs + receive time. */
  timer?: { mode: 'countdown' | 'stopwatch'; durationMs: number; elapsedMs: number; running: boolean; startedAtMs?: number };
  [k: string]: unknown;
}

/** Style applied while a rule matches. Text may contain {text} {value} {sub}. */
export interface LiveStyle {
  labelText?: string;
  labelColor?: string;
  icon?: IconStyle;
  bgColor?: string;
}

export interface LiveRule {
  /** status: HTTP status code matches value (200, 2xx, 4xx…; 0 = no response). */
  when: 'true' | 'false' | 'gt' | 'lt' | 'eq' | 'contains' | 'status';
  value?: string;
  style: LiveStyle;
}

/** Dynamic keys: the label is a template filled from a live source; rules change the look. */
export interface LiveConfig {
  /** clock, cpu, ram, gpu, gpu.temp, vram, net.down, net.up, disk:LETTER, vol, mic, audio.out, app.fg, appvol:NAME, weather:LAT,LON, counter:NAME, timer:NAME, obs.*, plugin:ID/SOURCE */
  source: string;
  /** clock: time | timeSec | date | dateTime | weekday | dayMonth */
  format?: string;
  /** weather: place name shown in the editor. */
  place?: string;
  /** Use the icon sent by the source (weather, plugins) instead of the key icon. */
  sourceIcon?: boolean;
  /** Use the image sent by the source (song cover) as the key background. */
  sourceImage?: boolean;
  /** source http:KEYID */
  http?: LiveHttpConfig;
  /** Graph of the last 60 seconds behind the label (numeric sources: cpu, gpu, net.down…). */
  graph?: boolean;
  rules: LiveRule[];
}

/** Toggle keys: the base style is the OFF look; onStyle overrides it while ON. */
export interface ToggleConfig {
  onAction: Action | null;
  offAction: Action | null;
  /** true = turning OFF runs onAction too (offAction is ignored). */
  sameAction: boolean;
  onStyle: { labelText?: string; icon?: IconStyle; bgColor?: string };
  /** Radio group name: turning one key ON turns OFF the others of the same group (in the profile). */
  group?: string;
  /** Radio group: pressing the key that is ON turns it OFF (default: it stays ON). */
  groupAllowOff?: boolean;
  /** Toggle keys that follow this one (same ON/OFF state). */
  links?: string[];
  /** Linked keys also run their own action when they change. */
  linksRun?: boolean;
}

/** Slider keys: drag to set a level on the PC. Vertical when the key is taller than wide. */
export interface SliderConfig {
  target: 'vol' | 'mic' | 'app' | 'brightness' | 'lightroom';
  /** target 'lightroom': Develop parameter (a tap resets it). */
  param?: LrParam;
  /** target 'app': process name, e.g. "spotify". */
  app?: string;
  /** target 'vol' / 'mic': device id; empty = the Windows default device. */
  device?: string;
  /** Device name, shown in the editor when the device is not connected. */
  deviceName?: string;
  /** auto (default) = vertical when the key is taller than wide. */
  orientation?: 'auto' | 'vertical' | 'horizontal';
  /** Audio targets: a tap (without dragging) toggles mute. Default true. */
  tapMute?: boolean;
  /** Fill color of the bar. */
  color?: string;
}

/** One bar of a mixer key: same targets as an audio slider. */
export interface MixerChannel {
  target: 'vol' | 'mic' | 'app';
  app?: string;
  device?: string;
  deviceName?: string;
  /** Short name under the bar; empty = derived from the target. */
  label?: string;
  color?: string;
}

/** Mixer keys: several audio bars side by side in one key (e.g. three apps). */
export interface MixerConfig {
  channels: MixerChannel[];
  /** A tap on a bar (without dragging) toggles its mute. Default true. */
  tapMute?: boolean;
}

export interface Key {
  id: string;
  span: { w: number; h: number };
  pos: { portrait?: Cell; landscape?: Cell };
  style: KeyStyle;
  kind: 'action' | 'toggle' | 'folder' | 'dynamic' | 'slider' | 'mixer';
  onPress: Action | null;
  onLongPress: Action | null;
  longPressMs?: number;
  /** Action for a quick double tap; when set, a single tap waits doubleTapMs before running onPress. */
  onDoubleTap?: Action | null;
  doubleTapMs?: number;
  folderPageId?: string;
  /** Key inside a folder: after its action runs, the deck goes back to the parent page. */
  exitFolder?: boolean;
  toggle?: ToggleConfig;
  live?: LiveConfig;
  slider?: SliderConfig;
  mixer?: MixerConfig;
}

export interface Page {
  id: string;
  name: string;
  /** soundpad = a page with only sound keys. */
  kind: 'page' | 'folder' | 'soundpad';
  layout?: Partial<Layout>;
  background?: Background | null;
  keys: Key[];
}

export interface Profile {
  id: string;
  name: string;
  /** Automatic switch: this profile is shown while one of these apps is in front on the PC. */
  auto?: { apps: string[] };
  layout: Layout;
  background: Background;
  pages: Page[];
}

export interface DeviceInfo {
  id: string;
  name: string;
  defaultProfileId: string | null;
  pairedAt: string;
  lastSeen: string;
  online: boolean;
}

export interface PluginField {
  id: string;
  label?: string;
  type?: 'text' | 'textarea' | 'number' | 'checkbox' | 'select' | 'file';
  default?: string | number | boolean;
  options?: [string, string][];
  min?: number;
  max?: number;
  placeholder?: string;
}

export interface PluginInfo {
  id: string;
  name: string;
  version?: string;
  author?: string;
  description?: string;
  actions: { id: string; name: string; description?: string; fields: PluginField[] }[];
  sources: { id: string; name: string; description?: string }[];
  /** False when the user turned the plugin off. */
  enabled?: boolean;
  /** The plugin has a program that stays running ("service" in plugin.json). */
  hasService?: boolean;
  service?: { status: PluginServiceStatus; error?: string | null } | null;
  settings?: PluginSetting[];
}

export type PluginServiceStatus = 'starting' | 'running' | 'restarting' | 'stopped' | 'failed';

/** A plugin setting: a field plus its saved value (secrets only say whether they are set). */
export interface PluginSetting extends PluginField {
  secret?: boolean;
  value?: string | number | boolean | null;
  isSet?: boolean;
}

/** What a .pdk file contains (edit.plugins.inspect). */
export interface PluginPackageInfo {
  id: string;
  name: string;
  version?: string | null;
  author?: string | null;
  description?: string | null;
  service: boolean;
  programs: string[];
  actions: number;
  sources: number;
  files: number;
  bytes: number;
  installedVersion?: string | null;
}

/** Lists from the PC for the editor (edit.info). */
export interface PcInfo {
  outputs: { id: string; name: string; isDefault: boolean }[];
  inputs?: { id: string; name: string; isDefault: boolean }[];
  sessions: string[];
  /** Apps with an audio session, with volume (0..100) and icon (data URL). */
  audioApps?: { name: string; volume: number | null; muted: boolean; icon: string | null }[];
  apps: string[];
  screenshotFolder: string;
  /** PadNook version on the PC. */
  version?: string;
  /** Windows build, e.g. 10.0.26100.0. */
  windows?: string;
  obs: {
    enabled: boolean;
    port: number;
    hasPassword: boolean;
    connected: boolean;
    error?: string | null;
    scenes?: string[];
    inputs?: string[];
  } | null;
  twitch?: TwitchInfo | null;
  slobs?: {
    enabled: boolean;
    mode: 'pipe' | 'ws';
    port: number;
    hasToken: boolean;
    connected: boolean;
    error?: string | null;
    scenes?: string[];
    inputs?: string[];
  } | null;
  streamlabs?: StreamlabsInfo | null;
  lightroom?: { connected: boolean; error?: string | null; installed: boolean; folder: string } | null;
  discord?: DiscordInfo | null;
  /** Names of the credentials stored (encrypted) on the PC; the values never leave it. */
  secrets?: string[];
}

export interface TwitchInfo {
  clientId: string;
  hasDefaultClientId: boolean;
  connected: boolean;
  login?: string | null;
  name?: string | null;
  error?: string | null;
  pending?: { userCode: string; uri: string; expiresAt: number } | null;
  missingScopes: string[];
  eventsub: { connected: boolean; error?: string | null; failed: string[] };
  rules: EventRule[];
}

export interface StreamlabsInfo {
  enabled: boolean;
  hasSocketToken: boolean;
  hasAccessToken: boolean;
  connected: boolean;
  error?: string | null;
  rules: EventRule[];
  /** Result of edit.streamlabs.test. */
  test?: string;
}
