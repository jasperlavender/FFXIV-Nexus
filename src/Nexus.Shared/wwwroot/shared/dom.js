// Tiny DOM helper. Text always goes in as text, never as HTML.
export function el(tag, props = {}, ...kids) {
  const n = document.createElement(tag);
  for (const [k, v] of Object.entries(props)) {
    if (v === undefined || v === null || v === false) continue;
    if (k === 'class') n.className = v;
    else if (k === 'style') for (const [p, s] of Object.entries(v)) n.style.setProperty(p, s);
    else if (k.startsWith('on')) n.addEventListener(k.slice(2), v);
    else if (k in n && k !== 'list' && typeof v !== 'string') n[k] = v;
    else n.setAttribute(k, v === true ? '' : v);
  }
  add(n, kids);
  return n;
}

function add(n, kids) {
  for (const k of kids.flat(9)) if (k !== undefined && k !== null && k !== false) n.append(k);
}

export function fill(n, ...kids) { n.replaceChildren(); add(n, kids); return n; }

const NS = 'http://www.w3.org/2000/svg';
// The symbols are kept inside the page, so they still show after the PC goes away.
fetch('/shared/icons.svg').then(r => r.text()).then(t => {
  const s = new DOMParser().parseFromString(t, 'image/svg+xml').documentElement;
  s.setAttribute('width', '0'); s.setAttribute('height', '0');
  s.style.position = 'absolute';
  document.body.prepend(document.importNode(s, true));
}).catch(() => {});
export function icon(name, cls = '') {
  const s = document.createElementNS(NS, 'svg');
  s.setAttribute('class', `ic ${cls}`);
  s.setAttribute('aria-hidden', 'true');
  const u = document.createElementNS(NS, 'use');
  u.setAttribute('href', `#i-${name}`);
  s.append(u);
  return s;
}

export function setIcon(svg, name) {
  const u = svg.firstChild, h = `#i-${name}`;
  if (u.getAttribute('href') !== h) u.setAttribute('href', h);
}

export function setText(n, t) { t = String(t); if (n.textContent !== t) n.textContent = t; }

// Keeps a list in step with data, reusing rows so scrolling and touches aren't interrupted.
export function keyed(parent, items, key, make) {
  const old = parent._rows ?? new Map(), now = new Map();
  let at = parent.firstChild;
  for (const it of items) {
    const k = key(it);
    if (now.has(k)) continue;
    let row = old.get(k);
    if (!row) row = make(it);
    now.set(k, row);
    row.update?.(it);
    if (row.node === at) at = at.nextSibling;
    else parent.insertBefore(row.node, at);
  }
  for (const [k, row] of old) if (!now.has(k)) row.node.remove();
  parent._rows = now;
}
