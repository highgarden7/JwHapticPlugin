import { invoke } from '@tauri-apps/api/core';

export interface PluginStatus {
  connected: boolean;
  baseUrl: string;
  waveforms: string[];
  unavailableWaveforms: string[];
  successfulPlays: number;
  lastLatencyMs: number | null;
  lastError: string | null;
}
export interface Snapshot { enabled: boolean; version: string; plugin: PluginStatus }

export const STATE_EVENT = 'app-state-changed';
export const getSnapshot = () => invoke<Snapshot>('get_snapshot');
export const setEnabled = (enabled: boolean) => invoke<Snapshot>('set_enabled', { enabled });
export const playWaveform = (name: string) => invoke<void>('play_waveform', { name });
