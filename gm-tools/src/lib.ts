import { createSignal } from 'solid-js';
import { invoke } from '@tauri-apps/api/core';
import { toEnglish } from './messages';

export type Entry = { id: number; name: string; group: string; rarity: number };
export type Catalog = { characters: Entry[]; items: Entry[]; memories: Entry[]; limits: { rarity: number; maxLevel: number }[]; maxAffection: number; maxRank: number; maxVip: number };
export type Kind = 'character' | 'item' | 'memory' | 'money' | 'gems';
export type AccountRow = { id: number; username: string; userCode: string; createdAt: string; lastLoginAt: string; online: boolean };
export type Character = { id: number; masterId: number; level: number; rarity: number; affection: number; power: number; maxRarity: number; linked: boolean };
export type Account = {
  id: number; username: string; online: boolean; started: boolean; name: string; comment: string; code: string; rank: number; vip: number; power: number;
  money: number; gems: number; memories: number; episodesRead: number; characters: Character[]; items: { id: number; stock: number }[];
};
export type ServerStatus = { uptimeSeconds: number; accounts: number; online: number; characters: number; scenes: number; scenesReady: number; lockedEpisodes: number; playing: string[]; gameData: number; sceneRepo: string; sceneChecked?: string; sceneError?: string; sceneLatest?: { at: string; episodes: string[] }; missingRoutes: string[]; errors: string[] };
export type Status = {
  appVersion: string; serverVersion?: string; autoUpdate: boolean; installed: boolean; running: boolean; capture: boolean; busy: boolean; dataDir: string;
  gameDir?: string; pluginReady: boolean; hasSave: boolean; pluginCurrent: boolean; bepinex: boolean; address: string; saveBytes: number; saveModified: number; backups: number; lastBackup: number; latestVersion?: string; updateAvailable: boolean; webNote?: string; gameVersion?: string; gameLatest?: string; gamePrevious?: string; gamePending?: number; gameNote?: string; gameCheckedAt: number; checkedAt: number; importFrom?: string; repo: string;
};
export type Episode = { id: number; title: string; subtitle: string; memory: boolean; scenes: number[] };
export type OwnEpisode = { id: number; title: string; subtitle: string; memory: boolean; open: boolean; needs: number; affection?: number };
export type StoryRoute = { factor: number; chapter: string; route: 'A' | 'B'; a: { title: string; student: string }; b: { title: string; student: string } };
export type Code = { code: string; endDate?: string; things: { kind: Kind; id: number; quantity: number }[] };

const saved = localStorage.getItem('meru.language');
export const [language, setLanguageSignal] = createSignal<'es' | 'en'>(saved === 'en' ? 'en' : 'es');
export const setLanguage = (l: 'es' | 'en') => { localStorage.setItem('meru.language', l); document.documentElement.lang = l; setLanguageSignal(l); };
export const tr = (es: string, en: string) => (language() === 'es' ? es : en);
/** A message from src-tauri, in the language chosen. */
export const said = (text: string) => (language() === 'es' ? text : toEnglish(text));
export const num = (n: number) => n.toLocaleString(language() === 'es' ? 'es-CO' : 'en-US');

const locale = () => (language() === 'es' ? 'es-CO' : 'en-US');
/** Unix seconds or ISO text as date and time. */
export const when = (v: number | string, time = true) => new Date(typeof v === 'number' ? v * 1000 : v).toLocaleString(locale(), time ? { dateStyle: 'medium', timeStyle: 'short' } : { dateStyle: 'medium' });
export const size = (b: number) => (b >= 1048576 ? `${(b / 1048576).toFixed(1)} MB` : `${Math.round(b / 1024)} KB`);
export const duration = (s: number) => { const m = Math.floor(s / 60); return m >= 60 ? `${Math.floor(m / 60)} h ${m % 60} min` : `${m} min`; };

export const gm = <T,>(method: 'GET' | 'POST', path: string, body?: unknown) => invoke<T>('gm_request', { method, path, body: body ?? null, language: language() });

export const [toast, setToast] = createSignal<{ text: string; error: boolean }>();
let timer: number | undefined;
export function notify(text: string, error = false) {
  if (timer) window.clearTimeout(timer);
  setToast({ text: said(text), error });
  timer = window.setTimeout(() => setToast(undefined), error ? 9000 : 4000);
}
/** Runs an action and shows its message or its error. */
export async function run(action: () => Promise<unknown>): Promise<boolean> {
  try {
    const r = await action();
    const message = typeof r === 'string' ? r : (r as { message?: string } | undefined)?.message;
    if (message) notify(message);
    return true;
  } catch (e) { notify(String(e), true); return false; }
}
