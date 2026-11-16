export type IconName = 'home' | 'rules' | 'wave' | 'agent' | 'settings' | 'plug' | 'play' | 'search' | 'arrow' | 'close' | 'mouse' | 'up' | 'down' | 'double' | 'timer' | 'drag' | 'check';
const paths: Record<IconName, string> = {
  mouse: 'M6 9a6 6 0 0 1 12 0v6a6 6 0 0 1-12 0Zm6-6v7M6 10h12',
  up: 'm6 11 6-6 6 6M12 5v15', down: 'm6 13 6 6 6-6M12 19V4',
  double: 'm4 5 6 3-6 3M12 5l6 3-6 3M6 16h12M6 20h12',
  timer: 'M9 2h6M12 6v6l4 2M20 13a8 8 0 1 1-16 0 8 8 0 0 1 16 0',
  drag: 'm4 3 5 17 3-7 7-3ZM15 18h6m-3-3 3 3-3 3',
  check: 'm7 12 3 3 7-7M22 12a10 10 0 1 1-20 0 10 10 0 0 1 20 0',
  home: 'm3 10 9-7 9 7v10a1 1 0 0 1-1 1h-5v-7H9v7H4a1 1 0 0 1-1-1Z',
  rules: 'M8 6h13M8 12h13M8 18h13M3 6h.01M3 12h.01M3 18h.01',
  wave: 'M2 12h3l3-7 4 14 4-14 3 7h3',
  agent: 'M12 3v3M8 3h8M5 6h14v14H5ZM8 11h.01M16 11h.01M9 16h6M2 10v6M22 10v6',
  settings: 'm9 3-1 3-3 1-2 3 2 2v3l3 2 1 4h6l1-4 3-2v-3l2-2-2-3-3-1-1-3ZM9 12a3 3 0 1 0 6 0 3 3 0 1 0-6 0',
  plug: 'M8 3v5M16 3v5M6 8h12v4a6 6 0 0 1-6 6v3M9 21h6',
  play: 'm9 5 11 7-11 7Z',
  search: 'M21 21l-5-5M18 10a8 8 0 1 1-16 0 8 8 0 0 1 16 0',
  arrow: 'M4 12h16m-6-6 6 6-6 6',
  close: 'm6 6 12 12M6 18 18 6',
};
export function Icon({ name }: { name: IconName }) {
  return <svg className="icon" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="1.6" strokeLinecap="round" strokeLinejoin="round" aria-hidden="true"><path d={paths[name]} /></svg>;
}
