import { invoke } from '@tauri-apps/api/core';
import type { Action, Config, HookPlan, RuntimeSnapshot } from './model';

export interface PluginStatus {
  connected: boolean;
  baseUrl: string;
  waveforms: string[];
  unavailableWaveforms: string[];
  successfulPlays: number;
  lastLatencyMs: number | null;
  lastError: string | null;
}
export interface Snapshot { enabled: boolean; version: string; plugin: PluginStatus; runtime: RuntimeSnapshot }

export const STATE_EVENT = 'app-state-changed';
export const getSnapshot = () => invoke<Snapshot>('get_snapshot');
export const setEnabled = (enabled: boolean) => invoke<Snapshot>('set_enabled', { enabled });
export const playWaveform = (name: string) => invoke<void>('play_waveform', { name });
export const getConfig = () => invoke<Config>('get_config');
export const saveConfig = (config: Config) => invoke<Config>('save_config', { config });
export const importLegacy = () => invoke<Config>('import_legacy_config');
export const preview = (action: Action) => invoke<void>('preview_action', { action });
export const reconnect = () => invoke<void>('reconnect_plugin');
export const clearPending = () => invoke<void>('clear_pending');
export const getDetail = (receiptId: number) => invoke<string | null>('get_event_detail', { receiptId });
export const previewHooks = (source: string, install: boolean) => invoke<HookPlan>('preview_hook_change', { source, install });
export const applyHooks = () => invoke<void>('apply_hook_change');
export const integrationInfo = () => invoke<Record<string, { installed: boolean; path: string }>>('integration_info');
export const testAgent = (source: string, eventKey: string, cwd: string, delayMs?: number) => invoke<void>('send_agent_test', { source, eventKey, cwd, delayMs });
export const testReminder = (source: string) => invoke<void>('reminder_test', { source });
export const openLogs = () => invoke<void>('open_log_folder');
export const copyText = (text: string) => invoke<void>('copy_text', { text });
export const setTrayLanguage = (language: string) => invoke<void>('set_tray_language', { language });
