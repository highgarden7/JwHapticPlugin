import { en, enBackend } from './en';
export type Language = 'ko' | 'en';
const KEY = 'highgarden-haptic-language';
function detect(): Language {
  const saved = localStorage.getItem(KEY);
  return saved === 'ko' || saved === 'en' ? saved : navigator.language.toLowerCase().startsWith('ko') ? 'ko' : 'en';
}
let language = detect();
export const getLanguage = () => language;
// App re-renders after this, so every label is read again in the new language.
export function setLanguage(next: Language) { language = next; localStorage.setItem(KEY, next); }
// Korean is the source text: t('저장') or t`${count}개`.
export function t(text: string | TemplateStringsArray, ...values: unknown[]): string {
  const key = typeof text === 'string' ? text : text.reduce((all, part, i) => `${all}{${i - 1}}${part}`);
  const found = language === 'en' && Object.hasOwn(en, key) ? en[key] : key;
  return values.length ? found.replace(/\{(\d)\}/g, (_, i) => String(values[Number(i)])) : found;
}
// A label table that follows the current language.
export function labels(source: Record<string, string>): Record<string, string> {
  const table = {};
  for (const [key, value] of Object.entries(source)) Object.defineProperty(table, key, { enumerable: true, get: () => t(value) });
  return table;
}
const backend = Object.entries(enBackend).sort(([a], [b]) => b.length - a.length);
// Messages that come from the Rust side.
export const backendText = (text: string) => language === 'ko' ? text : backend.reduce((all, [ko, english]) => all.replaceAll(ko, english), text);
