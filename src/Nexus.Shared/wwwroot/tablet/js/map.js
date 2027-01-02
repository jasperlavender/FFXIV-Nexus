// The live map: one canvas, redrawn only when something moved.
import { el, icon, fill, setIcon, setText } from '/shared/dom.js';
import { on, store, link, get } from './net.js';
import { questBody, loadQuest } from './quest.js';
import { fateLive, fateLeft, fateSummary, clock, gil, bus, prefs, seg, group, sheet, closeSheet, distance, yalms } from './common.js';

const SIZE = 2048;
export const toPx = (m, w, axis) => (w + (axis ? m.offsetY : m.offsetX)) * m.sizeFactor / 100 + 1024;
const pxToCoord = (m, px, axis) => {
  const off = axis ? m.offsetY : m.offsetX;
  const world = (px - 1024) * 100 / m.sizeFactor - off;
  return 0.02 * off + 2048 / m.sizeFactor + 0.02 * world + 1;
};
export const coordText = (m, x, y) => `X ${pxToCoord(m, x, 0).toFixed(1)}  Y ${pxToCoord(m, y, 1).toFixed(1)}`;

// ---- loading, shared by every map on screen -------------------------------------------------------
const infos = new Map(), pics = new Map(), marks = new Map();

export async function mapInfo(id) {
  if (infos.has(id)) return infos.get(id);
  const r = await get(`/api/map/${id}`);
  if (!r.ok) throw new Error('map');
  const j = await r.json();
  infos.set(id, j);
  return j;
}

function picture(id) {
  let p = pics.get(id);
  if (p) { pics.delete(id); pics.set(id, p); return p; }
  p = new Promise((ok, bad) => {
    const i = new Image();
    const fail = () => { clearTimeout(limit); if (pics.get(id) === p) pics.delete(id); i.onload = i.onerror = null; bad(new Error('picture')); };
    const limit = setTimeout(() => { fail(); i.src = ''; }, 30000);
    i.onload = () => { clearTimeout(limit); ok(i); };
    i.onerror = fail;
    i.src = `/img/map/${id}?2`; // the number makes tablets forget the all-black maps of 0.2.3 and older
  });
  pics.set(id, p);
  // Each decoded map takes about 16 MB, so only the last three are kept.
  while (pics.size > 3) pics.delete(pics.keys().next().value);
  return p;
}

function mark(id, redraw) {
  let m = marks.get(id);
  if (!m) {
    m = { img: new Image(), ok: false, wait: new Set() };
    m.img.onload = () => { m.ok = true; for (const f of m.wait) f(); m.wait.clear(); };
    m.img.onerror = () => { m.wait.clear(); setTimeout(() => marks.delete(id), 15000); };
    m.img.src = `/img/icon/${id}`;
    marks.set(id, m);
  }
  if (!m.ok) m.wait.add(redraw);
  return m.ok ? m.img : null;
}

// Party colors follow the game's own roles; the job symbol and the name or number tell members apart.
const ROLE = { tank: '#5b8def', healer: '#58b86c', dps: '#dd6660', other: '#c0a865' };
const JOB_ICONS = 62100;

// Activity places. The letter tells them apart without relying on color.
const EXTRAS = {
  quest: ['My quests', '!', '#ffd36b'], open: ['Quests to start', '?', '#f4f1e4'], bill: ['Hunt bills', 'B', '#ff9270'], log: ['Hunting log', 'H', '#dba4ff'],
  gather: ['Gathering not done', 'G', '#a5d66f'], fish: ['Fishing not done', 'F', '#7db4ff'], vista: ['Undiscovered vistas (spoilers)', 'V', '#7fe0d0'],
};

// ---- the view ------------------------------------------------------------------------------------
export function mapView() {
  const canvas = el('canvas', { class: 'map-canvas' });
  const ctx = canvas.getContext('2d', { alpha: false });
  const title = el('strong'), sub = el('span');
  const coords = el('div', { class: 'map-coords num' });
  const floors = el('div', { class: 'floors' });
  const locateIcon = icon('locate-fixed');
  const locate = el('button', { class: 'round', 'aria-label': 'Follow my position', onclick: recenter }, locateIcon);
  const card = el('div', { class: 'map-card', hidden: true });
  const empty = el('div', { class: 'empty over' });
  const node = el('div', { class: 'map' }, canvas,
    el('button', { class: 'map-title', 'aria-label': 'Choose a map', onclick: browse }, el('span', { class: 'col' }, title, sub), icon('chevron-down')),
    coords, floors,
    el('div', { class: 'map-tools' },
      el('button', { class: 'round', 'aria-label': 'Zoom in', onclick: () => zoomBy(1.6) }, icon('plus')),
      el('button', { class: 'round', 'aria-label': 'Zoom out', onclick: () => zoomBy(1 / 1.6) }, icon('minus')),
      el('button', { class: 'round', 'aria-label': 'Map options', onclick: options }, icon('layers')), locate),
    card, empty);

  let w = 0, h = 0, dpr = 1, info = null, pic = null, shown = 0, loading = 0, manual = false, follow = true, alive = true;
  let cx = 1024, cy = 1024, z = 0, floorKey = '';
  let from = null, to = null, movedAt = 0, moveFor = 100, me = null;
  let selected = null, frame = 0, lastDraw = 0, glide = null, centerOnce = false, territory = 0;
  const mates = new Map();
  let spots = [], spotsFor = 0, spotsState = '', spotsLoad = 0;
  const pointers = new Map();
  let gesture = null, hits = [];

  // A map belongs to the current zone when it is the live one; other maps never show the player.
  const live = () => store.game?.zone;
  const here = () => info && live()?.mapId === info.map.id;
  const minZoom = () => Math.min(w, h) / SIZE * 0.96;
  const clampView = () => {
    z = Math.max(minZoom(), Math.min(4, z));
    const mx = w / 2 / z, my = h / 2 / z;
    const lim = (c, m) => m >= SIZE / 2 ? SIZE / 2 : Math.max(m, Math.min(SIZE - m, c));
    cx = lim(cx, mx); cy = lim(cy, my);
  };
  const shows = layer => !prefs.get().mapHide?.includes(layer);
  const extras = () => Object.keys(EXTRAS).filter(k => prefs.get().mapShow?.includes(k));
  async function places() {
    const id = info?.map.id, mine = ++spotsLoad;
    if (!id || !extras().length) { spots = []; spotsFor = 0; return need(); }
    if (spotsFor !== id) { spots = []; spotsFor = id; }
    try {
      const j = await (await get(`/api/marks/${id}`)).json();
      if (mine !== spotsLoad || !alive) return;
      const seen = new Map();
      // Places that share a name sit side by side instead of on top of each other.
      spots = j.list.map(s => { const k = `${s.x},${s.y}`, n = seen.get(k) ?? 0; seen.set(k, n + 1); return { ...s, n, id: `${s.layer}|${k}|${s.name}` }; });
      spotsState = j.state;
      if (selected?.s?.quest) refreshQuest();
      else if (selected?.kind === 'spot') { const now = spots.find(s => s.id === selected.s.id); if (now) { selected.s = now; renderCard(); } }
    } catch { /* tried again with the next change */ }
    need();
  }
  const need = () => { if (!frame && alive) frame = requestAnimationFrame(draw); };

  async function show(id, { byHand = false, focus = null } = {}) {
    if (!id) return;
    manual = byHand && id !== live()?.mapId;
    select(null);
    if (shown === id && info) { if (focus) goTo(focus.x, focus.y); setFollowUi(); return; }
    const mine = ++loading;
    shown = id;
    node.classList.add('loading');
    try {
      const i = await mapInfo(id), p = await picture(id);
      if (mine !== loading || !alive) return;
      // Another floor of the same zone keeps following; a new zone uses the chosen behavior.
      const sameZone = info && territory === live()?.territoryId;
      info = i; pic = p; from = to = me = null; centerOnce = false; glide = null; mates.clear();
      if (focus) { follow = false; cx = focus.x; cy = focus.y; z = Math.max(z, 0.9); }
      else if (manual) wholeMap();
      else {
        territory = live()?.territoryId ?? 0;
        if (!(sameZone && follow)) enter(prefs.get().zoneView);
      }
      if (!manual && store.pos) moved(store.pos, true);
      party();
      places();
      empty.hidden = true; missed = 0;
      header();
    } catch {
      if (mine !== loading) return;
      shown = 0;
      if (!info) problem(store.game?.problem ?? 'This map could not be loaded.');
      // The live map is tried again, less and less often in case this zone has no map at all.
      if (!manual) { zoneId = 0; again = setTimeout(() => { if (alive && link.up && !zoneId) sync(); }, Math.min(60000, 4000 * 2 ** missed++)); }
    } finally {
      if (mine === loading) node.classList.remove('loading');
      need();
    }
  }

  function wholeMap() { follow = centerOnce = false; cx = cy = SIZE / 2; z = minZoom(); }
  function enter(how) {
    if (how !== 'follow' && how !== 'center') return wholeMap();
    z = Math.max(minZoom(), 0.62);
    follow = how === 'follow'; centerOnce = !follow;
  }

  function problem(text) {
    empty.hidden = false;
    fill(empty, icon('map'), el('p', {}, text), el('button', { class: 'btn', onclick: browse }, 'Browse maps'));
  }

  function header() {
    if (!info) return;
    const m = info.map;
    setText(title, m.name || 'Map');
    const inst = here() && live().instance ? `Instance ${live().instance}` : '';
    setText(sub, [m.sub, m.region, inst].filter(Boolean).join(' · '));
    const key = `${m.id}`;
    if (floorKey !== key) {
      floorKey = key;
      fill(floors, info.floors.length > 1 && info.floors.length < 13 ? info.floors.map(f =>
        el('button', { class: f.id === m.id ? 'chip on' : 'chip', onclick: () => show(f.id, { byHand: true }) }, f.sub || f.name)) : null);
    }
    setFollowUi();
  }

  function setFollowUi() {
    locate.classList.toggle('on', follow && here());
    locate.hidden = !live()?.mapId;
    if (!here()) setText(coords, '');
    setIcon(locateIcon, here() ? 'locate-fixed' : 'undo-2');
    locate.setAttribute('aria-label', here() ? 'Follow my position' : 'Back to my map');
  }

  function recenter() {
    if (!here()) return show(live()?.mapId);
    centerOnce = false;
    follow = true;
    setFollowUi();
    if (me) glideTo(me.x, me.y, Math.max(z, 0.62));
  }
  function goTo(x, y) { follow = false; setFollowUi(); glideTo(x, y, Math.max(z, 0.9)); }
  function glideTo(x, y, nz) {
    glide = { t: performance.now(), x0: cx, y0: cy, z0: z, x, y, z: nz };
    need();
  }
  function zoomBy(f) { glideTo(follow && me ? me.x : cx, follow && me ? me.y : cy, Math.max(minZoom(), Math.min(4, z * f))); }

  // Positions arrive about ten times a second; the marker is drawn gliding between them.
  function moved(p, jump) {
    if (!here() || (p.territory && p.territory !== live().territoryId)) return;
    const m = info.map, n = { x: toPx(m, p.x, 0), y: toPx(m, p.z, 1), r: p.r }, t = performance.now();
    const far = me && Math.hypot(n.x - me.x, n.y - me.y) > 120;
    moveFor = Math.max(60, Math.min(260, t - movedAt));
    from = jump || !me || far ? n : { ...me };
    to = n; movedAt = t;
    if (!me) me = { ...n };
    if (centerOnce) { centerOnce = false; cx = n.x; cy = n.y; }
    setText(coords, coordText(m, n.x, n.y));
    need();
  }

  // Party positions arrive twice a second. Only members the game gives a position for are placed.
  function party() {
    const p = store.party, now = performance.now(), seen = new Set();
    if (here() && p?.territory === live()?.territoryId) {
      p.list.forEach((q, i) => {
        if (q.you || (q.place !== 'near' && q.place !== 'party')) return;
        const x = toPx(info.map, q.x, 0), y = toPx(info.map, q.z, 1), old = mates.get(q.key), a = old && mateAt(old, now);
        const jump = !a || Math.hypot(a.x - x, a.y - y) > 120;
        mates.set(q.key, { q, n: i + 1, x0: jump ? x : a.x, y0: jump ? y : a.y, x, y, t: now });
        seen.add(q.key);
      });
    }
    for (const k of mates.keys()) if (!seen.has(k)) mates.delete(k);
    if (selected?.kind === 'member') renderCard();
    need();
  }
  const mateAt = (m, t) => { const k = Math.min(1, (t - m.t) / 520); return { x: m.x0 + (m.x - m.x0) * k, y: m.y0 + (m.y - m.y0) * k, busy: k < 1 && (m.x !== m.x0 || m.y !== m.y0) }; };

  function draw(t) {
    frame = 0;
    if (!alive || !w) return;
    const busy = pointers.size > 0 || glide;
    // Walking is smooth enough at 30 frames a second and halves the work on this tablet.
    if (!busy && t - lastDraw < 30) return need();
    lastDraw = t;
    let again = false;

    if (to) {
      const k = Math.min(1, (t - movedAt) / moveFor);
      let dr = to.r - from.r;
      dr = Math.atan2(Math.sin(dr), Math.cos(dr));
      me = { x: from.x + (to.x - from.x) * k, y: from.y + (to.y - from.y) * k, r: from.r + dr * k };
      if (k < 1) again = true;
    }
    if (glide) {
      const k = Math.min(1, (t - glide.t) / 220), e = 1 - (1 - k) ** 3;
      z = glide.z0 + (glide.z - glide.z0) * e;
      cx = glide.x0 + (glide.x - glide.x0) * e; cy = glide.y0 + (glide.y - glide.y0) * e;
      if (k < 1) again = true; else glide = null;
    } else if (follow && me && here() && !pointers.size) { cx = me.x; cy = me.y; }
    clampView();

    ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
    ctx.fillStyle = '#0a0f17';
    ctx.fillRect(0, 0, w, h);
    if (pic && info) {
      const ox = w / 2 - cx * z, oy = h / 2 - cy * z;
      ctx.imageSmoothingQuality = 'medium';
      ctx.drawImage(pic, ox, oy, SIZE * z, SIZE * z);
      if (overlay(ox, oy, t)) again = true;
    }
    if (again) need();
  }

  const taken = [];
  // Aetheryte and exit names may sit on nearby symbols; other names may not.
  const free = (x, y, bw, bh, first) => {
    for (const b of taken) if ((b[4] || !first) && x < b[0] + b[2] && x + bw > b[0] && y < b[1] + b[3] && y + bh > b[1]) return false;
    taken.push([x, y, bw, bh, true]);
    return true;
  };

  function overlay(ox, oy, t) {
    const m = info.map;
    hits = []; taken.length = 0;
    const sx = x => ox + x * z, sy = y => oy + y * z;
    const inside = (x, y, p = 60) => x > -p && y > -p && x < w + p && y < h + p;
    const isHere = here();
    const fates = isHere && shows('fates') && store.fates?.territory === live()?.territoryId ? store.fates.list.filter(fateLive) : [];

    for (const f of fates) {
      const x = sx(toPx(m, f.x, 0)), y = sy(toPx(m, f.z, 1)), r = f.radius * m.sizeFactor / 100 * z;
      if (!inside(x, y, r + 60)) continue;
      ctx.beginPath(); ctx.arc(x, y, r, 0, 7);
      ctx.fillStyle = f.bonus ? 'rgba(240,190,90,.20)' : 'rgba(120,190,255,.18)';
      ctx.strokeStyle = f.bonus ? 'rgba(250,205,110,.9)' : 'rgba(150,205,255,.8)';
      ctx.lineWidth = 1.5; ctx.fill(); ctx.stroke();
      hits.push({ kind: 'fate', id: f.id, x, y, r: 28 });
      taken.push([x - 18, y - 18, 36, 36]);
    }

    // Landmark symbols first, then names from most to least important where they fit.
    const names = [], s = Math.max(20, Math.min(34, 26 * Math.sqrt(z / 0.7)));
    for (const l of m.landmarks) {
      const x = sx(l.x), y = sy(l.y);
      if (!inside(x, y)) continue;
      const big = l.aetheryte || l.link;
      if (l.icon) {
        const i = mark(l.icon, need);
        if (i) ctx.drawImage(i, x - s / 2, y - s / 2, s, s);
        taken.push([x - s / 2, y - s / 2, s, s]);
      }
      if (big) hits.push({ kind: l.aetheryte ? 'aetheryte' : 'link', l, x, y, r: 26 });
      if (l.text) names.push({ l, x, y, rank: l.aetheryte ? 0 : l.link ? 1 : l.icon ? 3 : 2 });
    }
    names.sort((a, b) => a.rank - b.rank);
    ctx.textBaseline = 'middle'; ctx.lineJoin = 'round';
    ctx.strokeStyle = 'rgba(8,12,18,.85)'; ctx.lineWidth = 3;
    for (const n of names) {
      if (n.rank === 3 && z < 0.55) continue;
      const lines = n.l.text.split('\n'), px = n.rank === 2 ? 15 : 13;
      ctx.font = `${n.rank === 3 ? 400 : 600} ${px}px system-ui, sans-serif`;
      n.l.w ??= {};
      const tw = n.l.w[px] ??= Math.max(...lines.map(q => ctx.measureText(q).width));
      const th = lines.length * (px + 3), gap = s / 2 + 4;
      let x = n.x, y = n.y, align = 'center';
      if (n.l.icon) {
        if (n.l.side === 1) { x -= gap; align = 'right'; }
        else if (n.l.side === 3) y += gap + th / 2;
        else if (n.l.side === 4) y -= gap + th / 2;
        else { x += gap; align = 'left'; }
      }
      const left = align === 'center' ? x - tw / 2 : align === 'right' ? x - tw : x;
      if (!free(left - 2, y - th / 2, tw + 4, th, n.rank < 2)) continue;
      ctx.textAlign = align;
      ctx.fillStyle = n.rank === 0 ? '#bfe9ff' : n.rank === 1 ? '#ffe2a6' : n.rank === 2 ? '#ffffff' : '#d9e0ea';
      lines.forEach((q, i) => {
        const ly = y - th / 2 + (i + 0.5) * (px + 3);
        ctx.strokeText(q, x, ly); ctx.fillText(q, x, ly);
      });
      if (n.rank === 1) hits.push({ kind: 'link', l: n.l, x: left + tw / 2, y, r: Math.max(24, tw / 2), ry: 22 });
    }

    for (const f of fates) {
      const x = sx(toPx(m, f.x, 0)), y = sy(toPx(m, f.z, 1));
      if (!inside(x, y)) continue;
      const i = mark(f.icon, need);
      if (i) ctx.drawImage(i, x - 17, y - 17, 34, 34);
      ctx.lineWidth = 4;
      ctx.strokeStyle = 'rgba(8,12,18,.8)';
      ctx.beginPath(); ctx.arc(x, y, 21, 0, 7); ctx.stroke();
      if (f.progress > 0) {
        ctx.strokeStyle = f.bonus ? '#f5c469' : '#8fd0ff';
        ctx.beginPath(); ctx.arc(x, y, 21, -Math.PI / 2, -Math.PI / 2 + Math.PI * 2 * f.progress / 100); ctx.stroke();
      }
      const left = fateLeft(f), label = left === null ? 'Soon' : clock(left);
      ctx.font = '600 13px system-ui, sans-serif'; ctx.textAlign = 'center';
      ctx.strokeStyle = 'rgba(8,12,18,.9)'; ctx.lineWidth = 3.5;
      ctx.strokeText(label, x, y + 33);
      ctx.fillStyle = left !== null && left < 120 ? '#ffb199' : '#fff';
      ctx.fillText(label, x, y + 33);
      if (f.bonus) star(x + 17, y - 17);
    }

    const on = extras(), order = {};
    for (const s of spots) {
      if (!on.includes(s.layer) || (s.locked && s.layer !== 'vista' && !prefs.get().spoilers)) continue;
      const k = `${s.x},${s.y}`, i = order[k] = (order[k] ?? -1) + 1, x = sx(s.x) + i * 24, y = sy(s.y);
      if (!inside(x, y)) continue;
      pin(s, x, y);
      hits.push({ kind: 'spot', s, x, y, r: 22 });
    }

    if (selected) {
      const p = selectedAt();
      if (p) {
        ctx.strokeStyle = '#fff'; ctx.lineWidth = 2;
        ctx.beginPath(); ctx.arc(sx(p.x), sy(p.y), 28, 0, 7); ctx.stroke();
      }
    }

    let moving = false;
    if (isHere && shows('party')) {
      const label = prefs.get().partyNames;
      for (const m of mates.values()) {
        const p = mateAt(m, t), x = sx(p.x), y = sy(p.y);
        if (!inside(x, y)) continue;
        moving ||= p.busy;
        member(m, x, y, label);
        hits.push({ kind: 'member', key: m.q.key, x, y, r: 26 });
      }
    }
    if (me && isHere) player(sx(me.x), sy(me.y), me.r);
    return moving;
  }

  function member({ q, n }, x, y, label) {
    ctx.globalAlpha = q.unsure ? 0.55 : 1;
    ctx.beginPath(); ctx.arc(x, y, 16, 0, 7);
    ctx.fillStyle = '#0a0f17'; ctx.fill();
    ctx.beginPath(); ctx.arc(x, y, 14, 0, 7);
    ctx.fillStyle = q.hp === 0 ? '#5b6470' : ROLE[q.role]; ctx.fill();
    const i = q.jobId ? mark(JOB_ICONS + q.jobId, need) : null;
    if (i) ctx.drawImage(i, x - 10, y - 10, 20, 20);
    ctx.textAlign = 'center'; ctx.textBaseline = 'middle';
    if (!i) { ctx.font = '700 11px system-ui, sans-serif'; ctx.fillStyle = '#fff'; ctx.fillText(q.job, x, y); }
    if (q.leader) star(x + 13, y - 13);
    ctx.font = '600 13px system-ui, sans-serif';
    ctx.strokeStyle = 'rgba(8,12,18,.9)'; ctx.lineWidth = 3.5; ctx.fillStyle = '#fff';
    const text = label ? q.name : `${n}`;
    ctx.strokeText(text, x, y + 26); ctx.fillText(text, x, y + 26);
    ctx.globalAlpha = 1;
  }

  // A pin for an exact place; a dashed ring for "somewhere around this named area".
  function pin(s, x, y) {
    const [, letter, color] = EXTRAS[s.layer];
    if (s.radius * z > 16) {
      ctx.beginPath(); ctx.arc(x, y, s.radius * z, 0, 7);
      ctx.fillStyle = 'rgba(255,211,107,.18)'; ctx.fill(); ctx.strokeStyle = 'rgba(255,211,107,.8)'; ctx.lineWidth = 1.5; ctx.stroke();
    }
    // The game's own symbol shows whether it is a main, side or unlocking quest.
    const own = s.icon ? mark(s.icon, need) : null;
    if (own) return ctx.drawImage(own, x - 16, y - 16, 32, 32);
    if (s.area) {
      ctx.setLineDash([5, 4]); ctx.strokeStyle = 'rgba(8,12,18,.8)'; ctx.lineWidth = 4;
      ctx.beginPath(); ctx.arc(x, y, 18, 0, 7); ctx.stroke();
      ctx.strokeStyle = color; ctx.lineWidth = 2; ctx.stroke(); ctx.setLineDash([]);
    }
    ctx.beginPath(); ctx.moveTo(x, y - 13); ctx.lineTo(x + 13, y); ctx.lineTo(x, y + 13); ctx.lineTo(x - 13, y); ctx.closePath();
    ctx.strokeStyle = 'rgba(8,12,18,.9)'; ctx.lineWidth = 3; ctx.stroke();
    ctx.fillStyle = color; ctx.fill();
    ctx.font = '700 13px system-ui, sans-serif'; ctx.textAlign = 'center'; ctx.textBaseline = 'middle';
    ctx.fillStyle = '#10151d'; ctx.fillText(letter, x, y + 1);
  }

  function star(x, y) {
    ctx.beginPath();
    for (let i = 0; i < 10; i++) {
      const a = -Math.PI / 2 + i * Math.PI / 5, r = i % 2 ? 4 : 9;
      ctx.lineTo(x + Math.cos(a) * r, y + Math.sin(a) * r);
    }
    ctx.closePath();
    ctx.strokeStyle = '#241a05'; ctx.lineWidth = 3; ctx.stroke();
    ctx.fillStyle = '#ffd36b'; ctx.fill();
  }

  // The game measures facing from south, turning toward east.
  function player(x, y, r) {
    ctx.save();
    ctx.translate(x, y); ctx.rotate(Math.atan2(Math.cos(r), Math.sin(r)));
    ctx.beginPath(); ctx.moveTo(0, 0); ctx.arc(0, 0, 54, -0.55, 0.55); ctx.closePath();
    ctx.fillStyle = 'rgba(255,255,255,.17)'; ctx.fill();
    ctx.beginPath(); ctx.moveTo(15, 0); ctx.lineTo(-10, 10); ctx.lineTo(-5, 0); ctx.lineTo(-10, -10); ctx.closePath();
    ctx.lineWidth = 4; ctx.strokeStyle = '#0a0f17'; ctx.stroke();
    ctx.fillStyle = '#fff'; ctx.fill();
    ctx.restore();
  }

  // ---- selection ---------------------------------------------------------------------------------
  function selectedAt() {
    if (selected.kind === 'fate') {
      const f = store.fates?.list.find(q => q.id === selected.id);
      return f && here() ? { x: toPx(info.map, f.x, 0), y: toPx(info.map, f.z, 1) } : null;
    }
    if (selected.kind === 'member') return mates.has(selected.key) ? mateAt(mates.get(selected.key), performance.now()) : null;
    if (selected.kind === 'spot') return selected.s;
    return { x: selected.l.x, y: selected.l.y };
  }

  function select(s) {
    selected = s;
    renderCard();
    if (s?.s?.quest) { reveal(s.s); refreshQuest(); }
    need();
  }

  // ---- quest panel -------------------------------------------------------------------------------
  // The quest may move on, be handed in or be accepted while its panel is open.
  async function refreshQuest() {
    const s = selected, now = spots.filter(q => q.quest === s.s.quest);
    if (now.length) s.s = now.find(q => q.x === s.s.x && q.y === s.s.y) ?? now[0];
    for (const all of [false, true]) {
      const d = await loadQuest(s.s.quest, all);
      if (selected !== s || !alive) return;
      if (d.gone && s.detail) return select(null);
      if (!d.failed || !s.detail) s.detail = d;
      renderCard();
      if (!d.more) return;
    }
  }

  // Puts the panel on the side away from the marker, and moves the map if the marker would still be covered.
  function reveal(s) {
    const g = glide ?? { x: cx, y: cy, z }, x = w / 2 + (s.x - g.x) * g.z, y = h / 2 + (s.y - g.y) * g.z, slim = node.classList.contains('slim');
    card.classList.toggle('flip', slim ? y > h / 2 + 1 : x < w / 2 - 1);
    node.classList.toggle('covered', card.classList.contains('flip'));
    if (follow || card.hidden) return;
    const c = card.getBoundingClientRect(), m = node.getBoundingClientRect(), flip = card.classList.contains('flip'), gap = 36;
    let dx = 0, dy = 0;
    if (slim) { const edge = m.height * .6 + 8; if (flip ? y < edge + gap : y > h - edge - gap) dy = y - (flip ? (h + edge) / 2 : (h - edge) / 2); }
    else if (flip ? x > c.left - m.left - gap : x < c.right - m.left + gap) dx = x - (flip ? (c.left - m.left) / 2 : (c.right - m.left + w) / 2);
    if (dx || dy) glideTo(g.x + dx / g.z, g.y + dy / g.z, g.z);
  }

  function renderQuest(s) {
    const q = s.s, old = card.querySelector('.quest-scroll')?.scrollTop ?? 0;
    const go = p => { const mark = { layer: q.layer, name: q.name, text: p.text, quest: q.quest, place: p.place }; if (p.map === info?.map.id) { goTo(p.x, p.y); select({ kind: 'spot', detail: s.detail, s: { ...mark, x: p.x, y: p.y, id: '' } }); } else bus.emit('locate', { mapId: p.map, x: p.x, y: p.y, mark }); };
    const at = [q.area && q.place ? `Around ${q.place}` : coordText(info.map, q.x, q.y), !q.area && here() && store.pos && distance(info.map, q)].filter(Boolean).join('  ·  ');
    card.classList.add('quest');
    card.hidden = false;
    fill(card, el('div', { class: 'quest-scroll' }, questBody(q, s.detail, at, info.map, go)), el('button', { class: 'round quest-close', 'aria-label': 'Close', onclick: () => select(null) }, icon('x')));
    card.querySelector('.quest-scroll').scrollTop = old;
  }

  function renderCard() {
    const s = selected;
    if (!s?.s?.quest) node.classList.remove('covered');
    if (!s) { card.hidden = true; return; }
    if (s.s?.quest) return renderQuest(s);
    card.classList.remove('quest', 'flip');
    const body = [];
    if (s.kind === 'fate') {
      const f = store.fates?.list.find(q => q.id === s.id);
      if (!f || !fateLive(f)) { selected = null; card.hidden = true; need(); return; }
      body.push(fateSummary(f), f.objective && el('p', { class: 'dim' }, f.objective));
    } else if (s.kind === 'member') {
      const m = mates.get(s.key), q = m?.q, me = store.pos;
      if (!q) { selected = null; card.hidden = true; need(); return; }
      body.push(el('div', { class: 'row' }, el('strong', { class: 'grow' }, q.name), q.leader && el('span', { class: 'bonus' }, icon('star'), 'Leader')),
        el('p', { class: 'dim num' }, [`${q.job} ${q.level}`, q.world, q.hp === 0 ? 'KO' : `${q.hp}% HP`, me && yalms(Math.hypot(q.x - me.x, q.z - me.z))].filter(Boolean).join('  ·  ')),
        q.unsure ? el('p', { class: 'dim' }, 'May be in another instance of this zone.') : q.place === 'party' && el('p', { class: 'dim' }, 'Far away: position from the party list, which can lag a little.'));
    } else if (s.kind === 'spot') {
      const q = s.s, hide = q.locked && !prefs.get().spoilers;
      body.push(el('div', { class: 'row' }, el('strong', { class: 'grow' }, hide ? 'Undiscovered vista' : q.name)), q.text && el('p', { class: 'dim' }, q.text),
        el('p', { class: 'dim num' }, [q.area && q.place ? `Around ${q.place}` : coordText(info.map, q.x, q.y), !q.area && here() && store.pos && distance(info.map, q), spotsState === 'saved' && 'Saved progress'].filter(Boolean).join('  ·  ')));
    } else {
      const dests = (store.teleports?.list ?? []).filter(d => d.spot && d.spot.mapId === info.map.id && d.spot.x === s.l.x && d.spot.y === s.l.y && !d.housing);
      body.push(el('div', { class: 'row' }, el('strong', { class: 'grow' }, s.l.text || 'Aetheryte'), dests[0] && gil(dests[0].gil)),
        el('p', { class: 'dim num' }, coordText(info.map, s.l.x, s.l.y), here() && store.pos ? `  ·  ${distance(info.map, s.l)}` : '',
          !dests[0] && store.game?.loggedIn ? '  ·  Not attuned' : ''));
    }
    card.hidden = false;
    fill(card, el('div', { class: 'grow' }, body), el('button', { class: 'round flat', 'aria-label': 'Close', onclick: () => select(null) }, icon('x')));
  }

  function tap(x, y) {
    let best = null, d = 1e9;
    for (const t of hits) {
      const dx = Math.abs(x - t.x), dy = Math.abs(y - t.y);
      if (dx > t.r || dy > (t.ry ?? t.r)) continue;
      const q = Math.hypot(dx, dy) - (t.kind === 'fate' ? 12 : 0);
      if (q < d) { d = q; best = t; }
    }
    if (best?.kind === 'link') return show(best.l.link, { byHand: true });
    select(best);
  }

  // ---- touch -------------------------------------------------------------------------------------
  let lastTap = { t: 0, x: 0, y: 0 }, tapTimer = 0;
  const spot = e => { const r = canvas.getBoundingClientRect(); return { x: e.clientX - r.left, y: e.clientY - r.top }; };
  const begin = () => {
    const p = [...pointers.values()];
    const mx = p.reduce((a, q) => a + q.x, 0) / p.length, my = p.reduce((a, q) => a + q.y, 0) / p.length;
    gesture = { ...gesture, wx: cx + (mx - w / 2) / z, wy: cy + (my - h / 2) / z, z, gap: p.length > 1 ? Math.hypot(p[0].x - p[1].x, p[0].y - p[1].y) : 0 };
  };
  canvas.addEventListener('pointerdown', e => {
    if (pointers.size > 1) return;
    canvas.setPointerCapture(e.pointerId);
    glide = null;
    const p = spot(e);
    pointers.set(e.pointerId, p);
    if (pointers.size === 1) gesture = { sx: p.x, sy: p.y, moved: false, at: performance.now() };
    else gesture.moved = true;
    begin();
  });
  canvas.addEventListener('pointermove', e => {
    if (!pointers.has(e.pointerId)) return;
    const p = spot(e);
    pointers.set(e.pointerId, p);
    if (!gesture.moved) {
      if (Math.hypot(p.x - gesture.sx, p.y - gesture.sy) < 9) return;
      gesture.moved = true;
    }
    const q = [...pointers.values()];
    const mx = q.reduce((a, r) => a + r.x, 0) / q.length, my = q.reduce((a, r) => a + r.y, 0) / q.length;
    if (q.length > 1 && gesture.gap > 10) z = Math.max(minZoom(), Math.min(4, gesture.z * Math.hypot(q[0].x - q[1].x, q[0].y - q[1].y) / gesture.gap));
    if (follow) { follow = false; setFollowUi(); }
    cx = gesture.wx - (mx - w / 2) / z; cy = gesture.wy - (my - h / 2) / z;
    need();
  });
  const end = e => {
    if (!pointers.delete(e.pointerId)) return;
    if (pointers.size) return begin();
    if (e.type === 'pointerup' && !gesture.moved && performance.now() - gesture.at < 500) {
      const p = spot(e), t = performance.now();
      clearTimeout(tapTimer);
      if (t - lastTap.t < 300 && Math.hypot(p.x - lastTap.x, p.y - lastTap.y) < 30) {
        lastTap.t = 0;
        const nz = Math.min(4, z * 1.8), wx = cx + (p.x - w / 2) / z, wy = cy + (p.y - h / 2) / z;
        follow = false; setFollowUi();
        glideTo(wx - (p.x - w / 2) / nz, wy - (p.y - h / 2) / nz, nz);
      } else {
        lastTap = { t, x: p.x, y: p.y };
        tapTimer = setTimeout(() => tap(p.x, p.y), 240);
      }
    }
    need();
  };
  canvas.addEventListener('pointerup', end);
  canvas.addEventListener('pointercancel', end);
  canvas.addEventListener('wheel', e => { e.preventDefault(); zoomBy(e.deltaY < 0 ? 1.25 : 0.8); }, { passive: false });

  // ---- options -----------------------------------------------------------------------------------
  function options() {
    const p = prefs.get();
    const toggle = (name, on, set) => el('button', { class: on ? 'chip on' : 'chip', 'aria-pressed': `${on}`, onclick: () => { set(!on); options(); } }, icon(on ? 'check' : 'plus'), name);
    const layer = (k, name) => toggle(name, shows(k), on => prefs.set({ mapHide: on ? p.mapHide.filter(x => x !== k) : [...p.mapHide, k] }));
    sheet('Map', el('div', { class: 'sheet-body' },
      el('h3', {}, 'When you enter a new zone'),
      seg(p.zoneView, [['fit', 'Whole map'], ['center', 'Center on me'], ['follow', 'Follow me']], k => { prefs.set({ zoneView: k }); if (here()) { enter(k); if (me && centerOnce) { centerOnce = false; cx = me.x; cy = me.y; } setFollowUi(); need(); } options(); }),
      el('h3', {}, 'Show on the map'),
      el('div', { class: 'chips' }, layer('fates', 'FATEs'), layer('party', 'Party'), toggle('Party names', p.partyNames, on => prefs.set({ partyNames: on }))),
      el('h3', {}, 'Activity places'),
      el('div', { class: 'chips' }, Object.entries(EXTRAS).map(([k, [n]]) => toggle(n, p.mapShow.includes(k), on => { prefs.set({ mapShow: on ? [...p.mapShow, k] : p.mapShow.filter(x => x !== k) }); places(); }))),
      el('p', { class: 'dim' }, 'A dashed ring means somewhere around that named area. The game doesn’t give an exact spot.')));
  }

  // ---- map browser -------------------------------------------------------------------------------
  let all = null;
  async function browse() {
    const list = el('div', { class: 'list' }), box = el('input', { type: 'search', placeholder: 'Search maps', autocomplete: 'off', spellcheck: 'false' });
    sheet('Maps', [el('label', { class: 'search' }, icon('search'), box), list]);
    fill(list, el('p', { class: 'dim' }, 'Loading…'));
    try { all ??= await (await get('/api/maps')).json(); } catch { all = null; }
    if (!all?.length) { all = null; return fill(list, el('p', { class: 'dim' }, store.game?.problem ?? 'Maps are not available right now.')); }
    const render = () => {
      const q = box.value.trim().toLowerCase().split(/\s+/).filter(Boolean);
      const found = all.filter(m => { const s = `${m.name} ${m.sub} ${m.region}`.toLowerCase(); return q.every(p => s.includes(p)); });
      const groups = group(found.slice(0, 150), m => m.region || 'Other');
      fill(list, found.length ? [...groups].map(([g, ms]) => [el('h3', {}, g), ms.map(m => el('button', {
        class: 'item', onclick: () => { closeSheet(); show(m.id, { byHand: true }); },
      }, el('span', { class: 'grow' }, m.name), m.sub && el('span', { class: 'dim' }, m.sub)))]) : el('p', { class: 'dim' }, 'No maps match.'),
      found.length > 150 && el('p', { class: 'dim' }, `${found.length - 150} more. Type to narrow the list.`));
    };
    box.addEventListener('input', render);
    render();
  }

  // ---- live data ---------------------------------------------------------------------------------
  let zoneId = 0, missed = 0, again = 0;
  function sync() {
    const g = store.game, id = g?.zone?.mapId ?? 0;
    if (id && (id !== zoneId || !info)) { zoneId = id; show(id); }
    else if (!id) {
      zoneId = 0; from = to = me = null; setText(coords, '');
      if (!info) problem(!g ? 'Connecting…' : g.connected ? 'Log in to a character to see your map.' : 'FFXIV isn’t connected. Your live map appears here when the game and the Nexus plugin are running.');
      need();
    }
    header();
  }

  const offs = [
    on('game', sync),
    on('pos', p => moved(p)),
    on('party', party),
    on('marks', places),
    bus.on('prefs', need),
    on('fates', () => { if (selected?.kind === 'fate') renderCard(); need(); }),
    on('teleports', () => { if (selected?.kind === 'aetheryte') renderCard(); }),
    bus.on('locate', p => {
      if (!node.isConnected) return;
      if (p.fate) {
        const go = () => {
          const f = store.fates?.list.find(q => q.id === p.fate);
          if (!f || !here()) return;
          goTo(toPx(info.map, f.x, 0), toPx(info.map, f.z, 1)); select({ kind: 'fate', id: f.id });
        };
        if (here()) go(); else show(live()?.mapId).then(go);
      } else {
        show(p.mapId, { byHand: true, focus: p.x >= 0 ? p : null }).then(() => {
          if (p.mark) { if (p.x >= 0 && info?.map.id === p.mapId) select({ kind: 'spot', s: { ...p.mark, x: p.x, y: p.y, id: '' } }); return; }
          const l = info?.map.id === p.mapId && info.map.landmarks.find(q => q.aetheryte && q.x === p.x && q.y === p.y);
          if (l) select({ kind: 'aetheryte', l });
        });
      }
    }),
  ];
  const size = new ResizeObserver(() => {
    const r = node.getBoundingClientRect();
    if (!r.width || !r.height) return;
    const whole = z <= minZoom() * 1.001; // a whole-map view stays whole when the screen is resized
    w = r.width; h = r.height; dpr = Math.min(devicePixelRatio || 1, 1.5);
    node.classList.toggle('slim', w < 760);
    canvas.width = Math.round(w * dpr); canvas.height = Math.round(h * dpr);
    if (whole) z = minZoom();
    clampView();
    draw(performance.now() + 1000);
    lastDraw = 0; // or the next change would wait out that second
  });
  size.observe(node);
  sync();

  return {
    node, topics: ['pos', 'fates', 'teleports', 'party', 'marks'],
    destroy() { alive = false; clearTimeout(again); cancelAnimationFrame(frame); clearTimeout(tapTimer); size.disconnect(); offs.forEach(f => f()); },
  };
}
