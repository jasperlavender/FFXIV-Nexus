// Activities: progress the game already knows. Anything it hasn't loaded is said to be missing, never shown as zero.
import { el, icon, fill, setText } from '/shared/dom.js';
import { on, store, get } from './net.js';
import { bus, prefs, seg, group } from './common.js';

const TABS = { now: 'Overview', quests: 'Quests', hunts: 'Hunts', challenge: 'Challenge Log', bingo: 'Wondrous Tails', fates: 'Shared FATEs', logs: 'Logs' };
const LOGS = { vistas: 'Sightseeing', crafting: 'Crafting', gathering: 'Gathering', fishing: 'Fishing', spearfishing: 'Spearfishing', achievements: 'Achievements' };
let tab = 'now', logKind = 'vistas', logGroup = '', logMissing = true, logQuery = '', openOnly = true;
const opened = new Map(); // hunting logs opened or closed by hand

let skew = 0;
on('activities', a => { skew = a.resets.now - Date.now() / 1000; });
const now = () => Date.now() / 1000 + skew;
export const ago = s => s < 90 ? 'just now' : s < 5400 ? `${Math.round(s / 60)} min ago` : s < 129600 ? `${Math.round(s / 3600)} h ago` : `${Math.round(s / 86400)} days ago`;
const until = t => { const s = Math.max(0, t - now()), d = Math.floor(s / 86400), h = Math.floor(s / 3600) % 24, m = Math.floor(s / 60) % 60; return s <= 0 ? 'now' : d ? `${d} d ${h} h` : h ? `${h} h ${m} min` : `${m} min`; };
const at = t => new Date((t - skew) * 1000).toLocaleString([], { weekday: 'short', hour: 'numeric', minute: '2-digit' });
const many = (n, w) => `${n.toLocaleString('en-US')} ${w}${n === 1 ? '' : 's'}`;

export function activitiesView() {
  const tabs = el('div', { class: 'tabs' }), state = el('div'), body = el('div');
  const node = el('div', { class: 'view' }, tabs, state, body);
  const count = [];

  const nothing = (ic, title, text) => el('div', { class: 'empty' }, icon(ic), el('strong', {}, title), text && el('p', {}, text));
  const note = t => el('p', { class: 'dim hint' }, t);
  const bar = (n, of) => { const i = el('i'); i.style.transform = `scaleX(${of ? Math.min(1, n / of) : 0})`; return el('div', { class: 'meter' }, i); };
  const veil = (locked, name, what = 'Not reached yet') => locked && !prefs.get().spoilers ? el('span', { class: 'dim' }, icon('eye-off', 'sm'), ` ${what}`) : name;
  const tick = f => { const n = el('span', { class: 'num' }); const u = () => setText(n, f()); u(); count.push(u); return n; };
  // One button per map, since a target can live in several places.
  const where = (spots, name, text, quest) => (spots ?? []).filter(Boolean).slice(0, 4).map(s => el('button', {
    class: 'chip place', onclick: () => bus.emit('locate', { mapId: s.map, x: s.x, y: s.y, mark: { layer: 'quest', name, text, quest, area: s.area, place: s.place }, from: node }),
  }, icon('map-pin'), el('span', { class: 'ellipsis' }, [s.zone, s.place !== s.zone && s.place].filter(Boolean).join(', '))));

  function head(a) {
    const s = a?.state;
    fill(state, s === 'saved' && el('p', { class: 'stale' }, icon('clock'), `Saved progress from ${ago(now() - a.at)}. It updates when you’re logged in to the game.`),
      a?.problems?.length > 0 && el('p', { class: 'stale' }, icon('triangle-alert'), `Some parts couldn’t be read: ${a.problems.join(', ')}. The Nexus plugin may need an update.`));
  }

  // ---- overview ----------------------------------------------------------------------------------
  function overview(a) {
    const r = a.resets;
    const timer = (name, t, more) => el('div', { class: 'stat' }, el('div', { class: 'row' }, icon('clock'), el('span', {}, name)), el('strong', { class: 'big time' }, tick(() => until(t))), el('span', { class: 'dim' }, more ?? at(t)));
    const card = (to, name, done, of, text, kind) => el('button', { class: 'stat', onclick: () => { tab = to; if (kind) { logKind = kind; logGroup = ''; } node.scrollTop = 0; render(); } },
      el('div', { class: 'row' }, el('strong', { class: 'grow' }, name), done !== null && el('span', { class: 'num' }, `${done.toLocaleString('en-US')} / ${of.toLocaleString('en-US')}`)), done !== null && bar(done, of), el('span', { class: 'dim' }, text));
    const cards = [];
    if (a.state === 'live' || a.state === 'saved') {
      if (a.quests) cards.push(card('quests', 'Quest journal', null, 0, `${many(a.quests.length, 'active quest')}${a.quests.some(q => q.ready) ? `, ${a.quests.filter(q => q.ready).length} ready to hand in` : ''}`));
      if (a.bills) { const h = a.bills.filter(b => b.held), t = h.flatMap(b => b.list); cards.push(card('hunts', 'Hunt bills', h.length ? t.filter(x => x.have >= x.need).length : null, t.length, h.length ? `${many(h.length, 'bill')} in hand` : 'No bills in hand')); }
      if (a.challenge?.sure) { const c = a.challenge.list.filter(x => !x.locked || x.done); cards.push(card('challenge', 'Challenge Log', a.challenge.past ? null : c.filter(x => x.done).length, c.length, a.challenge.past ? 'Reset since this was saved' : `Resets in ${until(r.weekly)}`)); }
      if (a.bingo?.held) cards.push(card('bingo', 'Wondrous Tails', a.bingo.expired ? null : a.bingo.stickers, 9, a.bingo.expired ? 'This journal has expired' : `${a.bingo.tasks.filter(t => t.state === 1).length} ready to claim`));
      for (const l of a.logs ?? []) if (l.loaded) cards.push(card('logs', LOGS[l.kind], l.done, l.total, `${(100 * l.done / l.total).toFixed(1)}%${l.at && a.state === 'live' && now() - l.at > 600 ? `, as of ${ago(now() - l.at)}` : ''}`, l.kind));
    }
    return [
      el('div', { class: 'stats' }, timer('Daily reset', r.daily), timer('Weekly reset', r.weekly), timer('Grand Company supply', r.supply),
        r.leves !== undefined && el('div', { class: 'stat' }, el('div', { class: 'row' }, icon('file-text'), el('span', {}, 'Leve allowances')), el('strong', { class: 'big num' }, r.leves), r.nextLeves && el('span', { class: 'dim' }, 'More in ', tick(() => until(r.nextLeves)))),
        r.societies !== undefined && el('div', { class: 'stat' }, el('div', { class: 'row' }, icon('users'), el('span', {}, 'Society quests')), el('strong', { class: 'big num' }, r.societies), el('span', { class: 'dim' }, 'allowances left today')),
        r.nextMap && el('div', { class: 'stat' }, el('div', { class: 'row' }, icon('map'), el('span', {}, 'Treasure map')), el('strong', { class: 'big time' }, tick(() => r.nextMap <= now() ? 'Ready' : until(r.nextMap))), el('span', { class: 'dim' }, 'to gather the next one'))),
      cards.length ? [el('h3', {}, 'Progress'), el('div', { class: 'stats' }, cards)]
        : a.state === 'loading' ? note('Reading activity names from your game files…') : a.state === 'error' ? note(a.problem) : note('Your progress appears here once you log in to the game with the Nexus plugin running.'),
    ];
  }

  // ---- quests ------------------------------------------------------------------------------------
  function quests(a) {
    if (!a.quests) return missing('Quest journal');
    const open = a.open?.length > 0 && [el('h3', {}, 'You can start here'), el('div', { class: 'cards' }, a.open.map(q => el('div', { class: 'panel' }, el('div', { class: 'row' }, el('strong', { class: 'grow' }, q.name), el('span', { class: 'dim num' }, `Lv ${q.level}`)), el('div', { class: 'chips' }, where(q.spots, q.name, `You can start this quest. Level ${q.level}.`, q.id)))))];
    return [!a.quests.length ? note('No active quests.') : el('div', { class: 'cards' }, [...a.quests].sort((x, y) => y.priority - x.priority || y.ready - x.ready).map(q => el('div', { class: 'panel' },
      el('div', { class: 'row' }, el('strong', { class: 'grow' }, q.name), q.priority && icon('star', 'fav sm'), q.ready && el('span', { class: 'tag' }, 'Hand in')),
      q.objectives.length ? q.objectives.map(o => [el('p', { class: 'dim' }, o.text), el('div', { class: 'chips' }, where(o.spots, q.name, o.text, q.id))]) : el('p', { class: 'dim' }, 'The game gives no objective text for this step.')))),
    a.leves?.length > 0 && [el('h3', {}, 'Levequests'), a.leves.map(l => el('div', { class: 'item' }, l))], open];
  }

  // ---- hunts -------------------------------------------------------------------------------------
  const target = (name, have, need, spots, text) => el('div', { class: have >= need ? 'target done' : 'target' }, el('div', { class: 'row' }, el('span', { class: 'grow' }, name), el('span', { class: 'num' }, have >= need ? icon('check', 'sm') : `${have} / ${need}`)), have < need && spots);
  function hunts(a) {
    const held = a.bills?.filter(b => b.held) ?? [], free = a.bills?.filter(b => !b.held && b.unlocked) ?? [];
    return [
      el('h3', {}, 'Hunt bills'),
      !a.bills ? missing('Hunt bills') : [
        a.state === 'saved' && a.billsPast && note('New daily bills are out since this was saved.'),
        held.length ? el('div', { class: 'cards' }, held.map(b => el('div', { class: 'panel' },
          el('div', { class: 'row' }, el('strong', { class: 'grow' }, b.name), el('span', { class: 'tag' }, b.elite ? 'Weekly' : 'Daily')),
          el('p', { class: 'dim' }, b.expansion, b.newer ? '  ·  A newer bill is available' : ''),
          b.list.map(t => target([t.name, t.fate && el('span', { class: 'dim' }, ' (FATE)')], t.have, t.need, el('div', { class: 'chips' }, where([t.spot], t.name, `${b.name}: ${t.have} of ${t.need}`)))),
          el('p', { class: 'dim num' }, reward(b.list))))) : note('No bills in hand. Pick them up at a hunt board.'),
        free.length > 0 && note(`Not picked up: ${free.map(b => b.name).join(', ')}.`)],
      el('h3', {}, 'Hunting log'),
      !a.log ? missing('Hunting log') : !a.log.length ? note('No hunting log for your classes yet.') : a.log.map(l => el('details', { open: opened.get(l.key) ?? (!l.finished && a.log.filter(x => !x.finished).length === 1), ontoggle: e => opened.set(l.key, e.target.open) },
        el('summary', { class: 'item' }, el('strong', { class: 'grow' }, l.name), el('span', { class: 'dim' }, l.finished ? 'Complete' : `Rank ${l.rank} of ${l.ranks}  ·  ${l.list.filter(e => e.targets.every(t => t.have >= t.need)).length} of ${l.list.length} done`)),
        el('div', { class: 'cards' }, l.list.filter(e => !openOnly || e.targets.some(t => t.have < t.need)).map(e => el('div', { class: 'panel' }, e.targets.map(t => target(veil(t.locked, t.name), t.have, t.need, (!t.locked || prefs.get().spoilers) && el('div', { class: 'chips' }, where(t.spots, t.name, `${l.name} hunting log: ${t.have} of ${t.need}`)))), el('p', { class: 'dim num' }, `${e.exp.toLocaleString('en-US')} EXP`)))))),
      a.log?.length > 0 && el('button', { class: 'chip', onclick: () => { openOnly = !openOnly; render(); } }, openOnly ? 'Show finished targets too' : 'Hide finished targets'),
    ];
  }
  const reward = list => { const s = k => list.reduce((n, t) => n + t[k], 0); return ['Rewards in total:', [s('gil') && `${s('gil').toLocaleString('en-US')} gil`, s('exp') && `${s('exp').toLocaleString('en-US')} EXP`, s('seals') && `${s('seals')} hunt currency`].filter(Boolean).join(', ')].join(' '); };

  // ---- challenge log -----------------------------------------------------------------------------
  function challenge(a) {
    const c = a.challenge;
    if (!c) return missing('Challenge Log');
    if (!c.sure) return nothing('list-checks', 'Not certain yet', 'The game reports nothing completed, which can also mean it hasn’t loaded the log. Open the Challenge Log in the game once to be sure.');
    const items = [...c.list].filter(x => !openOnly || !x.done);
    return [c.past && note('The log has reset since this was saved.'), note('Counts are known only for the category last opened in the game. Completed entries are always shown.'),
      el('div', { class: 'bar' }, el('button', { class: openOnly ? 'chip on' : 'chip', 'aria-pressed': `${openOnly}`, onclick: () => { openOnly = !openOnly; render(); } }, 'Only unfinished')),
      [...group(items, x => x.category || 'Other')].map(([g, xs]) => [el('h3', {}, g), xs.map(x => el('div', { class: x.done ? 'item done' : 'item' }, icon(x.done ? 'check' : 'square'),
        el('span', { class: 'grow col' }, el('span', {}, veil(x.locked && !x.done, x.name, 'Not unlocked yet')), (!x.locked || x.done || prefs.get().spoilers) && el('small', { class: 'dim' }, x.text)),
        !x.done && x.count !== undefined && el('span', { class: 'num' }, `${x.count} / ${x.need}`), x.gil > 0 && !x.locked && el('span', { class: 'gil num' }, `${x.gil.toLocaleString('en-US')} gil`)))])];
  }

  // ---- wondrous tails ----------------------------------------------------------------------------
  function bingo(a) {
    const b = a.bingo;
    if (!b) return missing('Wondrous Tails');
    if (!b.held) return nothing('list-checks', 'No journal this week', 'Pick one up from Khloe Aliapoh in Idyllshire.');
    return [
      el('div', { class: 'stats' },
        el('div', { class: 'stat' }, el('span', {}, 'Stickers'), el('strong', { class: 'big num' }, `${b.stickers} / 9`), bar(b.stickers, 9)),
        el('div', { class: 'stat' }, el('span', {}, 'Second Chance points'), el('strong', { class: 'big num' }, b.secondChance)),
        el('div', { class: 'stat' }, el('span', {}, b.expired ? 'Expired' : 'Hand in within'), el('strong', { class: 'big time' }, b.expired ? 'Expired' : tick(() => until(b.expires)))),
        b.grid && el('div', { class: 'stat' }, el('span', {}, 'Stickers on the page'), el('div', { class: 'bingo', role: 'img', 'aria-label': `${b.stickers} stickers placed` }, b.grid.map(g => el('i', { class: g ? 'on' : '' }))))),
      el('h3', {}, 'Duties'),
      el('div', { class: 'cards' }, [...b.tasks].sort((x, y) => (x.state === 1 ? 0 : x.state === 0 ? 1 : 2) - (y.state === 1 ? 0 : y.state === 0 ? 1 : 2)).map(t => el('div', { class: t.state === 2 ? 'panel done' : 'panel' },
        el('div', { class: 'row' }, el('strong', { class: 'grow' }, t.text), el('span', { class: t.state === 1 ? 'tag hot' : 'tag' }, ['Open', 'Claim sticker', 'Done'][t.state] ?? '')),
        t.duties.length > 0 && t.state === 0 && (prefs.get().spoilers ? el('p', { class: 'dim' }, `Any of: ${t.duties.join(', ')}`) : el('p', { class: 'dim' }, `${many(t.duties.length, 'matching duty').replace('dutys', 'duties')}`))))),
      note('Reward choices aren’t shown, because which reward goes with which line isn’t confirmed.')];
  }

  // ---- shared fates ------------------------------------------------------------------------------
  function fates(a) {
    const f = a.fates;
    return [note(f.at ? `Read ${ago(now() - f.at)}, when the Shared FATE window was last open in the game.` : 'The game only loads this when you open Shared FATE (under Travel). Nexus remembers it afterwards.'),
      [...group(f.list, z => z.region)].map(([g, zs]) => [zs.every(z => z.locked) && !prefs.get().spoilers ? el('h3', {}, 'A region you haven’t reached') : el('h3', {}, g), el('div', { class: 'cards' }, zs.map(z => el('div', { class: 'panel' },
        el('div', { class: 'row' }, el('strong', { class: 'grow' }, veil(z.locked, z.name)), z.rank !== undefined && el('span', { class: 'num' }, z.done ? 'Complete' : `Rank ${z.rank} of ${z.max}`)),
        z.rank === undefined ? el('p', { class: 'dim' }, 'Not loaded') : !z.done && z.need && [el('p', { class: 'dim num' }, `${z.progress} of ${z.need} FATEs to the next rank`), bar(z.progress, z.need)])))])];
  }

  // ---- large logs --------------------------------------------------------------------------------
  let pageBox = null, ask = 0, wait = 0;
  function logs(a) {
    const sum = a.logs?.find(l => l.kind === logKind);
    const box = el('input', { type: 'search', placeholder: 'Search', value: logQuery, autocomplete: 'off', spellcheck: 'false' });
    box.addEventListener('input', () => { logQuery = box.value; clearTimeout(wait); wait = setTimeout(load, 250); });
    pageBox = el('div');
    load();
    return [el('div', { class: 'bar' }, el('div', { class: 'chips' }, Object.entries(LOGS).map(([k, n]) => el('button', { class: k === logKind ? 'chip on' : 'chip', onclick: () => { logKind = k; logGroup = ''; render(); } }, n)))),
      sum?.loaded && el('div', { class: 'bar' }, el('label', { class: 'search grow' }, icon('search'), box), seg(logMissing ? 'open' : 'all', [['open', 'Not done'], ['all', 'All']], k => { logMissing = k === 'open'; render(); })),
      sum?.loaded && logKind === 'crafting' && sum.untracked > 0 && note(`${sum.untracked.toLocaleString('en-US')} newer recipes aren’t listed, because Nexus can’t read whether you’ve made them.`),
      logKind === 'achievements' && sum?.at && note(`As of ${ago(now() - sum.at)}. The game loads achievements when you open their window.`),
      pageBox];
  }
  async function load() {
    const mine = ++ask, box = pageBox, q = new URLSearchParams({ missing: logMissing, all: !!prefs.get().spoilers });
    if (logGroup) q.set('group', logGroup);
    if (logQuery.trim()) q.set('q', logQuery.trim().slice(0, 60));
    let j;
    try { const r = await get(`/api/log/${logKind}?${q}`); if (!r.ok) throw 0; j = await r.json(); } catch { if (mine === ask && box === pageBox) fill(box, note('Couldn’t load this from your PC.')); return; }
    if (mine !== ask || box !== pageBox) return;
    if (!j.loaded) return fill(box, logKind === 'achievements' ? nothing('list-checks', 'Not loaded yet', 'Open Achievements in the game once. Nexus remembers them afterwards.') : missing(LOGS[logKind]));
    const row = x => {
      const hid = x.locked && !prefs.get().spoilers, vista = logKind === 'vistas';
      return el('div', { class: x.done ? 'item done' : 'item' }, icon(x.done ? 'check' : 'square'),
        el('span', { class: 'grow col' }, el('span', {}, veil(x.locked, x.name, vista ? 'Undiscovered vista' : 'Hidden')), (vista || !hid) && x.text && el('small', { class: 'dim' }, x.text)),
        !hid && el('span', { class: 'dim num' }, x.level ? `Lv ${x.level}${'★'.repeat(x.stars ?? 0)}` : x.points ? `${x.points} pts` : ''),
        !hid && !x.done && where(x.spots, x.name, LOGS[logKind]).slice(0, 2));
    };
    const pick = g => { logGroup = g; load(); };
    fill(box, j.groups.length > 9 ? el('div', { class: 'bar' }, el('select', { 'aria-label': 'Zone', onchange: e => pick(e.target.value) }, el('option', { value: '' }, 'All zones and groups'),
      j.groups.map(g => el('option', { value: g.name, selected: g.name === logGroup }, `${g.name}  (${g.done} of ${g.total})`)))) : j.groups.length > 1 && el('div', { class: 'chips groups' }, el('button', { class: logGroup ? 'chip' : 'chip on', onclick: () => pick('') }, 'All'),
      j.groups.map(g => el('button', { class: g.name === logGroup ? 'chip on' : 'chip', onclick: () => pick(g.name) }, g.name, el('small', { class: 'num' }, `${g.done}/${g.total}`)))),
    j.hiddenGroups > 0 && note(`${many(j.hiddenGroups, 'zone')} you haven’t reached ${j.hiddenGroups === 1 ? 'isn’t' : 'aren’t'} named here.`),
    j.list.length ? j.list.map(row) : nothing('check', logQuery ? 'Nothing matches' : 'All done here'), j.count > j.list.length && note(`${(j.count - j.list.length).toLocaleString('en-US')} more. Pick a group or search to narrow the list.`));
  }

  const missing = name => nothing('list-checks', `${name}: not available`, 'The game hasn’t given this information yet.');

  function render() {
    const a = store.activities, p = prefs.get();
    count.length = 0; pageBox = null;
    fill(tabs, Object.entries(TABS).map(([k, n]) => el('button', { class: k === tab ? 'tab on' : 'tab', onclick: () => { tab = k; node.scrollTop = 0; render(); } }, n)),
      el('button', { class: p.spoilers ? 'tab on' : 'tab', 'aria-pressed': `${!!p.spoilers}`, 'aria-label': 'Show spoilers', onclick: () => prefs.set({ spoilers: !p.spoilers }) }, icon(p.spoilers ? 'eye' : 'eye-off')));
    if (!a) { fill(state); return fill(body, note('Loading…')); }
    head(a);
    if (a.state !== 'live' && a.state !== 'saved' && tab !== 'now')
      return fill(body, a.state === 'loading' ? note('Reading activity names from your game files…') : nothing('list-checks', a.state === 'error' ? 'Not available' : 'No progress yet', a.problem ?? 'Log in to the game with the Nexus plugin running.'));
    fill(body, { now: overview, quests, hunts, challenge, bingo, fates, logs }[tab](a));
  }
  // Typing in the search box must not be interrupted by a change in the game.
  const changed = () => { if (tab === 'logs' && pageBox && node.contains(document.activeElement) && document.activeElement.tagName === 'INPUT') { head(store.activities); load(); } else render(); };
  const timer = setInterval(() => count.forEach(f => f()), 15000);
  render();
  const offs = [on('activities', changed), bus.on('prefs', render)];
  return { node, topics: ['activities'], destroy() { offs.forEach(f => f()); clearInterval(timer); clearTimeout(wait); ask++; } };
}
