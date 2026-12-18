import { labels, t } from './i18n';
export interface Step { waveform?: string; delayMs?: number }
export interface Action { waveform?: string; sequence?: Step[] }
export interface Trigger { type: string; modifiers: string[]; source: string; ignoreWhenForeground: boolean }
export interface Rule { trigger: Trigger; action: Action; enabled: boolean; minIntervalMs: number }
export interface Profile { name: string; match: { processNames: string[] } | null; inheritDefault: boolean; rules: Rule[]; wheel: { windowMs: number; slowTicks: number; stopMs: number; endWaveform: string | null }; longPressMs: number; sequenceMaxMs: number }
export interface Condition { cwdContains: string; action: Action }
export interface AgentEntry { mode: 'inherit' | 'custom' | 'off'; action?: Action; conditions: Condition[] }
export interface Config {
  version: number; enabled: boolean; pluginBaseUrl: string; fullscreenAutoDisable: boolean; profiles: Profile[];
  agents: { codexQuestionDetection: string; questionEndings: string[] };
  agentMappings: { common: Record<string, Action | null>; claude: Record<string, AgentEntry>; codex: Record<string, AgentEntry>; options: {
    suppressWhenForeground: { enabled: boolean; processNames: string[]; activeInputSeconds: number };
    dedupe: { enabled: boolean; attentionMs: number; codexQuestionMs: number };
    ducking: { enabled: boolean; preGapMs: number; tailMs: number; waveformAssumedMs: number };
    repeat: Record<string, { enabled: boolean; intervalSec: number; maxRepeats: number }>;
    reminder: { enabled: boolean; idleSec: number; activateMovePx: number; activateDelayMs: number; reactionWindowMs: number; countTicks: boolean; maxPendingMin: number; stopExpireMin: number; events: Record<string, boolean> };
    ruleOptions: Record<string, { minIntervalMs: number; suppressWhenForeground: boolean }>;
  } };
}
export interface EventResult { id: number; time: string; atMs: number; result: string; source: string; event: string; waveform: string; latencyMs: number | null; profile: string; project: string; sessionId: string; hookEventName: string; toolName: string; appliedMapping: string; classification: string; reason: string; repeat: string; receiptId: number | null }
export interface Foreground { window: number; processName: string; fullscreen: boolean }
export interface RuntimeSnapshot { revision: number; inputState: string; activeProfile: string; foreground: Foreground; inheritDefault: boolean; ducked: boolean; pendingCount: number; averageMs: number; maximumMs: number; samples: number; dropped: number; latencies: number[]; recent: EventResult[]; sources: Record<string, { lastReceived: string | null; event: string; project: string }>; serverState: string; codexToolObserved: boolean }
export interface HookPlan { source: string; path: string; before: string | null; after: string; forwardPath: string; forwardBefore: string | null; forwardAfter: string; install: boolean }
export type Change = (edit: (config: Config) => void) => void;
export type Run = (task: () => Promise<unknown>, message?: string) => void;
export const triggers: Record<string, string> = labels({ LeftDown: '왼쪽 클릭 · 누름', LeftUp: '왼쪽 클릭 · 뗌', RightDown: '오른쪽 클릭 · 누름', RightUp: '오른쪽 클릭 · 뗌', MiddleDown: '가운데 클릭', X1Down: '뒤로 버튼', X2Down: '앞으로 버튼', WheelUp: '휠 위로', WheelDown: '휠 아래로', DoubleClick: '더블클릭', LongPress: '길게 누르기', DragStart: '드래그 시작', DragEnd: '드래그 끝' });
export const agentEvents: Record<string, string> = labels({ approval: '승인 대기', question: '질문', stop: '응답 종료', idle: '입력 대기', subagentStop: '서브에이전트 완료' });
export const claudeRaw = ['SessionStart', 'Setup', 'UserPromptExpansion', 'PermissionRequest', 'PermissionDenied', 'PostToolUseFailure', 'PostToolBatch', 'MessageDisplay', 'SubagentStart', 'TaskCreated', 'TaskCompleted', 'StopFailure', 'TeammateIdle', 'InstructionsLoaded', 'ConfigChange', 'CwdChanged', 'DirectoryAdded', 'FileChanged', 'WorktreeCreate', 'WorktreeRemove', 'PreCompact', 'PostCompact', 'PreModelSwitch', 'PostModelSwitch', 'Elicitation', 'ElicitationResult', 'SessionEnd'];
export const codexRaw = ['SessionStart', 'SessionEnd', 'PreCompact', 'PostCompact', 'SubagentStart', 'SubagentStop', 'PreModelRequest', 'PostModelRequest', 'Interrupt'];
export const sourceName = (source: string) => source === 'claude' ? 'Claude' : source === 'codex' ? 'Codex' : t('마우스');
export function inputName(event: string) { const keys: Record<string, string> = { AgentDone: 'stop', AgentQuestion: 'question', AgentApproval: 'approval', AgentIdle: 'idle', AgentSubagentDone: 'subagentStop' }; return triggers[event] ?? agentEvents[keys[event]] ?? (event === 'Preview' ? t('미리보기') : event === 'WheelStop' ? t('휠 멈춤') : event.replace(/^raw\./, '')); }
export function inputIcon(event: string): import('./Icon').IconName { if (event.startsWith('Agent') || event.startsWith('raw.')) return 'agent'; if (event === 'WheelUp') return 'up'; if (event === 'WheelDown' || event === 'WheelStop') return 'down'; if (event === 'DoubleClick') return 'double'; if (event === 'LongPress') return 'timer'; if (event === 'DragStart') return 'drag'; if (event === 'DragEnd') return 'check'; return 'mouse'; }
export const clone = <T,>(value: T): T => JSON.parse(JSON.stringify(value)) as T;
export const newRule = (): Rule => ({ trigger: { type: 'LeftDown', modifiers: [], source: 'any', ignoreWhenForeground: false }, action: { waveform: 'subtle_collision' }, enabled: true, minIntervalMs: 30 });
export const supported = (source: string, key: string) => key.startsWith('raw.') ? !['raw.FileChanged', 'raw.WorktreeCreate'].includes(key) && (source === 'claude' ? claudeRaw : codexRaw).includes(key.slice(4)) : source === 'claude' || !['idle', 'subagentStop'].includes(key);
