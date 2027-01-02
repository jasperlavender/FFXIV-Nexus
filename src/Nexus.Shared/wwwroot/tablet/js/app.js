// Shell: pairing, navigation, single or split layout, connection state.
import { el, icon, fill, setText } from '/shared/dom.js';
import { on, store, link, connect, retryNow, subscribe, ask } from './net.js';
import { bus, prefs, toast, sheet, closeSheet } from './common.js';
import { mapView } from './map.js';
import { activitiesView } from './activities.js';
import { socialView } from './social.js';
import { deckView, fatesView, teleportsView, audioView, appsView, monitorView } from './views.js';

const VIEWS = {
  deck: ['Deck', 'layout-grid', deckView],
  map: ['Map', 'map', mapView],
  fates: ['FATEs', 'flame', fatesView],
  teleports: ['Teleports', 'compass', teleportsView],
  activities: ['Activities', 'list-checks', activitiesView],
  social: ['Social', 'users', socialView],
  audio: ['Audio', 'sliders-horizontal', audioView],
  apps: ['Apps', 'square-stack', appsView],
  monitor: ['Monitor', 'cpu', monitorView],
};
// These come from Nexus Suite, the separate Windows program. The game plugin alone can't offer them.
const PC = ['deck', 'audio', 'apps', 'monitor'];
const off = k => !link.pc && PC.includes(k);
const needsApp = k => toast(`${VIEWS[k][0]} isn’t available in the plugin version. Install Nexus Suite, the separate Windows program, to use it.`, false, 6000);
const ACCENTS = { aether: 'Aether blue', gold: 'Gold', ember: 'Ember', leaf: 'Leaf', violet: 'Violet' };
const DEFAULT = {
  mode: 'single', a: 'deck', b: 'map', ratio: 0.6, rail: 'left', accent: 'aether', size: 'm', motion: true,
  zoneView: 'fit', partyNames: true, mapHide: [], mapShow: ['quest', 'open', 'bill'], spoilers: false,
  presets: [
    { name: 'Map and FATEs', mode: 'split', a: 'map', b: 'fates', ratio: 0.64 },
    { name: 'Map and deck', mode: 'split', a: 'map', b: 'deck', ratio: 0.6 },
    { name: 'Deck and audio', mode: 'split', a: 'deck', b: 'audio', ratio: 0.55 },
  ],
};

const app = document.getElementById('app');
let L = load(), panes = [], focus = 0, saveTimer = 0, unsent = false, main, rail, notice, shell = null;

// A layout saved by another version may name screens this one doesn't have.
function known(l) {
  const n = { ...DEFAULT, ...l };
  if (!VIEWS[n.a]) n.a = 'deck';
  if (!VIEWS[n.b]) n.b = n.a === 'map' ? 'fates' : 'map';
  n.presets = n.presets.filter(p => VIEWS[p.a] && VIEWS[p.b]);
  return n;
}
function load() {
  try { return known(JSON.parse(localStorage.getItem('layout') ?? '{}')); } catch { return { ...DEFAULT }; }
}
prefs.get = () => L;
prefs.set = patch => { Object.assign(L, patch); save(); bus.emit('prefs'); };
function save() {
  localStorage.setItem('layout', JSON.stringify(L));
  unsent = true;
  clearTimeout(saveTimer);
  saveTimer = setTimeout(storeLayout, 600);
}

// Counts as stored only once the PC confirms it: what is sent just as the plugin and Nexus Suite swap can get lost.
async function storeLayout() {
  const sent = JSON.stringify(L), r = await ask({ t: 'layout', layout: L });
  if (r.ok && sent === JSON.stringify(L)) unsent = false;
}

// ---- layout ----------------------------------------------------------------------------------------
function look() {
  const r = document.documentElement;
  r.dataset.accent = L.accent; r.dataset.size = L.size; r.dataset.rail = L.rail; r.dataset.motion = L.motion ? 'on' : 'off';
}

function arrange() {
  look();
  const want = L.mode === 'split' && L.a !== L.b ? [L.a, L.b] : [L.a];
  if (focus >= want.length) focus = 0;
  // Reuse screens that stay, so a map isn't reloaded when the layout changes.
  const old = [...panes];
  panes = want.map(v => {
    const i = old.findIndex(p => p.name === v && p.off === off(v));
    return i >= 0 ? old.splice(i, 1)[0] : open(v);
  });
  for (const p of old) p.view.destroy();
  fill(main, panes[0].box, panes[1] && divider(), panes[1]?.box);
  ratio();
  marks();
  subscribe([...new Set(['game', ...panes.flatMap(p => p.view.topics)])]);
}

function open(name) {
  const v = off(name) ? unavailable(name) : VIEWS[name][2]();
  const box = el('section', { class: `pane pane-${name}`, 'aria-label': VIEWS[name][0] }, v.node);
  const p = { name, view: v, box, off: off(name) };
  box.addEventListener('pointerdown', () => { const i = panes.indexOf(p); if (i >= 0 && i !== focus) { focus = i; marks(); } }, true);
  return p;
}

function unavailable(name) {
  return { topics: [], destroy() {}, node: el('div', { class: 'empty' }, icon(VIEWS[name][1]), el('strong', {}, `${VIEWS[name][0]} isn’t available in the plugin version`), el('p', {}, 'You’re using the Nexus plugin for FFXIV. Nexus Suite is a separate Windows program that unlocks this screen.'), el('p', {}, 'Get it at github.com/jasperlavender/FFXIV-Nexus. Already installed? Start it on your PC.')) };
}

function ratio() {
  if (panes.length < 2) { panes[0].box.style.flex = '1 1 0'; return; }
  panes[0].box.style.flex = `${L.ratio} 1 0`;
  panes[1].box.style.flex = `${1 - L.ratio} 1 0`;
}

function divider() {
  const d = el('div', { class: 'divider', role: 'separator', 'aria-label': 'Drag to resize' }, icon('grip-vertical'));
  d.addEventListener('pointerdown', e => {
    d.setPointerCapture(e.pointerId);
    d.classList.add('drag');
    const r = main.getBoundingClientRect();
    let next = 0;
    const move = m => {
      const at = r.height > r.width ? (m.clientY - r.top) / r.height : (m.clientX - r.left) / r.width;
      const x = Math.max(0.3, Math.min(0.7, at));
      L.ratio = [0.4, 0.5, 0.6].find(s => Math.abs(s - x) < 0.012) ?? Math.round(x * 1000) / 1000;
      if (!next) next = requestAnimationFrame(() => { next = 0; ratio(); });
    };
    const up = () => {
      d.classList.remove('drag');
      d.removeEventListener('pointermove', move); d.removeEventListener('pointerup', up); d.removeEventListener('pointercancel', up);
      save();
    };
    d.addEventListener('pointermove', move); d.addEventListener('pointerup', up); d.addEventListener('pointercancel', up);
  });
  return d;
}

function marks() {
  const names = panes.map(p => p.name);
  for (const b of rail.querySelectorAll('[data-view]')) {
    b.classList.toggle('off', off(b.dataset.view));
    b.classList.toggle('on', names[focus] === b.dataset.view);
    b.classList.toggle('also', names.includes(b.dataset.view) && names[focus] !== b.dataset.view);
  }
  main.classList.toggle('split', panes.length > 1);
  panes.forEach((p, i) => p.box.classList.toggle('focus', panes.length > 1 && i === focus));
}

// In split mode the menu changes the side you touched last.
function go(name, side = focus) {
  const at = panes.findIndex(p => p.name === name);
  if (at >= 0) { focus = at; marks(); return; }
  if (side === 0) L.a = name; else L.b = name;
  focus = side;
  arrange();
  save();
}

bus.on('open', ({ view, from }) => go(view, sideOf(from)));
const sideOf = n => Math.max(0, panes.findIndex(p => p.box.contains(n)));
let passing = false;
bus.on('locate', p => {
  if (passing || panes.some(q => q.name === 'map')) return;
  go('map', panes.length > 1 ? 1 - sideOf(p.from) : 0);
  passing = true; bus.emit('locate', p); passing = false; // the new map now hears it
});

// ---- layout sheet ----------------------------------------------------------------------------------
function layoutSheet() {
  const seg = (now, opts, set) => el('div', { class: 'seg' }, opts.map(([k, n]) => el('button', { class: k === now ? 'on' : '', onclick: () => { set(k); arrange(); save(); layoutSheet(); } }, n)));
  const picker = side => el('div', { class: 'chips' }, Object.entries(VIEWS).map(([k, [n, ic]]) => el('button', {
    class: `chip${L[side] === k ? ' on' : ''}${off(k) ? ' off' : ''}`,
    onclick: () => {
      if (off(k)) return needsApp(k);
      const other = side === 'a' ? 'b' : 'a';
      if (L.mode === 'split' && L[other] === k) L[other] = L[side];
      L[side] = k; arrange(); save(); layoutSheet();
    },
  }, icon(ic), n)));
  const row = (name, c) => el('div', { class: 'set' }, el('span', { class: 'grow' }, name), c);
  sheet('Layout', el('div', { class: 'sheet-body' },
    el('h3', {}, 'Saved layouts'),
    el('div', { class: 'chips' }, L.presets.map((p, i) => el('span', { class: 'chip-pair' },
      el('button', { class: 'chip', onclick: () => { Object.assign(L, { mode: p.mode, a: p.a, b: p.b, ratio: p.ratio }); arrange(); save(); closeSheet(); } }, icon(p.mode === 'split' ? 'columns-2' : VIEWS[p.a][1]), p.name),
      el('button', { class: 'chip', 'aria-label': `Remove ${p.name}`, onclick: () => { L.presets = L.presets.filter((_, j) => j !== i); save(); layoutSheet(); } }, icon('x')))),
    L.presets.length < 6 && el('button', {
      class: 'chip', onclick: () => {
        const name = L.mode === 'split' ? `${VIEWS[L.a][0]} and ${VIEWS[L.b][0].replace(/^(?!FATE)./, c => c.toLowerCase())}` : VIEWS[L.a][0];
        if (L.presets.some(p => p.name === name && p.ratio === L.ratio)) return toast('That layout is already saved.');
        L.presets = [...L.presets, { name, mode: L.mode, a: L.a, b: L.b, ratio: L.ratio }]; save(); layoutSheet();
      },
    }, icon('plus'), 'Save current')),
    el('h3', {}, 'Screen'),
    row('Show', seg(L.mode, [['single', 'One screen'], ['split', 'Split']], k => { L.mode = k; if (L.a === L.b) L.b = L.a === 'map' ? 'fates' : 'map'; })),
    el('p', { class: 'dim' }, L.mode === 'split' ? 'Left side' : 'Screen'), picker('a'),
    L.mode === 'split' && [el('p', { class: 'dim' }, 'Right side'), picker('b')],
    el('h3', {}, 'Look'),
    row('Button size', seg(L.size, [['s', 'Small'], ['m', 'Medium'], ['l', 'Large']], k => { L.size = k; })),
    row('Menu', seg(L.rail, [['left', 'Left'], ['right', 'Right']], k => { L.rail = k; })),
    row('Animation', seg(L.motion ? 'on' : 'off', [['on', 'On'], ['off', 'Off']], k => { L.motion = k === 'on'; })),
    row('Accent', el('div', { class: 'swatches' }, Object.entries(ACCENTS).map(([k, n]) => el('button', { class: L.accent === k ? 'swatch on' : 'swatch', 'data-accent': k, 'aria-label': n, onclick: () => { L.accent = k; look(); save(); layoutSheet(); } }, L.accent === k && icon('check'))))),
    el('h3', {}, 'This tablet'),
    el('p', { class: 'dim' }, `Paired as “${link.device}”. ${link.pc ? 'Nexus Suite' : 'Nexus plugin'} ${link.version}.`),
    unpairButton()));
}

function unpairButton() {
  let armed = false;
  const b = el('button', {
    class: 'btn', onclick: async () => {
      if (!armed) { armed = true; b.textContent = 'Tap again to unpair'; b.classList.add('danger'); setTimeout(() => { armed = false; b.textContent = 'Unpair this tablet'; b.classList.remove('danger'); }, 4000); return; }
      try { await fetch('/api/unpair', { method: 'POST' }); } finally { location.reload(); }
    },
  }, 'Unpair this tablet');
  return b;
}

// ---- shell -----------------------------------------------------------------------------------------
function buildShell() {
  main = el('main', {});
  notice = el('div', { class: 'notice', hidden: true, role: 'status' });
  rail = el('nav', { 'aria-label': 'Screens' },
    Object.entries(VIEWS).map(([k, [n, ic]]) => el('button', { 'data-view': k, onclick: () => { if (off(k)) return needsApp(k); closeSheet(); go(k); } }, icon(ic), el('span', {}, n))),
    el('span', { class: 'grow' }),
    el('button', { onclick: layoutSheet }, icon('columns-2'), el('span', {}, 'Layout')));
  shell = el('div', { class: 'shell' }, rail, el('div', { class: 'body' }, notice, main));
  fill(app, shell);
  arrange();
  state();
}

function state() {
  if (!shell) return;
  const sim = link.up && store.game?.simulated, old = link.up && store.game?.linkProblem;
  shell.classList.toggle('offline', !link.up);
  notice.hidden = link.up && !sim && !old;
  notice.className = `notice ${sim ? 'sim' : ''}`;
  if (!link.up) return offline();
  lost = null;
  if (old) fill(notice, icon('triangle-alert'), el('span', { class: 'grow' }, old));
  else if (sim) fill(notice, icon('bug'), el('span', { class: 'grow' }, 'SIMULATED DATA. This is a test source, not your game.'));
}

// Built once and then only changed, so a tap on a button can't land on one that was just replaced.
let lost = null;
function offline() {
  if (!lost) {
    const text = el('span', { class: 'grow' }), label = el('span'), reload = el('button', { class: 'btn small', onclick: () => location.reload() }, 'Reload');
    lost = { text, label, reload };
    fill(notice, icon('wifi-off'), text, el('button', { class: 'btn small', onclick: () => { lost.tapped = Date.now(); retryNow(); offline(); } }, label), reload);
  }
  const long = Date.now() - link.since > 15000;
  setText(lost.text, !link.pc ? 'Waiting for FFXIV. This reconnects once the game is running.' : long ? 'Still not connected. Is your PC on, with Nexus running, and on the same Wi-Fi? Nexus keeps trying.' : 'Not connected to your PC. Reconnecting…');
  setText(lost.label, link.trying && Date.now() - (lost.tapped ?? 0) < 8000 ? 'Trying…' : 'Try now');
  lost.reload.hidden = !long;
}
setInterval(() => { if (shell && lost && !link.up) offline(); }, 1000);

// ---- pairing ---------------------------------------------------------------------------------------
// The name shown in the PC's list of tablets.
async function deviceName() {
  try {
    const m = (await navigator.userAgentData?.getHighEntropyValues(['model']))?.model;
    if (m) return m.slice(0, 30);
  } catch { /* not offered by this browser */ }
  const ua = navigator.userAgent;
  if (/iPad/.test(ua) || (/Macintosh/.test(ua) && navigator.maxTouchPoints > 1)) return 'iPad';
  return ua.match(/Android [^;)]*; ([^;)]{2,30}?)(?: Build|\)|;)/)?.[1] ?? 'Tablet';
}
// ---------------------------------------------------------------------------------------
function pairPage() {
  shell = null;
  panes.forEach(p => p.view.destroy()); panes = [];
  let code = '';
  const boxes = Array.from({ length: 6 }, () => el('span')), msg = el('p', { class: 'dim', role: 'status' }, link.pc ? 'On your PC, open Nexus Suite’s settings from the tray icon and choose “Pair a tablet”.' : 'In FFXIV, type /nexus in the chat and choose “Pair a tablet”.');
  const show = () => boxes.forEach((b, i) => { setText(b, code[i] ?? ''); b.classList.toggle('next', i === code.length); });
  let busy = false;
  const key = async k => {
    if (busy) return;
    if (k === 'back') code = code.slice(0, -1);
    else if (code.length < 6) code += k;
    show();
    if (code.length < 6) return;
    busy = true;
    setText(msg, 'Pairing…');
    let text = 'Could not reach the PC. Try again.';
    try {
      const r = await fetch('/api/pair', { method: 'POST', headers: { 'content-type': 'application/json' }, body: JSON.stringify({ code, name: await deviceName() }) });
      if (r.ok) { setText(msg, 'Paired.'); return connect(); }
      const j = await r.json().catch(() => ({}));
      text = { Wrong: 'That code isn’t right. Check it and try again.', TooMany: 'Too many wrong tries. Make a new code on your PC.', NoCode: 'No code is active. Make a new one on your PC.' }[j.reason] ?? text;
    } catch { /* message above */ }
    busy = false; code = ''; show(); setText(msg, text);
  };
  const pad = [1, 2, 3, 4, 5, 6, 7, 8, 9, null, 0, 'back'].map(k => k === null ? el('span') : el('button', { onclick: () => key(`${k}`), 'aria-label': k === 'back' ? 'Delete' : `${k}` }, k === 'back' ? icon('chevron-left') : `${k}`));
  fill(app, el('div', { class: 'pair' }, el('div', {}, el('img', { src: '/shared/icon.png', alt: '', class: 'logo' }), el('h1', {}, 'Pair with your PC'), msg, el('div', { class: 'code num' }, boxes)), el('div', { class: 'pad-keys num' }, pad)));
  show();
}

function waitingPage() {
  fill(app, el('div', { class: 'empty' }, el('img', { src: '/shared/icon.png', alt: '', class: 'logo' }), el('strong', {}, 'Looking for your PC'), el('p', {}, 'Nexus connects by itself once FFXIV with the Nexus plugin, or Nexus Suite, is running on your PC.')));
}

// ---- keep the screen on while connected --------------------------------------------------------------
let lock = null;
async function awake() {
  const want = !document.hidden && (link.up || Date.now() - link.since < 10 * 60000);
  if (want && !lock) {
    try { lock = await navigator.wakeLock.request('screen'); lock.addEventListener('release', () => { lock = null; }); } catch { lock = null; }
  } else if (!want && lock) lock.release();
}
// In the kiosk app the screen always stays on, so go dark instead once the PC has been away for a while.
let night = null, before = 0;
function rest() {
  const dark = !link.up && link.paired !== false && Date.now() - link.since > 10 * 60000 && Date.now() - touched > 60000;
  if (dark === !!night) return;
  const k = window.WebviewKioskBrightnessInterface;
  if (dark) {
    night = el('div', { class: 'night' });
    document.body.append(night);
    try { before = k?.getBrightness() ?? 0; k?.setBrightness(1); } catch { /* not in the kiosk app */ }
  } else {
    night.remove(); night = null;
    try { k?.setBrightness(before); } catch { /* not in the kiosk app */ }
  }
}
let touched = 0;
addEventListener('pointerdown', () => { touched = Date.now(); rest(); }, true);
on('link', rest);
setInterval(() => { awake(); rest(); }, 15000);
document.addEventListener('visibilitychange', awake);

on('link', () => { state(); awake(); });
on('trying', () => { if (shell && !link.up) state(); });
on('game', state);
on('problem', t => toast(t, true));
on('layout', l => {
  // A new tablet starts with a screen it can actually use.
  if (!l && off(L.a)) Object.assign(L, { a: 'map', b: 'fates' });
  // A change the PC hasn't stored yet is newer than what it just sent.
  if (l && !unsent) { L = known(l); bus.emit('prefs'); localStorage.setItem('layout', JSON.stringify(L)); } else save();
  if (shell) arrange(); else buildShell();
});
on('paired', p => { if (!p) pairPage(); });
addEventListener('contextmenu', e => e.preventDefault());

look();
waitingPage();
connect();
