// Live link to the PC: reconnects by itself, notices silent drops, and asks only for what's on screen.
const listeners = new Map();
export const store = {};
export const link = { up: false, paired: null, device: '', version: '', pc: true, since: Date.now(), trying: false, reached: false };

let ws = null, wanted = new Set(), tries = 0, timer = 0, lastSeen = 0, rid = 0;
const waiting = new Map();

export function on(topic, fn) {
  if (!listeners.has(topic)) listeners.set(topic, new Set());
  listeners.get(topic).add(fn);
  return () => listeners.get(topic).delete(fn);
}
function emit(topic, data) {
  for (const f of [...(listeners.get(topic) ?? [])]) {
    try { f(data); } catch (e) { console.error(topic, e); }
  }
}

export function subscribe(topics) {
  wanted = new Set(topics);
  sendSubs();
}
function sendSubs() { raw({ t: 'sub', topics: document.hidden ? [] : [...wanted] }); }
function raw(m) {
  if (ws?.readyState !== WebSocket.OPEN) return false;
  ws.send(JSON.stringify(m));
  return true;
}

// Fire and forget, for sliders.
export const push = raw;

// Sends a request and resolves with { ok, message }.
export function ask(m) {
  return new Promise(done => {
    const id = ++rid;
    if (!raw({ ...m, rid: id })) return done({ ok: false, message: 'Not connected to the PC.' });
    const t = setTimeout(() => { waiting.delete(id); done({ ok: false, message: 'The PC did not answer.' }); }, 6000);
    waiting.set(id, r => { clearTimeout(t); done(r); });
  });
}

function setUp(up) {
  if (link.up === up) return;
  link.up = up;
  link.since = Date.now();
  emit('link', link);
}

async function me() {
  const c = new AbortController(), t = setTimeout(() => c.abort(), 3000);
  try {
    const r = await fetch('/api/me', { signal: c.signal, cache: 'no-store' });
    return r.ok ? await r.json() : null;
  } catch { return null; }
  finally { clearTimeout(t); }
}

// Asks again on a fresh connection when there is no quick answer: the first try may have gone out on a connection
// that died while the tablet slept. Null only when every try failed.
function reach() {
  return new Promise(done => {
    let sent = 0, ended = 0, over = false;
    const ask = () => {
      if (over || sent >= 4) return;
      sent++;
      const next = setTimeout(ask, 500);
      me().then(m => {
        ended++;
        if (over) return;
        if (m || ended === 4) { over = true; clearTimeout(next); done(m); } else ask();
      });
    };
    ask();
  });
}

// ---- connecting -----------------------------------------------------------------------------------
// One attempt runs at a time and always ends: with the PC's greeting, a refusal or the time limit. tick() starts the
// next one, so nothing depends on a browser event that may never come.
const GREETING = 5000, GREETING_NEAR = 3500, SILENT = 20000; // the shorter limit applies once the PC has answered another request
let round = 0, trying = false, began = 0, due = 0, stuck = 0, ticked = Date.now();

function setTrying(on) { if (trying !== on) { trying = on; link.trying = on; emit('trying', on); } }
function discard() {
  const s = ws;
  ws = null;
  try { s?.close(); } catch { /* already closed */ }
}

export function connect() {
  if (link.up) return;
  discard();
  const mine = ++round;
  let opened = false, reached = false;
  began = Date.now();
  setTrying(true);
  const open = () => {
    opened = true;
    let s;
    try { s = ws = new WebSocket(`wss://${location.host}/ws`); } catch { return failed(); }
    s.onmessage = e => { if (s === ws) heard(e.data); };
    s.onclose = () => { if (s !== ws) return; if (link.up) dropped(); else { if (reached) stuck += 1; failed(); } };
  };
  // Doesn't wait for the answer below: after a tablet wakes, either one can hang while the other works.
  if (link.paired) open();
  reach().then(m => {
    if (mine !== round || link.up) return;
    if (!m) { if (!opened) failed(); return; }
    reached = link.reached = true;
    if (!m.paired) {
      link.pc = m.pc !== false;
      discard(); round++; due = Infinity; setTrying(false);
      if (link.paired !== false) { link.paired = false; emit('paired', false); }
      return;
    }
    if (!link.paired) { link.paired = true; emit('paired', true); }
    if (!opened) open();
  });
  link.reached = false;
}

function heard(text) {
  lastSeen = Date.now();
  let d;
  try { d = JSON.parse(text); } catch { return; }
  if (d.t === 'ping') return;
  if (d.t === 'result') { waiting.get(d.rid)?.(d); waiting.delete(d.rid); if (!d.rid && !d.ok) emit('problem', d.message); return; }
  if (d.t === 'hello') {
    tries = stuck = 0;
    // A newer app version was installed on the PC: load its page.
    if (link.version && link.version !== d.version) return location.reload();
    Object.assign(link, { device: d.device, version: d.version, pc: d.pc !== false });
    setTrying(false);
    emit('layout', d.layout);
    setUp(true);
    sendSubs();
    return;
  }
  store[d.t] = d;
  emit(d.t, d);
}

function failed() {
  discard();
  setTrying(false);
  // On iPads, live connections can stop working after sleep while everything else still does (WebKit bug 308073).
  // Only a fresh page helps then. The PC has just answered, so the page will load.
  if (stuck >= 6 && link.reached && !document.hidden) {
    let last = 0;
    try { last = +sessionStorage.getItem('reloaded') || 0; sessionStorage.setItem('reloaded', Date.now()); } catch { last = Date.now(); }
    stuck = 0;
    if (Date.now() - last > 60000) return location.reload();
  }
  later(Math.min(5000, 600 * 1.7 ** tries++) * (0.8 + Math.random() * 0.4));
}

function dropped() {
  discard();
  for (const f of waiting.values()) f({ ok: false, message: 'Connection lost.' });
  waiting.clear();
  setUp(false);
  later(300);
}

function later(ms) {
  due = Date.now() + ms;
  clearTimeout(timer);
  timer = setTimeout(tick, ms + 20);
}

function tick() {
  const now = Date.now(), slept = now - ticked > 4000;
  ticked = now;
  if (link.up) { if (now - lastSeen > SILENT) dropped(); else if (slept) probe(); }
  else if (trying) { if (now - began > (link.reached ? GREETING_NEAR : GREETING)) { if (link.reached) stuck += 3; failed(); } }
  else if (now >= due) connect();
}
setInterval(tick, 1000);

// Asks the PC for a sign of life. The PC also sends something at least every 8 seconds by itself.
function probe() {
  const s = ws, asked = Date.now();
  raw({ t: 'ping', rid: ++rid });
  setTimeout(() => { if (s === ws && link.up && lastSeen < asked) dropped(); }, 3000);
}

/** For the button and for news from the system. An attempt that has only just begun is left alone. */
export function retryNow() {
  if (link.up || link.paired === false) return;
  tries = 0;
  if (!trying || Date.now() - began > 1500) connect();
}

addEventListener('online', retryNow);
function shown() {
  sendSubs();
  if (document.hidden) return;
  ticked = Date.now();
  if (link.up) { if (Date.now() - lastSeen > 12000) dropped(); else probe(); }
  // Right after waking, the tablet's own network often isn't ready yet.
  else if (link.paired !== false) { tries = 0; if (!trying || Date.now() - began > 1500) { discard(); round++; setTrying(false); later(300); } }
}
document.addEventListener('visibilitychange', shown);
addEventListener('pageshow', e => { if (e.persisted) shown(); });

/** fetch with a time limit. Without one, a request lost while the tablet slept would never end. */
export function get(path, ms = 25000) {
  const c = new AbortController();
  setTimeout(() => c.abort(), ms);
  return fetch(path, { signal: c.signal });
}
