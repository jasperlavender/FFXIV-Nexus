// Pieces shared by several screens.
import { el, icon, fill } from '/shared/dom.js';
import { store, on } from './net.js';

// ---- small event bus between screens ---------------------------------------------------------------
const subs = new Map();
export const bus = {
  on(k, f) { if (!subs.has(k)) subs.set(k, new Set()); subs.get(k).add(f); return () => subs.get(k).delete(f); },
  emit(k, v) { for (const f of [...(subs.get(k) ?? [])]) f(v); },
};

// ---- this tablet's settings, kept by app.js ---------------------------------------------------------
export const prefs = { get: () => ({}), set: () => {} };

// ---- short messages at the bottom ------------------------------------------------------------------
let toastTimer = 0;
export function toast(text, bad = false, time = bad ? 4500 : 2200) {
  let t = document.getElementById('toast');
  if (!t) { t = el('div', { id: 'toast', role: 'status' }); document.body.append(t); }
  fill(t, icon(bad ? 'triangle-alert' : 'info'), el('span', {}, text));
  t.className = bad ? 'show bad' : 'show';
  clearTimeout(toastTimer);
  toastTimer = setTimeout(() => { t.className = ''; }, time);
}

// ---- side sheet -----------------------------------------------------------------------------------
let current = null;
export function closeSheet() { current?.remove(); current = null; }
export function sheet(title, content) {
  closeSheet();
  current = el('div', { class: 'sheet-wrap', onclick: e => { if (e.target === e.currentTarget) closeSheet(); } },
    el('section', { class: 'sheet', role: 'dialog', 'aria-label': title },
      el('header', {}, el('h2', { class: 'grow' }, title), el('button', { class: 'round flat', 'aria-label': 'Close', onclick: closeSheet }, icon('x'))),
      content));
  document.body.append(current);
  return current;
}

export const seg = (now, opts, set) => el('div', { class: 'seg' }, opts.map(([k, n]) => el('button', { class: k === now ? 'on' : '', 'aria-pressed': `${k === now}`, onclick: () => set(k) }, n)));

// ---- game helpers ---------------------------------------------------------------------------------
// Game server time, from the PC, so the tablet's own clock doesn't matter.
let skew = null;
on('fates', f => {
  const s = f.now - Date.now() / 1000;
  if (skew === null || Math.abs(s - skew) > 1.5) skew = s;
});
const serverNow = () => Date.now() / 1000 + (skew ?? 0);

export const fateLive = f => f.state === 'running' || f.state === 'preparing' || f.state === 'ending';
export const fateLeft = f => f.state === 'preparing' || !f.duration || !f.start ? null : Math.max(0, f.start + f.duration - serverNow());
export const clock = s => `${Math.floor(s / 60)}:${String(Math.floor(s % 60)).padStart(2, '0')}`;
// Map.groupBy, for browsers from before late 2023.
export function group(list, key) {
  const m = new Map();
  for (const x of list) { const k = key(x); if (m.has(k)) m.get(k).push(x); else m.set(k, [x]); }
  return m;
}
export const gil = n => el('span', { class: 'gil num' }, n.toLocaleString('en-US'), el('small', {}, ' gil'));

export function fateYalms(f) {
  const p = store.pos;
  return p ? Math.hypot(f.x - p.x, f.z - p.z) : null;
}
export const yalms = d => d === null ? '' : `${Math.round(d).toLocaleString('en-US')} y`;
export function distance(m, l) {
  const p = store.pos, w = (v, o) => (v - 1024) * 100 / m.sizeFactor - o;
  return yalms(Math.hypot(w(l.x, m.offsetX) - p.x, w(l.y, m.offsetY) - p.z));
}

export const fateLevel = f => f.maxLevel > f.level ? `Lv ${f.level}–${f.maxLevel}` : `Lv ${f.level}`;

export function fateSummary(f) {
  const left = fateLeft(f);
  return [
    el('div', { class: 'row' }, el('strong', { class: 'grow' }, f.name), f.bonus && el('span', { class: 'bonus' }, icon('star'), 'Bonus')),
    el('p', { class: 'dim num' }, [fateLevel(f), left === null ? 'Not started' : `${clock(left)} left`, left === null ? null : `${f.progress}%`, yalms(fateYalms(f))].filter(Boolean).join('  ·  ')),
  ];
}
