// Live link to the PC: reconnects by itself, notices silent drops, and asks only for what's on screen.
const listeners = new Map();
export const store = {};
export const link = { up: false, paired: null, device: '', version: '', pc: true, since: Date.now() };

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

export async function me() {
  const c = new AbortController(), t = setTimeout(() => c.abort(), 5000);
  try {
    const r = await fetch('/api/me', { signal: c.signal, cache: 'no-store' });
    return r.ok ? await r.json() : null;
  } catch { return null; }
  finally { clearTimeout(t); }
}

export async function connect() {
  clearTimeout(timer);
  if (ws) return;
  const m = await me();
  if (ws) return;
  if (!m) return retry();
  if (!m.paired) link.pc = m.pc !== false;
  if (link.paired !== m.paired) { link.paired = m.paired; emit('paired', m.paired); }
  if (!m.paired) return;

  const s = ws = new WebSocket(`wss://${location.host}/ws`);
  lastSeen = Date.now();
  s.onopen = () => { lastSeen = Date.now(); };
  s.onmessage = e => {
    if (s !== ws) return;
    lastSeen = Date.now();
    const d = JSON.parse(e.data);
    if (d.t === 'ping') return;
    if (d.t === 'result') { waiting.get(d.rid)?.(d); waiting.delete(d.rid); if (!d.rid && !d.ok) emit('problem', d.message); return; }
    if (d.t === 'hello') {
      tries = 0;
      // A newer app version was installed on the PC: load its page.
      if (link.version && link.version !== d.version) return location.reload();
      Object.assign(link, { device: d.device, version: d.version, pc: d.pc !== false });
      emit('layout', d.layout);
      setUp(true);
      sendSubs();
      return;
    }
    store[d.t] = d;
    emit(d.t, d);
  };
  s.onclose = () => { if (s === ws) dropped(); };
}

function dropped() {
  const s = ws;
  ws = null;
  try { s?.close(); } catch { /* already closed */ }
  for (const f of waiting.values()) f({ ok: false, message: 'Connection lost.' });
  waiting.clear();
  setUp(false);
  retry();
}

function retry() {
  clearTimeout(timer);
  const wait = Math.min(10000, 700 * 1.7 ** tries++) * (0.8 + Math.random() * 0.4);
  timer = setTimeout(connect, wait);
}

export function retryNow() { tries = 0; if (!ws) connect(); }

// The PC sends something at least every 8 seconds, so silence means the link is dead.
setInterval(() => { if (ws && Date.now() - lastSeen > 20000) dropped(); }, 4000);
addEventListener('online', retryNow);
document.addEventListener('visibilitychange', () => {
  if (document.hidden) return sendSubs();
  if (ws && Date.now() - lastSeen > 12000) dropped();
  retryNow();
  sendSubs();
});
