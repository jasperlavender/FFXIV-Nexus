import { el, icon, fill, setText } from '/shared/dom.js';

const app = document.getElementById('app');
const COLORS = [null, '#24476b', '#1f5a5e', '#2c5a3a', '#6b5420', '#7a3f24', '#752f3f', '#533a7a', '#3c4657'];
const KINDS = {
  app: 'Open or switch to an app', focus: 'Switch to a running app', url: 'Open a link', hotkey: 'Press a shortcut', media: 'Media key',
  volup: 'Volume up', voldown: 'Volume down', mute: 'Mute the PC', mic: 'Mute the microphone', muteapp: 'Mute one app', output: 'Change sound output',
  view: 'Open a tablet screen', page: 'Open another page of buttons',
};
const VIEWS = { map: 'Map', fates: 'FATEs', teleports: 'Teleports', activities: 'Activities', social: 'Social', audio: 'Audio', apps: 'Apps', monitor: 'Monitor' };
const MEDIA = { playpause: 'Play or pause', next: 'Next track', prev: 'Previous track', stop: 'Stop' };

let state = null, choices = null, symbols = [], tab = location.hash.slice(1) || 'tablet';
let deck = null, page = 0, chosen = null, updating = false;

async function call(path, body) {
  const r = await fetch(path, body === undefined ? {} : { method: 'POST', headers: { 'content-type': 'application/json' }, body: JSON.stringify(body) });
  if (r.status === 401) { fill(app, el('main', {}, el('h2', {}, updating ? 'Nexus has restarted' : 'This page has closed'), el('p', { class: 'dim' }, updating ? 'Open settings again from the tray icon. The first page says whether the update worked. Tablets reconnect by themselves.' : 'Nexus was restarted. Open settings again from the tray icon.'))); throw new Error('session'); }
  const j = r.headers.get('content-type')?.includes('json') ? await r.json() : null;
  if (!r.ok) throw Object.assign(new Error(j?.problem ?? 'That didn’t work.'), { shown: true });
  return j;
}

// ---- shell -----------------------------------------------------------------------------------------
const TABS = { tablet: ['Tablet', 'smartphone', tabletTab], buttons: ['Buttons', 'layout-grid', buttonsTab], settings: ['Settings', 'settings', settingsTab], help: ['Diagnostics', 'activity', helpTab] };
const main = el('main'), nav = el('nav');

function show(t) {
  tab = TABS[t] ? t : 'tablet';
  history.replaceState(null, '', `#${tab}`);
  fill(nav, el('header', {}, el('img', { src: '/shared/icon.png', alt: '' }), el('h1', {}, 'Nexus')),
    Object.entries(TABS).map(([k, [n, ic]]) => el('button', { class: k === tab ? 'on' : '', onclick: () => show(k) }, icon(ic), n)));
  live = null;
  TABS[tab][2]();
}

let live = null; // redraws the open tab when the state changes
async function poll() {
  try { state = await call('/api/state'); updating = state.update?.phase === 'install'; live?.(); } catch (e) { if (e.message === 'session') return; }
  setTimeout(poll, document.hidden ? 5000 : 1500);
}

const line = (kind, title, text, more) => el('div', { class: `status ${kind}` }, icon(kind === 'ok' ? 'check' : kind === 'bad' ? 'triangle-alert' : 'clock'),
  el('div', { class: 'grow' }, el('strong', {}, title), text && el('div', { class: 'dim' }, text)), more);

// ---- updates ---------------------------------------------------------------------------------------
function updateLines(s) {
  const u = s.update, busy = u?.phase === 'download' || u?.phase === 'install', out = [];
  if (s.updated && !busy) out.push(s.updated.ok ? line('ok', `Updated to Nexus ${s.updated.version}`, 'The game plugin updates separately, in /xlplugins.')
    : line('bad', `The update to ${s.updated.version} didn’t work`, `This is still version ${s.version}, with your settings unchanged. Diagnostics has the details.`));
  if (!u) return out;
  const site = () => el('a', { class: 'btn', href: u.page, target: '_blank', rel: 'noreferrer' }, 'Open the download page');
  if (u.phase === 'download') out.push(line('wait', `Downloading Nexus ${u.version}`, `${u.percent}%`));
  else if (u.phase === 'install') out.push(line('wait', `Installing Nexus ${u.version}`, 'Nexus closes and starts again by itself, in about half a minute. Tablets reconnect on their own.'));
  else if (!u.possible) out.push(line('wait', `Nexus ${u.version} is available`, 'Your settings and tablets stay when you update.', site()));
  else if (u.phase === 'failed') out.push(line('bad', 'The update didn’t work', u.problem, el('div', { class: 'row' }, el('button', { class: 'btn main', onclick: () => act('/api/update/install') }, 'Try again'), site())));
  else out.push(line('wait', `Nexus ${u.version} is available`, 'Your settings and tablets stay. FFXIV can keep running.', el('button', { class: 'btn main', onclick: () => act('/api/update/install') }, 'Update now')));
  return out;
}

// ---- tablet ----------------------------------------------------------------------------------------
function tabletTab() {
  const pair = el('div'), devs = el('div'), checks = el('div'), trust = el('div');
  fill(main, el('section', {}, el('h2', {}, 'Tablet'), checks, el('h3', {}, 'New tablet: trust this PC first'), trust, el('h3', {}, 'Pair a tablet'), pair, el('h3', {}, 'Paired tablets'), devs));
  let key = '', print = null, address = null, kind = 'android', byFile = false;
  const steps = () => fill(trust, el('div', { class: 'pairbox' },
    el('p', {}, 'Nexus encrypts its connection with a certificate made on this PC. A new tablet gets it once, straight from this PC. On the tablet, open this address and follow the steps there:'),
    el('p', { class: 'address' }, el('code', {}, address ?? '(no home network)')),
    el('p', { class: 'dim' }, 'It begins with http, without an s. Use Safari on an iPad and Chrome on Android, on the same Wi-Fi as this PC. Then make a code below.'),
    print && el('p', { class: 'dim' }, 'That page shows a certificate fingerprint, which should be: ', el('code', {}, print)),
    el('details', { open: byFile, ontoggle: e => { byFile = e.target.open; } }, el('summary', {}, 'Send the certificate as a file instead'),
    el('div', { class: 'tabs', style: { 'margin-top': '14px' } }, [['android', 'Android tablet'], ['ipad', 'iPad']].map(([k, n]) => el('button', { class: k === kind ? 'on' : '', onclick: () => { kind = k; steps(); } }, n))),
    el('ol', {}, kind === 'android' ? [
      el('li', {}, el('a', { class: 'btn', href: '/api/certificate', download: 'nexus-certificate.crt' }, 'Save the certificate'), ' and copy it to the tablet, by USB cable, Quick Share or email.'),
      el('li', {}, 'On the tablet, open Settings and search for “CA certificate”. Choose Install anyway, then pick the file. Android asks for a screen lock if there is none.'),
      el('li', {}, 'Open the address below in Chrome. If Chrome asks to find devices on your local network, allow it.'),
      el('li', {}, 'For full screen, open Chrome’s menu and choose Add to Home screen.')] : [
      el('li', {}, el('a', { class: 'btn', href: '/api/certificate', download: 'nexus-certificate.crt' }, 'Save the certificate'), ' and send it to the iPad, by email or iCloud Drive. Open it there.'),
      el('li', {}, 'In Settings, open Profile Downloaded and install it.'),
      el('li', {}, 'In Settings > General > About > Certificate Trust Settings, turn on Nexus Local CA.'),
      el('li', {}, 'Open the address below in Safari, choose Share > Add to Home Screen, and pair inside the new Home Screen app.')]))));
  steps();
  live = () => {
    if (state.tablet.fingerprint !== print || state.tablet.setupUrl !== address) { print = state.tablet.fingerprint; address = state.tablet.setupUrl; steps(); }
    const s = state, t = s.tablet, k = JSON.stringify([s.code?.code, s.devices, t, s.game, s.update, s.updated]);
    if (s.code) { const c = pair.querySelector('.left'); if (c) setText(c, left(s.code.expires)); }
    if (k === key) return;
    key = k;
    fill(checks,
      updateLines(s),
      line(t.problem ? 'bad' : 'ok', t.problem ? 'The tablet can’t connect over Wi-Fi yet' : 'Ready for your tablet', t.problem ?? `Using ${t.adapter}. Only devices on your home network can reach it.`),
      t.firewall !== 'ok' && !t.problem && line(t.firewall === 'unknown' ? 'wait' : 'bad', t.firewall === 'off' ? 'The firewall rule is turned off' : t.firewall === 'unknown' ? 'Firewall rule couldn’t be checked' : 'Windows Firewall is blocking the tablet',
        'Run “Allow tablet through firewall” from the Nexus folder in your Start menu. It needs administrator approval once.'),
      line(s.game.connected ? 'ok' : 'wait', s.game.connected ? s.game.simulated ? 'Simulated game data' : 'FFXIV is connected' : 'FFXIV isn’t connected',
        s.game.connected ? s.game.simulated ? 'A test source is connected, not your game.' : s.game.loggedIn ? s.game.zone : 'Not logged in to a character.' : s.game.problem ?? 'The map, FATEs and teleports start working when the game runs with the Nexus plugin.'));
    fill(pair, el('div', { class: 'pairbox' }, s.code
      ? [el('div', { class: 'code num' }, `${s.code.code.slice(0, 3)} ${s.code.code.slice(3)}`),
        el('p', { class: 'dim' }, 'Enter this code on the tablet. It works once and expires in ', el('span', { class: 'left num' }, left(s.code.expires)), '.'),
        el('p', { style: { 'margin-top': '14px' } }, el('button', { class: 'btn', onclick: () => act('/api/pair/cancel') }, 'Cancel'))]
      : [el('p', {}, 'Open this address on the tablet, then make a code here: ', el('code', {}, t.url ?? '(no home network)')),
        t.url && el('p', { class: 'dim' }, 'Many tablets can also use ', el('code', {}, t.nameUrl), ', which keeps working if your router gives this PC a new address.'),
        el('p', { style: { 'margin-top': '14px' } }, el('button', { class: 'btn main', onclick: () => act('/api/pair') }, 'Pair a tablet'), ' ',
          t.url && el('a', { class: 'btn', href: t.url, target: '_blank', rel: 'noreferrer', title: 'Shows Nexus in this PC’s own browser, for example on a second screen' }, 'Open in this browser'))]));
    fill(devs, s.devices.length ? s.devices.map(d => line(d.online ? 'ok' : 'wait', d.name, d.online ? 'Connected now' : `Last connected ${new Date(d.lastSeen).toLocaleString()}`,
      el('button', { class: 'btn', onclick: () => { if (confirm(`Remove “${d.name}”? It will need a new code to connect again.`)) act(`/api/devices/${d.id}/remove`); } }, 'Remove'))) : el('p', { class: 'dim' }, 'None yet.'));
  };
  if (state) live();
}
const left = e => { const s = Math.max(0, Math.round((new Date(e) - Date.now()) / 1000)); return `${Math.floor(s / 60)}:${String(s % 60).padStart(2, '0')}`; };
async function act(path) { try { state = await call(path, {}); live?.(); } catch (e) { if (e.shown) alert(e.message); } }

// ---- buttons ---------------------------------------------------------------------------------------
const newId = () => [...crypto.getRandomValues(new Uint8Array(6))].map(b => b.toString(16).padStart(2, '0')).join('');
let saveTimer = 0, saved = null;
function save(now) {
  clearTimeout(saveTimer);
  saveTimer = setTimeout(async () => {
    try { await call('/api/deck', deck); saved.className = 'saved'; setText(saved, 'Saved. The tablet is up to date.'); }
    catch (e) { saved.className = 'saved bad'; setText(saved, `Not saved yet. ${e.message}`); }
  }, now ? 0 : 450);
}

const pic = (id, name) => id ? el('img', { src: `/img/app/${id}`, alt: '' }) : el('span', { class: 'letter' }, (name || '?')[0].toUpperCase());
function tilePic(t) {
  if (t.icon) return icon(t.icon);
  const a = t.action, p = a.path?.toLowerCase();
  const known = choices && [...choices.programs, ...choices.running].find(c => p ? c.path?.toLowerCase() === p : a.process && c.process?.toLowerCase() === a.process.toLowerCase());
  return known?.icon ? pic(known.icon) : icon({ app: 'app-window', focus: 'app-window', url: 'globe', hotkey: 'keyboard', page: 'folder' }[a.type] ?? 'square');
}

async function buttonsTab() {
  const tabs = el('div', { class: 'tabs' }), grid = el('div', { class: 'deck' }), side = el('div', { class: 'side' });
  saved = el('p', { class: 'saved', role: 'status' });
  fill(main, el('section', {}, el('h2', {}, 'Buttons'), el('p', { class: 'dim' }, 'Changes appear on the tablet as you make them. Drag buttons to rearrange them.'), el('div', { class: 'editor' }, el('div', {}, tabs, grid, saved), side)));
  try {
    [deck, choices, symbols] = await Promise.all([call('/api/deck'), call('/api/choices'), symbols.length ? symbols : call('/shared/icons.json')]);
  } catch { return; }
  if (!deck.length) deck.push({ id: newId(), name: 'Main', tiles: [] });
  page = Math.min(page, deck.length - 1);

  const draw = () => { drawTabs(); drawGrid(); drawSide(); };
  function drawTabs() {
    fill(tabs, deck.map((p, i) => el('button', { class: i === page ? 'on' : '', onclick: () => { page = i; chosen = null; draw(); } }, p.name)),
      deck.length < 12 && el('button', { title: 'Add a page', 'aria-label': 'Add a page', onclick: () => { deck.push({ id: newId(), name: `Page ${deck.length + 1}`, tiles: [] }); page = deck.length - 1; chosen = null; draw(); save(true); } }, icon('plus')));
  }
  function drawGrid() {
    const tiles = deck[page].tiles;
    let from = -1;
    fill(grid, tiles.map((t, i) => {
      const b = el('button', {
        class: t === chosen ? 'tile on' : 'tile', draggable: true, onclick: () => { chosen = t; drawGrid(); drawSide(); },
        ondragstart: () => { from = i; }, ondragover: e => { e.preventDefault(); b.classList.add('drop'); }, ondragleave: () => b.classList.remove('drop'),
        ondrop: e => { e.preventDefault(); if (from < 0) return; tiles.splice(i, 0, tiles.splice(from, 1)[0]); from = -1; drawGrid(); save(true); },
      }, tilePic(t), el('span', {}, t.label));
      if (t.color) b.style.setProperty('--tile', t.color);
      return b;
    }), tiles.length < 40 && el('button', { class: 'tile add', onclick: () => { const t = { id: newId(), label: '', action: { type: 'app' } }; tiles.push(t); chosen = t; drawGrid(); drawSide(); } }, icon('plus'), 'Add button'));
  }
  const changed = () => { drawGrid(); save(); };
  const field = (name, c, hint) => el('label', { class: 'field' }, el('span', {}, name), c, hint && el('small', {}, hint));
  const pickFrom = (opts, now, set) => { const s = el('select', { onchange: () => set(s.value) }, el('option', { value: '' }, 'Choose…'), opts.map(([v, n]) => el('option', { value: v, selected: v === now }, n))); return s; };

  function drawSide() {
    const t = chosen;
    if (!t) {
      const p = deck[page], name = el('input', { type: 'text', value: p.name, maxLength: 30, oninput: () => { p.name = name.value.trim(); drawTabs(); save(); } });
      return fill(side, el('strong', {}, 'Page'), field('Name', name), el('p', { class: 'note' }, 'Select a button to edit it.'),
        deck.length > 1 && el('p', { style: { 'margin-top': '18px' } }, el('button', { class: 'btn', onclick: () => { if (p.tiles.length && !confirm(`Delete “${p.name}” and its ${p.tiles.length} buttons?`)) return; deck.splice(page, 1); page = 0; draw(); save(true); } }, icon('trash'), 'Delete page')));
    }
    const a = t.action;
    const set = (k, v) => { a[k] = v || undefined; changed(); };
    const label = el('input', { type: 'text', value: t.label, maxLength: 40, oninput: () => { t.label = label.value; changed(); } });
    const kind = pickFrom(Object.entries(KINDS), a.type, v => { t.action = { type: v || 'none' }; changed(); drawSide(); });
    let more = null;
    if (a.type === 'app') {
      const q = el('input', { type: 'search', placeholder: 'Search installed apps' }), list = el('div', { class: 'pick' });
      const path = el('input', { type: 'text', value: a.path ?? '', spellcheck: 'false', oninput: () => { a.process = undefined; set('path', path.value.trim().replace(/^"|"$/g, '')); } });
      const args = el('input', { type: 'text', value: a.args ?? '', spellcheck: 'false', oninput: () => set('args', args.value) });
      const find = () => fill(list, choices.programs.filter(p => p.name.toLowerCase().includes(q.value.toLowerCase())).slice(0, 40).map(p => el('button', {
        onclick: () => { if (!t.label || choices.programs.some(x => x.name === t.label)) t.label = p.name.slice(0, 40); Object.assign(a, { path: p.path, args: p.args ?? undefined, process: undefined }); changed(); drawSide(); },
      }, pic(p.icon, p.name), p.name)));
      q.addEventListener('input', find); find();
      more = [field('App', q), list, field('Program file', path), field('Start options', args, 'Usually empty. If the app is already open, the button switches to it.')];
    } else if (a.type === 'focus' || a.type === 'muteapp') {
      const src = a.type === 'focus' ? choices.running : [...choices.sounds, ...choices.running];
      const opts = [...new Map(src.map(r => [r.process.toLowerCase(), r.name])).entries()];
      if (a.process && !opts.some(o => o[0] === a.process.toLowerCase())) opts.push([a.process.toLowerCase(), a.process]);
      more = field('App', pickFrom(opts, a.process?.toLowerCase(), v => { set('process', v); if (!t.label) { t.label = opts.find(o => o[0] === v)?.[1] ?? ''; changed(); drawSide(); } }), 'Only apps that are open now are listed.');
    } else if (a.type === 'url') {
      const u = el('input', { type: 'text', value: a.url ?? '', placeholder: 'https://', spellcheck: 'false', oninput: () => set('url', u.value.trim()) });
      more = field('Link', u, 'Web links and Steam or Discord links work.');
    } else if (a.type === 'hotkey') more = keyField(a, changed, field);
    else if (a.type === 'media') more = field('Key', pickFrom(Object.entries(MEDIA), a.media, v => set('media', v)));
    else if (a.type === 'output') more = field('Output', pickFrom(choices.outputs.map(o => [o.id, o.name]), a.deviceId, v => set('deviceId', v)));
    else if (a.type === 'view') more = field('Screen', pickFrom(Object.entries(VIEWS), a.view, v => set('view', v)));
    else if (a.type === 'page') more = field('Page', pickFrom(deck.map(p => [p.id, p.name]), a.pageId, v => set('pageId', v)));

    const syms = el('div', { class: 'symbols' }, el('button', { class: t.icon ? '' : 'on', title: 'Automatic', 'aria-label': 'Automatic', onclick: () => { t.icon = undefined; changed(); drawSide(); } }, icon('image')),
      symbols.map(s => el('button', { class: t.icon === s ? 'on' : '', title: s.replaceAll('-', ' '), 'aria-label': s, onclick: () => { t.icon = s; changed(); drawSide(); } }, icon(s))));
    const top = side.scrollTop;
    const result = el('p', { class: 'saved', role: 'status' });
    fill(side, field('Does', kind), more, field('Label', label),
      el('div', { class: 'field', style: { 'margin-top': '16px' } }, el('strong', {}, 'Symbol'), syms),
      el('div', { style: { 'margin-top': '16px' } }, el('strong', {}, 'Color'), el('div', { class: 'colors' }, COLORS.map(c => el('button', { class: (t.color ?? null) === c ? 'on' : '', 'aria-label': c ?? 'Default', style: { background: c ?? '#1e2937' }, onclick: () => { t.color = c ?? undefined; changed(); drawSide(); } })))),
      el('div', { class: 'row', style: { 'margin-top': '20px' } },
        a.type !== 'view' && a.type !== 'page' && el('button', { class: 'btn', onclick: async () => { try { const r = await call('/api/try', a); result.className = r.ok ? 'saved' : 'saved bad'; setText(result, r.message ?? (r.ok ? 'Done.' : 'That didn’t work.')); } catch (e) { setText(result, e.message); } } }, icon('play'), 'Try it'),
        el('button', { class: 'btn', onclick: () => { deck[page].tiles = deck[page].tiles.filter(x => x !== t); chosen = null; draw(); save(true); } }, icon('trash'), 'Delete')), result);
    side.scrollTop = top;
  }
  draw();
}

function keyField(a, changed, field) {
  const mods = ['Ctrl', 'Shift', 'Alt', 'Win'];
  const now = new Set(a.keys ?? []);
  const key = el('select', { onchange: () => set() }, el('option', { value: '' }, 'Choose…'), choices.keys.filter(k => !mods.includes(k)).map(k => el('option', { value: k, selected: now.has(k) }, k)));
  const boxes = mods.map(m => el('input', { type: 'checkbox', checked: now.has(m), onchange: () => set() }));
  const game = el('input', { type: 'checkbox', checked: !!a.allowInGame, onchange: () => { a.allowInGame = game.checked; changed(); } });
  const set = () => { a.keys = [...mods.filter((_, i) => boxes[i].checked), key.value].filter(Boolean); changed(); };
  return [field('Key', key), el('div', { class: 'row wrap', style: { 'margin-top': '10px' } }, mods.map((m, i) => el('label', { class: 'row', style: { gap: '6px' } }, boxes[i], m))),
    el('p', { class: 'note' }, 'Goes to whichever window is in front. One press per tap.'),
    el('label', { class: 'check' }, game, el('span', {}, 'Also send while FFXIV is in front', el('small', { class: 'note' }, 'Off by default so a tap can’t press keys in the game by accident.')))];
}

// ---- settings --------------------------------------------------------------------------------------
async function settingsTab() {
  try { choices ??= await call('/api/choices'); state ??= await call('/api/state'); } catch { return; }
  const s = state.settings, msg = el('p', { class: 'saved', role: 'status' }), found = el('span', { class: 'dim', role: 'status' });
  const adapter = el('select', {}, el('option', { value: '' }, 'Automatic (recommended)'), choices.adapters.map(a => el('option', { value: a.name, selected: a.name === s.adapter }, `${a.name}, ${a.address}${a.isVirtual ? ' (virtual)' : ''}`)));
  const port = el('input', { type: 'number', value: `${s.port}`, min: '1024', max: '65535' });
  const game = el('input', { type: 'text', value: s.gamePath ?? '', placeholder: state.game.folder ?? 'Not found automatically', spellcheck: 'false' });
  const start = el('input', { type: 'checkbox', checked: s.startWithWindows });
  const updates = el('input', { type: 'checkbox', checked: s.checkForUpdates });
  const f = (n, c, h) => el('label', { class: 'field' }, el('span', {}, n), c, h && el('small', {}, h));
  fill(main, el('section', {}, el('h2', {}, 'Settings'), el('div', { class: 'form' },
    el('label', { class: 'check' }, start, el('span', {}, 'Start Nexus when I sign in to Windows')),
    el('label', { class: 'check' }, updates, el('span', {}, 'Look for a new version on GitHub once a day. Nothing is installed by itself.')),
    el('p', { class: 'row' }, el('span', { class: 'dim' }, `This is Nexus Suite ${state.version}.`), el('button', {
      class: 'btn', onclick: async e => {
        const b = e.currentTarget; b.disabled = true; setText(found, 'Looking…');
        try { state = await call('/api/update/check', {}); if (state.update) show('tablet'); else setText(found, 'You have the newest version.'); } catch (x) { setText(found, x.message); }
        b.disabled = false;
      },
    }, 'Check for updates'), found),
    f('FFXIV folder', game, 'Leave empty to find it automatically. Nexus only reads the map pictures and place names.'),
    f('Network adapter', adapter, 'The connection your tablet can reach.'),
    f('Port', port, 'If you change this, run “Allow tablet through firewall” again and update the address on the tablet.'),
    el('p', { style: { 'margin-top': '22px' } }, el('button', {
      class: 'btn main', onclick: async () => {
        try { state = await call('/api/settings', { port: +port.value, adapter: adapter.value || null, gamePath: game.value.trim() || null, startWithWindows: start.checked, checkForUpdates: updates.checked }); msg.className = 'saved'; setText(msg, 'Saved.'); }
        catch (e) { msg.className = 'saved bad'; setText(msg, e.message); }
      },
    }, 'Save')), msg)));
}

// ---- diagnostics -----------------------------------------------------------------------------------
async function helpTab() {
  const pre = el('pre', {}, 'Loading…'), msg = el('span', { class: 'dim', role: 'status' });
  const refresh = async () => { try { setText(pre, await (await fetch('/api/report')).text()); } catch { setText(pre, 'Nexus isn’t answering.'); } };
  fill(main, el('section', {}, el('h2', {}, 'Diagnostics'), el('p', { class: 'dim' }, 'This report leaves out pairing codes, window titles and your Windows user name.'),
    el('div', { class: 'row', style: { margin: '18px 0' } }, el('button', { class: 'btn', onclick: refresh }, icon('refresh-cw'), 'Refresh'),
      el('button', { class: 'btn', onclick: async () => { await navigator.clipboard.writeText(pre.textContent); setText(msg, 'Copied.'); } }, icon('file-text'), 'Copy report'), msg), pre));
  refresh();
}

fill(app, el('div', { class: 'shell' }, nav, main));
show(tab);
poll();
