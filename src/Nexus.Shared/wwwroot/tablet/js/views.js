// Every screen except the map. Each returns { node, topics, destroy }.
import { el, icon, fill, keyed, setText, setIcon } from '/shared/dom.js';
import { on, store, push, ask } from './net.js';
import { bus, toast, fateLive, fateLeft, fateLevel, fateYalms, yalms, clock, gil, group as groupBy } from './common.js';

const appPic = (id, name, cls = 'app-pic') => {
  if (!id) return el('span', { class: `${cls} letter` }, (name || '?')[0].toUpperCase());
  return el('img', { class: cls, src: `/img/app/${id}`, alt: '', draggable: 'false' });
};
const empty = (ic, title, text) => el('div', { class: 'empty' }, icon(ic), el('strong', {}, title), text && el('p', {}, text));
const view = (node, topics, offs, more) => ({ node, topics, destroy() { offs.forEach(f => f()); more?.(); } });

async function doAsk(node, m) {
  node.classList.add('busy');
  const r = await ask(m);
  node.classList.remove('busy');
  if (!r.ok) toast(r.message ?? 'That didn’t work.', true);
  else if (r.message) toast(r.message);
}

// ---- deck ------------------------------------------------------------------------------------------
let deckPage = null;
export function deckView() {
  const tabs = el('div', { class: 'tabs' }), grid = el('div', { class: 'deck' });
  const node = el('div', { class: 'view' }, tabs, grid);
  let tiles = new Map();

  function render() {
    const pages = store.deck?.deck.pages;
    if (!pages) return;
    const page = pages.find(p => p.id === deckPage) ?? pages[0];
    tabs.hidden = pages.length < 2;
    fill(tabs, pages.map(p => el('button', { class: p === page ? 'tab on' : 'tab', onclick: () => { deckPage = p.id; render(); } }, p.name)));
    tiles = new Map();
    if (!page?.tiles.length) return fill(grid, empty('layout-grid', 'No buttons here yet', 'Add some on your PC: right-click the Nexus tray icon and choose “Open settings”.'));
    fill(grid, page.tiles.map(t => {
      const b = el('button', { class: 'tile', onclick: () => press(t, b) },
        t.icon ? icon(t.icon) : t.app ? appPic(t.app, t.label) : icon({ url: 'globe', hotkey: 'keyboard', page: 'folder', view: 'app-window' }[t.kind] ?? 'square'),
        t.label && el('span', {}, t.label));
      if (t.color) b.style.setProperty('--tile', t.color);
      tiles.set(t.id, b);
      return b;
    }));
    states();
  }
  function states() {
    const s = store.tiles?.on ?? {};
    for (const [id, b] of tiles) { b.classList.toggle('open', s[id] === 1); b.classList.toggle('active', s[id] === 2); }
  }
  function press(t, b) {
    if (t.kind === 'page') { deckPage = t.page; return render(); }
    if (t.kind === 'view') return bus.emit('open', { view: t.view, from: node });
    doAsk(b, { t: 'act', id: t.id });
  }
  render();
  return view(node, ['deck', 'tiles'], [on('deck', render), on('tiles', states)]);
}

// ---- FATEs -----------------------------------------------------------------------------------------
let fateSort = 'near';
export function fatesView() {
  const list = el('div', { class: 'cards' }), count = el('span', { class: 'dim grow' }), none = el('div');
  const sorts = { near: 'Nearest', time: 'Time left', progress: 'Progress' };
  const seg = el('div', { class: 'seg' }, Object.entries(sorts).map(([k, n]) => el('button', { 'data-k': k, onclick: () => { fateSort = k; render(); } }, n)));
  const node = el('div', { class: 'view' }, el('div', { class: 'bar' }, count, seg), list, none);

  function row(f0) {
    let id = f0.id;
    const pic = el('img', { src: `/img/icon/${f0.icon}`, alt: '' }), name = el('strong', { class: 'grow' });
    const bonus = el('span', { class: 'bonus' }, icon('star'), 'Bonus'), meta = el('span', { class: 'dim num' });
    const time = el('span', { class: 'time num' }), dist = el('span', { class: 'num dist' }), arrow = icon('navigation');
    const bar = el('i'), pct = el('span', { class: 'num pct' });
    const n = el('button', { class: 'fate', onclick: () => bus.emit('locate', { fate: id, from: node }) },
      pic, el('div', { class: 'grow' }, el('div', { class: 'row' }, name, bonus, time),
        el('div', { class: 'row' }, meta, el('span', { class: 'grow' }), arrow, dist),
        el('div', { class: 'row' }, el('div', { class: 'meter' }, bar), pct)));
    return {
      node: n,
      update(f) {
        id = f.id;
        setText(name, f.name);
        bonus.hidden = !f.bonus;
        const left = fateLeft(f);
        setText(meta, fateLevel(f));
        setText(time, left === null ? 'Not started' : clock(left));
        time.classList.toggle('low', left !== null && left < 120);
        const d = fateYalms(f), p = store.pos;
        setText(dist, yalms(d));
        arrow.style.visibility = d === null ? 'hidden' : '';
        // The symbol points up-right, so it needs a further 45° to match north-up maps.
        if (p) arrow.style.transform = `rotate(${Math.round(Math.atan2(f.x - p.x, p.z - f.z) * 180 / Math.PI - 45)}deg)`;
        bar.style.transform = `scaleX(${f.progress / 100})`;
        setText(pct, `${f.progress}%`);
        n.classList.toggle('waiting', left === null);
        n.classList.toggle('has-bonus', f.bonus);
      },
    };
  }

  function render() {
    for (const b of seg.children) b.classList.toggle('on', b.dataset.k === fateSort);
    const g = store.game, fates = g?.loggedIn ? (store.fates?.list ?? []).filter(fateLive) : [];
    const by = {
      near: f => fateYalms(f) ?? 1e9,
      time: f => fateLeft(f) ?? 1e9,
      progress: f => -f.progress,
    }[fateSort];
    fates.sort((a, b) => by(a) - by(b) || a.id - b.id);
    keyed(list, fates, f => f.id, row);
    setText(count, fates.length ? `${fates.length} active in ${g.zone?.name ?? 'this zone'}` : '');
    if (fates.length) none.replaceChildren();
    else fill(none, !g?.connected ? empty('flame', 'FFXIV isn’t connected', 'FATEs appear here while the game is running with the Nexus plugin.')
      : !g.loggedIn ? empty('flame', 'Not logged in', 'Log in to a character to see FATEs.')
        : empty('flame', 'No active FATEs', `Nothing is running in ${g.zone?.name ?? 'this zone'} right now.`));
  }
  const timer = setInterval(render, 1000);
  render();
  return view(node, ['pos', 'fates'], [on('fates', render), on('game', render)], () => clearInterval(timer));
}

// ---- teleports -------------------------------------------------------------------------------------
let teleQuery = '', teleSort = 'region';
export function teleportsView() {
  const box = el('input', { type: 'search', placeholder: 'Search destinations', value: teleQuery, autocomplete: 'off', spellcheck: 'false' });
  const list = el('div', { class: 'list' });
  const seg = el('div', { class: 'seg' }, [['region', 'By region'], ['cost', 'Cheapest']].map(([k, n]) => el('button', { 'data-k': k, onclick: () => { teleSort = k; render(); } }, n)));
  const node = el('div', { class: 'view' }, el('div', { class: 'bar' }, el('label', { class: 'search grow' }, icon('search'), box), seg), list);

  const item = d => el('button', {
    class: 'item', disabled: !d.spot, onclick: () => bus.emit('locate', { ...d.spot, from: node }),
  }, icon(d.housing ? 'house' : 'map'), el('span', { class: 'grow col' }, el('span', {}, d.name), el('small', { class: 'dim' }, d.housing ? `${d.zone}, ${d.housing}` : d.zone)),
  d.favourite && icon('star', 'fav'), gil(d.gil));

  function render() {
    for (const b of seg.children) b.classList.toggle('on', b.dataset.k === teleSort);
    const all = store.teleports?.list ?? [], g = store.game;
    if (!all.length) {
      return fill(list, !g?.connected ? empty('compass', 'FFXIV isn’t connected', 'Your destinations and their costs appear here while the game is running.')
        : empty('compass', g.loggedIn ? 'Loading destinations…' : 'Not logged in'));
    }
    const q = teleQuery.toLowerCase().split(/\s+/).filter(Boolean);
    const found = all.filter(d => { const s = `${d.name} ${d.zone} ${d.region} ${d.housing ?? ''}`.toLowerCase(); return q.every(w => s.includes(w)); });
    if (!found.length) return fill(list, empty('search', 'No destinations match', 'You can search by place, zone or region.'));
    if (teleSort === 'cost') return fill(list, found.sort((a, b) => a.gil - b.gil || a.name.localeCompare(b.name)).map(item));
    const favs = found.filter(d => d.favourite), homes = found.filter(d => d.housing), rest = found.filter(d => !d.favourite && !d.housing);
    const group = (name, ds) => ds.length ? [el('h3', {}, name), ds.map(item)] : null;
    fill(list, group('Favorites', favs), group('Housing', homes), [...groupBy(rest, d => d.region || 'Other')].map(([r, ds]) => group(r, ds)));
  }
  box.addEventListener('input', () => { teleQuery = box.value.trim(); render(); });
  render();
  return view(node, ['teleports'], [on('teleports', render), on('game', render)]);
}

// ---- audio -----------------------------------------------------------------------------------------
function slider(id, name, pic) {
  let held = 0, pending = null, timer = 0;
  const range = el('input', { type: 'range', min: '0', max: '100', 'aria-label': `${name} volume` });
  const val = el('span', { class: 'num val' }), mi = icon('volume-2');
  const mute = el('button', { class: 'round', 'aria-label': `Mute ${name}` }, mi);
  let muted = false;
  const paint = () => { range.style.setProperty('--v', `${range.value}%`); setText(val, muted ? 'Muted' : `${range.value}%`); };
  const flush = () => { timer = 0; if (pending !== null) { push({ t: 'volume', id, v: pending }); pending = null; timer = setTimeout(flush, 70); } };
  range.addEventListener('input', () => {
    held = Date.now(); pending = +range.value; paint();
    if (!timer) flush();
  });
  mute.addEventListener('click', () => { muted = !muted; held = Date.now(); push({ t: 'volume', id, mute: muted }); look(); });
  const look = () => {
    node.classList.toggle('muted', muted);
    setIcon(mi, muted ? 'volume-x' : +range.value < 40 ? 'volume-1' : 'volume-2');
    mute.setAttribute('aria-pressed', muted);
    paint();
  };
  const label = el('span', { class: 'grow ellipsis' }, name);
  const node = el('div', { class: 'mix' }, pic, el('div', { class: 'grow' }, el('div', { class: 'row' }, label, val), range), mute);
  return {
    node, label,
    update(s) {
      node.classList.toggle('quiet', s.active === false);
      if (Date.now() - held < 900) return; // don't fight the finger
      range.value = s.volume; muted = s.muted;
      look();
    },
  };
}

export function audioView() {
  const master = slider('master', 'PC volume', el('span', { class: 'app-pic letter' }, icon('speaker')));
  const outs = el('div', { class: 'chips' }), apps = el('div', { class: 'mixes' }), none = el('p', { class: 'dim' }, 'No apps are playing sound.');
  const micIcon = icon('mic'), micText = el('span');
  const mic = el('button', { class: 'chip', onclick: () => push({ t: 'volume', id: 'mic' }) }, micIcon, micText);
  const body = el('div', {}, el('div', { class: 'mixes top' }, master.node), el('h3', {}, 'Apps'), apps, none, el('h3', {}, 'Microphone'), el('div', { class: 'chips' }, mic), el('h3', {}, 'Output'), outs);
  const off = el('div');
  const node = el('div', { class: 'view pad' }, body, off);
  let outKey = '';

  function render() {
    const s = store.audio?.state;
    body.hidden = !s?.master;
    fill(off, s?.master ? null : empty('volume-x', s ? 'No sound output' : 'Loading…', s && 'Windows has no working playback device.'));
    if (!s?.master) return;
    master.update(s.master);
    setText(master.label, `PC volume · ${s.master.device}`);
    const key = JSON.stringify(s.outputs);
    if (key !== outKey) {
      outKey = key;
      fill(outs, s.outputs.map(o => {
        const b = el('button', { class: o.current ? 'chip on' : 'chip', onclick: () => { if (!o.current) doAsk(b, { t: 'output', id: o.id }); } }, icon(/head|ear/i.test(o.name) ? 'headphones' : 'speaker'), o.name);
        return b;
      }));
    }
    mic.disabled = s.micMuted === undefined || s.micMuted === null;
    mic.classList.toggle('warn', s.micMuted === true);
    setIcon(micIcon, s.micMuted ? 'mic-off' : 'mic');
    setText(micText, mic.disabled ? 'No microphone' : s.micMuted ? 'Muted' : 'On');
    keyed(apps, s.apps, a => a.id, a => slider(a.id, a.name, appPic(a.icon, a.name)));
    none.hidden = s.apps.length > 0;
  }
  render();
  return view(node, ['audio'], [on('audio', render)]);
}

// ---- open apps -------------------------------------------------------------------------------------
export function appsView() {
  const grid = el('div', { class: 'windows' }), none = el('div');
  const node = el('div', { class: 'view pad' }, el('p', { class: 'dim hint' }, 'Tap a window to bring it to the front on your PC.'), grid, none);
  function render() {
    const l = store.apps?.list ?? [];
    keyed(grid, l, a => a.id, a0 => {
      const name = el('strong', { class: 'ellipsis' }), title = el('span', { class: 'dim ellipsis' });
      const b = el('button', { class: 'window', onclick: () => doAsk(b, { t: 'focus', id: a0.id }) }, appPic(a0.icon, a0.name), el('span', { class: 'grow col' }, name, title));
      return { node: b, update(a) { setText(name, a.name); setText(title, a.title); b.classList.toggle('active', a.active); } };
    });
    fill(none, l.length ? null : empty('square-stack', store.apps ? 'No open windows' : 'Loading…'));
  }
  render();
  return view(node, ['apps'], [on('apps', render)]);
}

// ---- monitor ---------------------------------------------------------------------------------------
const past = new Map(); // last two minutes, kept while switching screens
const SPAN = 120;
function remember(k, v) {
  const h = past.get(k) ?? [];
  const t = Math.floor(Date.now() / 1000);
  h.push([t, v]);
  while (h.length && h[0][0] < t - SPAN) h.shift();
  past.set(k, h);
}
on('monitor', ({ s }) => {
  remember('cpu', s.cpu.load);
  if (s.gpu) remember('gpu', s.gpu.load);
  if (s.network) remember('net', s.network.downMbps);
});

function spark(key, unit, fixedMax) {
  const c = el('canvas', { class: 'spark' }), tip = el('span', { class: 'spark-tip num', hidden: true });
  const node = el('div', { class: 'spark-box' }, c, tip);
  let at = null;
  function draw() {
    const w = c.clientWidth, h = c.clientHeight;
    if (!w) return;
    const d = Math.min(devicePixelRatio, 1.5), css = getComputedStyle(node), line = css.getPropertyValue('--accent');
    if (c.width !== Math.round(w * d)) { c.width = Math.round(w * d); c.height = Math.round(h * d); }
    const g = c.getContext('2d'), pts = past.get(key) ?? [], now = Math.floor(Date.now() / 1000);
    g.setTransform(d, 0, 0, d, 0, 0); g.clearRect(0, 0, w, h);
    const max = fixedMax ?? Math.max(1, ...pts.map(p => p[1])) * 1.1;
    const x = t => w - 3 - (now - t) / SPAN * (w - 6), y = v => h - 2 - v / max * (h - 6);
    g.strokeStyle = 'rgba(160,180,205,.22)'; g.lineWidth = 1;
    g.beginPath(); g.moveTo(0, h - 1.5); g.lineTo(w, h - 1.5); g.stroke();
    if (!pts.length) return;
    g.strokeStyle = line; g.lineWidth = 2; g.lineJoin = 'round'; g.beginPath();
    pts.forEach((p, i) => (i && p[0] - pts[i - 1][0] < 6 ? g.lineTo(x(p[0]), y(p[1])) : g.moveTo(x(p[0]), y(p[1]))));
    g.stroke();
    let p = pts[pts.length - 1];
    tip.hidden = at === null;
    if (at !== null) {
      p = pts.reduce((a, b) => Math.abs(x(b[0]) - at) < Math.abs(x(a[0]) - at) ? b : a);
      g.strokeStyle = 'rgba(200,215,235,.5)'; g.lineWidth = 1; g.beginPath(); g.moveTo(x(p[0]), 0); g.lineTo(x(p[0]), h); g.stroke();
      setText(tip, `${Math.round(p[1])}${unit}, ${now - p[0] ? `${now - p[0]} s ago` : 'now'}`);
      tip.style.left = `${Math.max(50, Math.min(w - 50, x(p[0])))}px`;
    }
    g.fillStyle = line; g.beginPath(); g.arc(x(p[0]), y(p[1]), 4, 0, 7); g.fill();
  }
  const move = e => { at = e.clientX - c.getBoundingClientRect().left; draw(); };
  const leave = () => { at = null; draw(); };
  c.addEventListener('pointerdown', move); c.addEventListener('pointermove', move);
  for (const e of ['pointerup', 'pointerleave', 'pointercancel']) c.addEventListener(e, leave);
  return { node, draw };
}

export function monitorView() {
  const grid = el('div', { class: 'stats' });
  const node = el('div', { class: 'view pad' }, grid);
  const gb = v => v >= 1000 ? `${(v / 1024).toFixed(1)} TB` : `${v.toFixed(v < 100 ? 1 : 0)} GB`;
  const rate = v => v >= 100 ? v.toFixed(0) : v.toFixed(1);
  const stat = (ic, name, extra) => {
    const big = el('span', { class: 'big' }), unit = el('small'), note = el('p', { class: 'dim num' }), sub = el('span', { class: 'dim ellipsis' });
    const n = el('section', { class: 'stat' }, el('div', { class: 'row' }, icon(ic), el('strong', {}, name), sub), el('div', { class: 'row' }, el('span', {}, big, unit)), extra, note);
    return { n, set(v, u, t, s) { setText(big, v); setText(unit, u); setText(note, t); setText(sub, s ?? ''); } };
  };
  const meter = () => { const i = el('i'), n = el('div', { class: 'meter' }, i); return { n, set: v => { i.style.transform = `scaleX(${Math.max(0, Math.min(1, v))})`; } }; };
  const sc = spark('cpu', '%', 100), sg = spark('gpu', '%', 100), sn = spark('net', ' Mbps');
  const mm = meter(), vm = meter();
  const cpu = stat('cpu', 'Processor', sc.node), gpu = stat('zap', 'Graphics', sg.node), mem = stat('memory-stick', 'Memory', mm.n), vram = stat('layers', 'Graphics memory', vm.n),
    net = stat('network', 'Network', sn.node), disk = stat('activity', 'Disk activity', null), drives = el('div', { class: 'drives' });
  const drv = el('section', { class: 'stat wide' }, el('div', { class: 'row' }, icon('hard-drive'), el('strong', {}, 'Drives')), drives);
  const wait = empty('cpu', 'Loading…');

  function render() {
    const s = store.monitor?.s;
    if (!s) return fill(grid, wait);
    if (grid.firstChild !== cpu.n) fill(grid, cpu.n, gpu.n, mem.n, vram.n, net.n, disk.n, drv);
    cpu.set(Math.round(s.cpu.load), '%', '', s.cpu.name);
    gpu.n.hidden = vram.n.hidden = !s.gpu;
    if (s.gpu) {
      gpu.set(s.gpu.load, '%', [s.gpu.tempC != null && `${s.gpu.tempC} °C`, s.gpu.watts != null && `${Math.round(s.gpu.watts)} W`, s.gpu.fanPercent != null && `Fan ${s.gpu.fanPercent}%`].filter(Boolean).join('  ·  '), s.gpu.name);
      vram.set(s.gpu.vramUsedGb.toFixed(1), ' GB', `of ${s.gpu.vramTotalGb.toFixed(0)} GB`);
      vm.set(s.gpu.vramUsedGb / s.gpu.vramTotalGb);
    }
    mem.set(s.memory.usedGb.toFixed(1), ' GB', `of ${s.memory.totalGb.toFixed(0)} GB`);
    mm.set(s.memory.usedGb / s.memory.totalGb);
    net.n.hidden = !s.network; disk.n.hidden = !s.disk;
    if (s.network) net.set(rate(s.network.downMbps), ' Mbps down', `${rate(s.network.upMbps)} Mbps up`, s.network.adapter);
    if (s.disk) disk.set(rate(s.disk.readMBs), ' MB/s read', `${rate(s.disk.writeMBs)} MB/s written`);
    keyed(drives, s.drives, d => d.name, () => {
      const m = meter(), a = el('span', { class: 'grow' }), b = el('span', { class: 'dim num' });
      return { node: el('div', {}, el('div', { class: 'row' }, a, b), m.n), update(d) { setText(a, d.name); setText(b, `${gb(d.freeGb)} free of ${gb(d.totalGb)}`); m.set(1 - d.freeGb / d.totalGb); } };
    });
    sc.draw(); sg.draw(); sn.draw();
  }
  const ro = new ResizeObserver(() => { sc.draw(); sg.draw(); sn.draw(); });
  ro.observe(node);
  render();
  return view(node, ['monitor'], [on('monitor', render)], () => ro.disconnect());
}
