// One quest in full, laid out after the game's own journal. Only the current step is ever shown, because later ones never arrive.
import { el, icon } from '/shared/dom.js';
import { get } from './net.js';
import { gil } from './common.js';

/** Resolves with the quest, or { gone } when it is neither accepted nor startable, or { failed }. Without all, slow parts may be left out. */
export async function loadQuest(id, all) {
  try {
    const r = await get(`/api/quest/${id}${all ? '?all=true' : ''}`);
    return r.ok ? await r.json() : r.status === 404 ? { gone: true } : { failed: true };
  } catch { return { failed: true }; }
}

const picture = (src, cls) => el('img', { class: cls, src, alt: '', decoding: 'async', onerror: e => { e.target.remove(); } });
const words = t => t.split('\n').map(p => p.trim()).filter(Boolean).map(p => el('p', {}, p));
const thing = r => el('li', { class: 'reward' }, el('span', { class: 'reward-pic' }, r.icon ? picture(`/img/icon/${r.icon}`) : icon('star')),
  el('span', { class: 'grow' }, r.name, r.hq && el('small', { class: 'dim' }, ' High quality')), r.count > 1 && el('strong', { class: 'num' }, `× ${r.count.toLocaleString('en-US')}`));
const things = list => el('ul', { class: 'rewards' }, list.map(thing));

/** q is the marker that was touched, d the full quest once it has arrived. */
export function questBody(q, d, at, map, go) {
  const f = d?.facts, accepted = d?.name ? d.accepted : q.layer === 'quest', name = d?.name ?? q.name, mark = d?.icon || q.icon;
  const tags = [
    el('span', { class: d?.ready ? 'tag hot' : 'tag' }, d?.ready ? 'Ready to hand in' : accepted ? 'In progress' : 'You can start this'),
    f && el('span', { class: 'tag num' }, `Level ${f.level}`), f?.repeats && el('span', { class: 'tag' }, f.repeats),
  ];
  const head = [
    f?.banner && picture(`/img/quest/${d.id}`, 'quest-banner'),
    el('header', { class: f?.banner ? 'quest-head' : 'quest-head bare' }, mark ? picture(`/img/icon/${mark}`, 'quest-mark') : icon('list-checks'), el('div', { class: 'grow' }, el('h2', {}, name), f?.kind && el('p', { class: 'dim' }, f.kind))),
    el('div', { class: 'quest-tags' }, tags),
  ];
  const where = el('p', { class: 'dim num quest-at' }, at);
  if (!d) return [head, where, q.text && el('p', {}, q.text), el('p', { class: 'dim' }, 'Loading the details…')];
  if (d.gone || d.failed) return [head, where, q.text && el('p', {}, q.text), el('p', { class: 'dim' }, d.gone ? 'This quest isn’t in your journal, and you can’t start it right now.' : 'The details couldn’t be loaded. Close this and try again.')];

  const spot = (s, text) => el('button', { class: 'chip place', onclick: () => go({ ...s, text }) }, icon('map-pin'), el('span', { class: 'ellipsis' }, s.map === map.id ? 'Show on this map' : s.zone || s.place || 'Show on the map'));
  const rewards = f && [
    (f.exp > 0 || f.gil > 0) && el('div', { class: 'quest-sums' },
      f.exp > 0 && el('span', { class: 'num' }, el('strong', {}, f.exp.toLocaleString('en-US')), el('small', {}, f.expGrows ? ' EXP or more' : ' EXP')), f.gil > 0 && gil(f.gil)),
    f.expGrows && f.exp > 0 && el('p', { class: 'dim' }, 'The EXP grows with your level.'),
    f.items.length > 0 && things(f.items), f.itemsNote && el('p', { class: 'dim' }, f.itemsNote),
    f.choice.length > 0 && [el('h4', {}, f.choice.length > 1 ? 'Choose one' : 'Optional'), things(f.choice)],
    f.unlocks.length > 0 && [el('h4', {}, 'Also gives you'), things(f.unlocks)],
    f.secret && el('p', { class: 'dim' }, 'The game keeps some of the rewards secret until you finish.'),
  ].flat().filter(Boolean);
  return [
    head, where,
    d.state === 'saved' && el('p', { class: 'dim' }, 'Saved from the last time the game ran.'),
    d.about && el('section', { class: 'quest-about' }, words(d.about)),
    d.story && el('section', {}, el('h3', {}, 'Journal'), words(d.story)),
    !d.about && !d.story && el('p', { class: 'dim' }, accepted ? 'The game gives no journal text for this quest yet.' : 'Its description hasn’t arrived from the game yet.'),
    accepted && el('section', {}, el('h3', {}, d.ready ? 'To finish' : 'What to do now'), d.objectives?.length
      ? el('ul', { class: 'quest-todo' }, d.objectives.map(o => el('li', {}, el('p', {}, o.text), o.spots.length > 0 && el('div', { class: 'chips' }, o.spots.slice(0, 4).map(s => spot(s, o.text))))))
      : el('p', { class: 'dim' }, 'The game gives no objective text for this step.')),
    f ? [
      el('section', {}, el('h3', {}, 'Rewards'), rewards.length ? rewards : el('p', { class: 'dim' }, 'The game files list none.')),
      el('section', {}, el('h3', {}, 'Requirements'), el('ul', { class: 'quest-needs' }, f.needs.map(n => el('li', {}, n)), f.before.map(n => el('li', { class: 'met' }, icon('check', 'sm'), ' Finished: ', n)))),
      f.giver && el('p', { class: 'dim quest-giver' }, `Given by ${f.giver}${f.giverPlace ? `, ${f.giverPlace}` : ''}`),
    ] : el('p', { class: 'dim' }, d.more ? 'Reading rewards and requirements from the game files…' : 'Rewards and requirements couldn’t be read from the game files.'),
  ];
}
