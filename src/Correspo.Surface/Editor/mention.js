// An @ and the beginning of a name shows the people it could be, under the caret. Choosing one writes the name as a link to the address, and the host adds the person to the message.
import { editor, make } from './dom.js';
import { insert } from './insert.js';

const box = document.getElementById('people'), pause = 90;
let host = null, on = false, ticket = 0, timer = 0;
let at = null;      // { node, from, query }: the @ and what follows it
let people = [], chosen = 0, picked = '';   // who is highlighted because the writer went there
let passed = null;  // an @ the writer said no to: its text and place

export function start(given) { host = given; }
export function reset(wanted) { on = wanted; passed = null; close(); }
export const isOpen = () => !box.hidden;

export function close() { clearTimeout(timer); ticket++; at = null; people = []; picked = ''; box.hidden = true; box.replaceChildren(); }

/** The @ the caret stands behind, or null. */
function place() {
  const s = getSelection(), node = s.anchorNode, end = s.anchorOffset;
  if (!s.isCollapsed || node?.nodeType !== 3 || !editor.contains(node)) return null;
  const begin = Math.max(0, end - 48), before = node.data.slice(begin, end), sign = before.lastIndexOf('@');
  if (sign < 0 || sign > 0 && !/[\s(]/.test(before[sign - 1]) || !/^@(?:[\p{L}\p{M}\p{N}'’.-]+(?:[ \u00a0][\p{L}\p{M}\p{N}'’.-]*){0,2})?$/u.test(before.slice(sign))) return null;
  if (sign === 0 && begin > 0 || node.parentElement.closest('a[href], [data-signature], [contenteditable="false"]')) return null;
  return { node, from: begin + sign, end, query: before.slice(sign + 1).replaceAll('\u00a0', ' ') };
}

/** Called after each change that typing made. */
export function typed() {
  if (!on) return;
  const now = place();
  if (!now || passed && passed.node === now.node && passed.from === now.from) { if (at) close(); return; }
  passed = null;
  at = now; clearTimeout(timer); ticket++;
  // The answer takes a moment. Until then only those stay who fit what stands there now, or a quick Enter would take somebody else.
  if (!box.hidden) { const left = people.filter(p => fits(p, now.query)); if (!left.length) { people = []; box.hidden = true; } else if (left.length < people.length) list(left); }
  timer = setTimeout(() => host.post({ type: 'people', ticket, text: at.query.trim() }), now.query ? pause : 0);
}
const plain = text => text.normalize('NFD').replace(/\p{M}/gu, '').toLowerCase();
/** Whether every word begins a part of the name or the address. */
function fits(person, query) {
  const parts = plain((person.name ?? '') + ' ' + person.address).split(/[^\p{L}\p{N}]+/u);
  return plain(query).split(/[^\p{L}\p{N}]+/u).every(word => parts.some(part => part.startsWith(word)));
}
/** The caret went somewhere else, or the text changed in another way. */
export function check() {
  if (!at) return;
  const now = place();
  if (!now || now.node !== at.node || now.from !== at.from) close();
}

export function show(id, found) {
  if (id !== ticket || !at) return;
  people = found ?? [];
  // Nobody of that name: it is only text. A longer text can't match again either.
  if (!people.length) { box.hidden = true; if (/\s/.test(at.query)) { passed = at; close(); } return; }
  list(people);
}
function list(now) {
  people = now; chosen = Math.max(0, people.findIndex(p => p.address === picked));
  box.replaceChildren(...people.map((person, i) => {
    const row = make('div'), name = make('b'), address = make('span');
    row.setAttribute('role', 'option'); name.textContent = person.name || person.address; name.dir = 'auto'; address.textContent = person.name ? person.address : '';
    row.append(name, address);
    row.addEventListener('pointermove', () => { if (chosen !== i) go(i); });
    row.addEventListener('pointerdown', e => { e.preventDefault(); e.stopPropagation(); chosen = i; take(); });
    return row;
  }));
  box.hidden = false;
  paint();
  const mark = document.createRange();
  mark.setStart(at.node, at.from); mark.setEnd(at.node, at.from + 1);
  box.style.maxHeight = '';
  const spot = mark.getBoundingClientRect(), size = box.getBoundingClientRect(), below = innerHeight - spot.bottom - 12, over = spot.top - 12;
  // Under the name while it fits, otherwise on the side with more room, where the rest can be scrolled to.
  const up = size.height > below && over > below, high = Math.min(size.height, up ? over : below);
  box.style.maxHeight = high + 'px';
  box.style.left = Math.max(8, Math.min(spot.left, innerWidth - size.width - 8)) + scrollX + 'px';
  box.style.top = (up ? spot.top - high - 4 : spot.bottom + 4) + scrollY + 'px';
  host.opened();
}
function go(i) { chosen = i; picked = people[i].address; paint(); }
function paint() { [...box.children].forEach((row, i) => { row.classList.toggle('on', i === chosen); row.setAttribute('aria-selected', i === chosen); }); box.children[chosen]?.scrollIntoView({ block: 'nearest' }); }

function take() {
  const person = people[chosen], { node, from } = at, end = getSelection().anchorOffset;
  close();
  host.change(() => {
    getSelection().setBaseAndExtent(node, from, node, end);
    const link = make('a'), text = document.createDocumentFragment();
    link.setAttribute('href', 'mailto:' + person.address); link.style.textDecoration = 'none';
    link.textContent = '@' + (person.name || person.address);
    text.append(link, document.createTextNode('\u00a0'));
    insert(text);
  });
  host.post({ type: 'mentioned', name: person.name, href: person.address });
}

document.addEventListener('keydown', e => {
  if (box.hidden || e.isComposing || e.ctrlKey || e.altKey || e.metaKey) return;
  const act = { ArrowDown: () => go((chosen + 1) % people.length), ArrowUp: () => go((chosen + people.length - 1) % people.length), Enter: take, Tab: e.shiftKey ? null : take, Escape: () => { passed = at; close(); } }[e.key];
  if (act) { e.preventDefault(); e.stopImmediatePropagation(); act(); }
}, true);
editor.addEventListener('blur', close);
addEventListener('blur', close);
addEventListener('resize', close);
document.addEventListener('pointerdown', e => { if (!box.contains(e.target)) close(); }, true);
