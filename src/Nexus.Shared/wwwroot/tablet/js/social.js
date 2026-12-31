// Social: people lists the game client already holds. Each list says how old it is.
import { el, icon, fill } from '/shared/dom.js';
import { on, store, push } from './net.js';
import { bus } from './common.js';
import { ago } from './activities.js';

let tab = 'friends', online = false, query = '', skew = 0;
on('social', s => { skew = s.now - Date.now() / 1000; });

export function socialView() {
  const tabs = el('div', { class: 'tabs' }), list = el('div'), box = el('input', { type: 'search', placeholder: 'Search people', value: query, autocomplete: 'off', spellcheck: 'false' });
  const only = el('button', { class: 'chip', onclick: () => { online = !online; render(); } }, icon('users'), 'Online only');
  const node = el('div', { class: 'view' }, tabs, el('div', { class: 'bar' }, el('label', { class: 'search grow' }, icon('search'), box), only), list);
  const nothing = (title, text) => el('div', { class: 'empty' }, icon('users'), el('strong', {}, title), text && el('p', {}, text));
  const note = t => el('p', { class: 'dim hint' }, t);

  // Every list that exists, including ones the game hasn't loaded.
  function lists() {
    const s = store.social, g = s?.groups, got = (k, i) => s?.lists.find(l => l.kind === k && l.index === i);
    const out = [{ id: 'favorites', name: 'Favorites' }, { id: 'party', name: 'Party' }, { id: 'friends', name: 'Friends', data: got('friends', 0), open: 'your Friend List' }];
    if (g?.freeCompany || got('fc', 0)) out.push({ id: 'fc', name: g?.freeCompany ?? got('fc', 0).title, data: got('fc', 0), open: 'the Free Company member list' });
    (g?.linkshells ?? []).forEach((n, i) => out.push({ id: `ls${i}`, name: n, data: got('ls', i), open: `the linkshell “${n}”` }));
    (g?.crossLinkshells ?? []).forEach((n, i) => out.push({ id: `cwls${i}`, name: n, data: got('cwls', i), open: `the cross-world linkshell “${n}”` }));
    return out;
  }

  function person(m, favs, more) {
    const fav = favs.has(m.key);
    return el('div', { class: m.online ? 'item person' : 'item person off' },
      el('span', { class: m.online ? 'dot on' : 'dot', role: 'img', 'aria-label': m.online ? 'Online' : 'Offline' }),
      el('span', { class: 'grow col' }, el('span', { class: 'ellipsis' }, m.name, m.tag && el('small', { class: 'dim' }, ` «${m.tag}»`)),
        el('small', { class: 'dim ellipsis' }, [m.world, m.now && `visiting ${m.now}`, m.online ? m.area : 'Offline'].filter(Boolean).join('  ·  '))),
      el('span', { class: 'dim num' }, [more, m.online && m.status !== 'Online' && m.status, m.job].filter(Boolean).join('  ·  ')),
      el('button', { class: 'round flat', 'aria-label': fav ? `Remove ${m.name} from favorites` : `Add ${m.name} to favorites`, 'aria-pressed': `${fav}`, onclick: () => push({ t: 'fav', key: m.key, on: !fav }) }, icon('star', fav ? 'fav' : '')));
  }

  function render() {
    const s = store.social, g = store.game, all = lists();
    if (!all.some(l => l.id === tab)) tab = 'friends';
    fill(tabs, all.map(l => el('button', { class: l.id === tab ? 'tab on' : 'tab', onclick: () => { tab = l.id; node.scrollTop = 0; render(); } }, l.name)));
    only.classList.toggle('on', online); only.setAttribute('aria-pressed', `${online}`);
    if (!g?.connected) return fill(list, nothing('FFXIV isn’t connected', 'Your lists appear here while the game is running with the Nexus plugin.'));
    if (!g.loggedIn) return fill(list, nothing('Not logged in', 'Log in to a character to see your lists.'));
    if (!s) return fill(list, note('Loading…'));
    const favs = new Set(s.favorites), words = query.toLowerCase().split(/\s+/).filter(Boolean), age = t => ago(Date.now() / 1000 + skew - t);
    const pick = ms => ms.filter(m => (!online || m.online) && words.every(w => `${m.name} ${m.world} ${m.area ?? ''}`.toLowerCase().includes(w))).sort((a, b) => b.online - a.online || favs.has(b.key) - favs.has(a.key) || a.name.localeCompare(b.name));
    const show = (ms, top) => { const f = pick(ms); fill(list, top, f.length ? f.map(m => person(m, favs, m.more)) : nothing(ms.length ? 'Nobody matches' : 'Nobody here')); };

    if (tab === 'party') {
      const p = store.party?.list ?? [];
      if (!p.length) return fill(list, nothing('You’re not in a party'));
      return show(p.map(m => ({ key: m.key, name: m.you ? `${m.name} (you)` : m.name, world: m.world, online: true, job: `${m.job} ${m.level}`, more: m.leader ? 'Leader' : null, area: m.place === 'unknown' ? null : m.area ?? g.zone?.name })), note('Live from the game.'));
    }
    if (tab === 'favorites') {
      if (!favs.size) return fill(list, nothing('No favorites yet', 'Tap the star beside someone to keep them here.'));
      const best = new Map();
      for (const l of s.lists) for (const m of l.list) if (favs.has(m.key) && !(best.get(m.key)?.at > l.at)) best.set(m.key, { ...m, at: l.at });
      const lost = favs.size - best.size;
      return show([...best.values()].map(m => ({ ...m, more: `as of ${age(m.at)}` })), lost > 0 && note(`${lost} more ${lost === 1 ? 'isn’t' : 'aren’t'} in a list the game has loaded.`));
    }
    const l = all.find(x => x.id === tab);
    if (!l.data) return fill(list, nothing('Not loaded yet', `Open ${l.open} in the game once. Nexus only shows lists the game has already loaded.`));
    show(l.data.list, note(`As of ${age(l.data.at)}: ${l.data.list.filter(m => m.online).length} of ${l.data.list.length} online.${l.data.complete ? '' : ' Not everyone is loaded: page through the list in the game to add the rest.'} It updates when the game refreshes the list.`));
  }
  box.addEventListener('input', () => { query = box.value; render(); });
  const timer = setInterval(render, 30000);
  render();
  const offs = [on('social', render), on('game', render), on('party', () => { if (tab === 'party') render(); })];
  return { node, topics: ['social', 'party'], destroy() { offs.forEach(f => f()); clearInterval(timer); } };
}
