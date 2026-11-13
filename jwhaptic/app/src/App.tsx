import { useEffect, useState } from 'react';
import { isTauri } from '@tauri-apps/api/core';
import { listen } from '@tauri-apps/api/event';
import type { UnlistenFn } from '@tauri-apps/api/event';
import { getSnapshot, playWaveform, setEnabled, STATE_EVENT } from './api';
import type { Snapshot } from './api';
import { Icon } from './Icon';
import type { IconName } from './Icon';
import { describe, groups, title } from './waveforms';

type Page = 'home' | 'rules' | 'waveforms' | 'integrations' | 'settings';
const navigation: { page: Page; label: string; icon: IconName }[] = [
  { page: 'home', label: '홈', icon: 'home' }, { page: 'rules', label: '규칙', icon: 'rules' },
  { page: 'waveforms', label: '웨이브폼', icon: 'wave' }, { page: 'integrations', label: '연동', icon: 'agent' },
  { page: 'settings', label: '설정', icon: 'settings' },
];

export default function App() {
  const [page, setPage] = useState<Page>('home');
  const [snapshot, update] = useState<Snapshot | null>(null);
  const [error, setError] = useState('');
  const [changing, setChanging] = useState(false);
  const [playing, setPlaying] = useState<string[]>([]);
  const [search, setSearch] = useState('');

  useEffect(() => {
    let disposed = false;
    let unlisten: UnlistenFn | undefined;
    async function connect() {
      if (!isTauri()) { setError('데스크톱 앱에서 실행해 주세요. 터미널: npm run tauri dev'); return; }
      try {
        const stop = await listen<Snapshot>(STATE_EVENT, event => { if (!disposed) update(event.payload); });
        if (disposed) { stop(); return; }
        unlisten = stop;
        const initial = await getSnapshot();
        if (!disposed) update(initial);
      } catch (e) { if (!disposed) setError(String(e)); }
    }
    void connect();
    return () => { disposed = true; unlisten?.(); };
  }, []);

  async function toggle() {
    if (!snapshot || changing) return;
    setChanging(true);
    try { update(await setEnabled(!snapshot.enabled)); setError(''); }
    catch (e) { setError(String(e)); }
    finally { setChanging(false); }
  }
  async function play(name: string) {
    if (playing.includes(name)) return;
    setPlaying(previous => [...previous, name]);
    try { await playWaveform(name); setError(''); }
    catch (e) { setError(String(e)); }
    finally { setPlaying(previous => previous.filter(n => n !== name)); }
  }

  const plugin = snapshot?.plugin;
  const visible = [...new Set(plugin?.waveforms ?? [])].filter(id => `${id} ${title(id)}`.toLowerCase().includes(search.trim().toLowerCase()));
  const selected = navigation.find(item => item.page === page)!;

  function navButton(item: typeof navigation[number]) {
    return <button key={item.page} className={`nav-item ${page === item.page ? 'selected' : ''}`} aria-current={page === item.page ? 'page' : undefined} onClick={() => setPage(item.page)}><Icon name={item.icon} /><span>{item.label}</span></button>;
  }
  return <div className="shell">
    <aside className="sidebar" aria-label="주 탐색">
      <div className="brand"><span className="brand-mark"><Icon name="wave" /></span>JwHaptic</div>
      <nav>{navigation.filter(item => item.page !== 'settings').map(navButton)}</nav>
      <div className="sidebar-bottom">{navButton(navigation[4])}<div className="version">버전 {snapshot?.version ?? '0.1.0'}</div></div>
    </aside>
    <main className="page-scroll" key={page}>
      <div className="page-content">
        <header className="page-header"><div><h1>{selected.label}</h1><p>{page === 'home' ? '마우스에 전해지는 작은 감각' : page === 'waveforms' ? '패턴을 찾아 직접 느껴보세요.' : '이곳에서 사용할 기능을 준비하고 있어요.'}</p></div>
          {page === 'home' && <button className="master-toggle" role="switch" aria-checked={snapshot?.enabled ?? false} aria-label="햅틱 켜기" disabled={!snapshot || changing} onClick={() => void toggle()}><span><strong>햅틱 {snapshot?.enabled ? '켜짐' : '꺼짐'}</strong><small>전체 햅틱 재생</small></span><span className={`switch ${snapshot?.enabled ? 'on' : ''}`} /></button>}
        </header>
        {error && <div className="notice error" role="alert"><span>{error}</span><button className="ghost" aria-label="알림 닫기" onClick={() => setError('')}><Icon name="close" /></button></div>}
        {page === 'home' && <>
          <div className="status-grid">
            <section className="card status-card"><div className="section-label"><Icon name="plug" /><h2>플러그인</h2></div><div className="connection"><i className={`dot ${plugin?.connected ? 'connected' : ''}`} /><strong>{!snapshot ? '상태 확인 중' : plugin?.connected ? '연결됨' : '연결 끊김'}</strong></div><span className="mono address">{plugin?.baseUrl ?? 'http://127.0.0.1:47800/'}</span><p className="secondary">사용 가능한 패턴 {plugin?.waveforms.length ?? 0}개 · 재생 응답 {plugin?.successfulPlays ?? 0}회</p>{plugin?.lastError && <p className="secondary error-text" title={plugin.lastError}>연결 또는 요청 상태를 확인해 주세요.</p>}</section>
            <section className="card placeholder-card"><h2>현재 프로필</h2><span className="placeholder-line" /><p className="secondary">다음 단계에서 구현</p></section>
            <section className="card placeholder-card"><h2>응답 지연</h2><span className="placeholder-line short" /><p className="secondary">다음 단계에서 구현</p></section>
          </div>
          <section className="group home-next"><div className="setting-row"><div><h2>나에게 맞는 감각 찾기</h2><p className="secondary">연결된 플러그인의 모든 웨이브폼을 직접 테스트할 수 있어요.</p></div><button className="neutral-button" onClick={() => setPage('waveforms')}>웨이브폼 둘러보기<Icon name="arrow" /></button></div></section>
        </>}
        {page === 'waveforms' && <>
          <div className="wave-toolbar"><label className="search"><Icon name="search" /><input type="search" value={search} onChange={e => setSearch(e.target.value)} placeholder="이름으로 찾기" aria-label="웨이브폼 이름 검색" /></label><span className="secondary" aria-live="polite">{visible.length}개 패턴</span></div>
          {!plugin?.connected && <p className="notice">플러그인 연결을 기다리고 있습니다. 연결은 자동으로 다시 확인합니다.</p>}
          {groups.map(group => {
            const items = visible.filter(id => describe(id).group === group);
            if (items.length === 0) return null;
            return <section className="wave-group" key={group}><h2 className="group-title">{group}<span>{items.length}</span></h2><div className="wave-grid">{items.map(id => <article className="card waveform-card" key={id}>
              <div className="waveform-heading"><h3 title={title(id)}>{title(id)}</h3><button className="ghost play" aria-label={`${id} 재생`} title={`${id} 재생`} disabled={!snapshot?.enabled || !plugin?.connected || plugin?.unavailableWaveforms.includes(id) || playing.includes(id)} onClick={() => void play(id)}><Icon name="play" /></button></div>
              <code className="waveform-id" title={id}>{id}</code><p className="wave-description" title={describe(id).description}>{describe(id).description ?? '\u00a0'}</p>
            </article>)}</div></section>;
          })}
          {plugin?.connected && visible.length === 0 && <div className="empty"><Icon name="search" /><h2>{search ? '검색 결과가 없어요' : '사용 가능한 패턴이 없어요'}</h2><p className="secondary">{search ? '다른 이름으로 찾아보세요.' : '플러그인의 웨이브폼 목록을 확인해 주세요.'}</p></div>}
        </>}
        {page !== 'home' && page !== 'waveforms' && <section className="group empty"><Icon name={selected.icon} /><h2>다음 단계에서 구현</h2><p className="secondary">{selected.label} 기능은 아직 연결되지 않았습니다.</p></section>}
      </div>
    </main>
  </div>;
}
