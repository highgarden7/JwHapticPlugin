export const groups = ['정밀 보조', '진행 표시', '알림', '기타'] as const;
export type Group = typeof groups[number];
const definitions: Record<string, { group: Group; description?: string }> = {
  subtle_collision: { group: '정밀 보조', description: '가벼운 접촉, 휠 노치에 적합' },
  damp_collision: { group: '정밀 보조', description: '중간 세기, 부드럽게 감쇠' },
  sharp_collision: { group: '정밀 보조', description: '강한 충돌감' },
  damp_state_change: { group: '정밀 보조', description: '부드러운 상태 전환' },
  sharp_state_change: { group: '진행 표시', description: '짧고 또렷한 펄스' },
  completed: { group: '진행 표시', description: '작업 완료' },
  mad: { group: '진행 표시' }, firework: { group: '진행 표시' },
  knock: { group: '알림', description: '질문·확인 요청' },
  ringing: { group: '알림', description: '급한 알림' }, jingle: { group: '알림' },
};
export function describe(id: string) { return definitions[id] ?? { group: '기타' as Group }; }
export function title(id: string) { return id.replaceAll('_', ' ').replace(/\b\w/g, c => c.toUpperCase()); }
