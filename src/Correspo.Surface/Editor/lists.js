// Lists the way Outlook's writer expects them. The markup is plain nested ul/ol, so numbering survives in the recipient's program.
import { caretStart, fill, isBlock, isList, itemOf, make, rtl, spacer, within } from './dom.js';

const deepest = 5, gutter = '40px', half = 36;
const numbers = [null, 'a', 'i', null, 'a'];

const items = list => [...list.children].filter(n => n.tagName === 'LI');
function depth(list) {
  let n = 0;
  for (let l = list; l; l = within(l.parentNode, isList)) n++;
  return n;
}

/** @param around The list it stands in. Its brackets around the numbers go on inside. */
function newList(tag, level, around = null) {
  const list = make(tag, 'margin-top: 0px; margin-bottom: 0px;');
  if (tag === 'OL' && numbers[level - 1]) list.type = numbers[level - 1];
  const form = tag === 'OL' && around && brackets(around);
  if (form) { list.type = numbers[level - 1] ?? '1'; list.style.listStyleType = JSON.stringify(form[1] + list.type + form[2]); }
  return list;
}

/** Puts the direction on the list when its items agree, so the markers sit in the list's own margin. An item that differs gets one of its own. */
export function settle(list) {
  if (!list?.isConnected) return;
  const all = items(list), wanted = new Set(all.map(i => i.dir || (rtl(list) ? 'rtl' : 'ltr')));
  if (wanted.size === 1) {
    const [dir] = wanted;
    if (dir !== (rtl(list) ? 'rtl' : 'ltr')) list.dir = dir;
    for (const i of all) {
      if (!i.dir) continue;
      i.removeAttribute('dir');
      if (['left', 'right'].includes(i.style.textAlign)) i.style.textAlign = '';
      i.style.marginLeft = i.style.marginRight = '';
      bare(i);
    }
    return;
  }
  const base = rtl(list);
  for (const i of all) {
    if (!i.dir) continue;
    const other = rtl(i) !== base;
    i.style.marginLeft = other ? (base ? gutter : '-' + gutter) : '';
    i.style.marginRight = other ? (base ? '-' + gutter : gutter) : '';
    bare(i);
  }
}
export const bare = e => { if (!e.getAttribute('style')) e.removeAttribute('style'); };

/** Turns a paragraph into a list item in place and returns the item. */
function enlist(paragraph, tag, right = rtl(paragraph)) {
  const li = make('li'), list = newList(tag, 1);
  if (paragraph.tagName === 'P' || paragraph.tagName === 'DIV') {
    const dir = paragraph.dir || (right ? 'rtl' : '');
    paragraph.before(list);
    li.append(...paragraph.childNodes);
    li.style.cssText = paragraph.style.cssText;
    for (const side of ['margin', 'margin-left', 'margin-right', 'text-indent']) li.style.removeProperty(side);
    if (dir) li.dir = dir;
    if (paragraph.align) li.align = paragraph.align;
    bare(li);
    paragraph.remove();
  } else {
    paragraph.before(list); // a heading keeps its own element
    li.append(paragraph);
  }
  list.append(li);
  return li;
}

function beside(list, side) {
  let n = list[side];
  while (spacer(n)) n = n[side];
  return isList(n) && n.tagName === list.tagName ? n : null;
}
/** Neighbouring lists of one kind are one list, so numbering carries on. The caller settles the result. */
function join(list) {
  const previous = beside(list, 'previousSibling');
  items(list).forEach(unsign);
  if (previous) { previous.append(...list.childNodes); list.remove(); list = previous; }
  const next = beside(list, 'nextSibling');
  const carries = () => next.tagName === 'OL' && next.start > list.start && next.start <= list.start + items(list).length;
  if (next && (!next.hasAttribute('start') || carries())) { items(next).forEach(unsign); list.append(...next.childNodes); next.remove(); }
  return list;
}

function retag(list, tag) {
  if (list.tagName === tag) return list;
  const other = newList(tag, depth(list));
  items(list).forEach(unsign);
  other.style.cssText = list.style.cssText;
  other.style.listStyleType = '';
  if (list.dir) other.dir = list.dir;
  other.append(...list.childNodes);
  list.replaceWith(other);
  return other;
}

export const isListed = (node, tag) => itemOf(node)?.parentNode.tagName === tag;

export function toggle(paragraphs, tag) {
  if (paragraphs.length && paragraphs.every(p => isListed(p, tag))) { for (const p of paragraphs.toReversed()) release(itemOf(p)); return; } // from the end, so nothing is moved twice
  const made = [], right = paragraphs.map(rtl);
  paragraphs.forEach((p, i) => {
    const li = itemOf(p);
    if (li) retag(li.parentNode, tag);
    else made.push(enlist(p, tag, right[i]));
  });
  const lists = new Set();
  for (const li of made) if (!lists.has(li.parentNode)) lists.add(join(li.parentNode));
  for (const list of lists) settle(list);
}

/* ---------- Kinds of bullets and numbers ---------- */

// The attribute says the same to programs that don't read the style. Every one of these shows alike wherever the message is opened.
const kinds = { disc: 'disc', circle: 'circle', square: 'square', decimal: '1', 'lower-alpha': 'a', 'upper-alpha': 'A', 'lower-roman': 'i', 'upper-roman': 'I' };
// These have no name in HTML. They are written out as text, the way the new Outlook writes them, and a program that doesn't read that shows the plain kind from the attribute.
const signs = { dash: '– ', arrow: '→ ', tick: '✓ ' };
const quoted = value => /^"(.*)"$/.exec(value ?? '')?.[1] ?? null;
/** What stands around the numbers of a list, or null for numbers with a full stop. */
const brackets = list => /^(\(?)[^()]+(\) )$/.exec(quoted(list.style.listStyleType) ?? '');
const unsign = li => { li.style.listStyleType = ''; li.removeAttribute('value'); bare(li); };

const letters = (n, first) => { let text = ''; for (; n > 0; n = Math.floor((n - 1) / 26)) text = String.fromCharCode(first + (n - 1) % 26) + text; return text; };
function roman(n) {
  let text = '';
  for (const [value, sign] of [[1000, 'm'], [900, 'cm'], [500, 'd'], [400, 'cd'], [100, 'c'], [90, 'xc'], [50, 'l'], [40, 'xl'], [10, 'x'], [9, 'ix'], [5, 'v'], [4, 'iv'], [1, 'i']]) for (; n >= value; n -= value) text += sign;
  return text;
}
const written = { 1: String, a: n => letters(n, 97), A: n => letters(n, 65), i: roman, I: n => roman(n).toUpperCase() };

/** The name of a list's bullet or number: disc, dash, decimal, or with its brackets decimal) and (decimal). */
export function styleOf(list) {
  const own = quoted(list.style.listStyleType), form = own && brackets(list);
  if (form) return form[1] + Object.keys(kinds).find(k => kinds[k] === (list.getAttribute('type') || '1')) + ')';
  return own && Object.keys(signs).find(k => signs[k] === own) || getComputedStyle(list).listStyleType;
}
function dressUp(list, style) {
  const [, open, kind, shut] = /^(\(?)([\w-]+)(\)?)$/.exec(style) ?? [null, '', style, ''];
  items(list).forEach(li => { li.style.listStyleType = ''; bare(li); });
  list.style.listStyleType = signs[kind] ? JSON.stringify(signs[kind]) : shut ? JSON.stringify(open + kinds[kind] + ') ') : kind;
  if (signs[kind]) list.setAttribute('type', 'disc'); else if (kinds[kind]) list.setAttribute('type', kinds[kind]); else list.removeAttribute('type');
}
/** Gives the lists these paragraphs are in another bullet or another kind of number. */
export function mark(paragraphs, style) {
  for (const list of new Set(paragraphs.map(p => itemOf(p)?.parentNode).filter(Boolean))) dressUp(list, style);
}
/** Writes numbers with brackets on their items again. Nothing else counts them, so this follows every change to a list. */
export function count(editor) {
  // Enter in an item that was given a number of its own makes a second one with the same number.
  for (const li of editor.querySelectorAll('li[value] + li[value]')) if (li.value === li.previousElementSibling.value) li.removeAttribute('value');
  for (const list of editor.querySelectorAll('ol[style*="list-style-type: \\"" i]')) {
    const form = brackets(list), write = written[list.getAttribute('type') || '1'];
    if (!form || !write) continue;
    let n = list.start;
    for (const li of items(list)) {
      if (li.hasAttribute('value')) n = li.value;
      const text = JSON.stringify(form[1] + write(n++) + form[2]);
      if (li.style.listStyleType !== text) li.style.listStyleType = text;
    }
  }
}

/* ---------- Where the numbers begin ---------- */

function numberOf(li) {
  let n = li.parentNode.start;
  for (const other of items(li.parentNode)) { if (other.hasAttribute('value')) n = other.value; if (other === li) return n; n++; }
  return n;
}
/** The numbered list above that this one could go on from. */
function above(list) {
  for (let n = list.previousSibling; n; n = n.previousSibling) if (n.nodeType === 1 && n.tagName === 'OL') return n;
  return null;
}
const next = list => numberOf(items(list).at(-1)) + 1;
/** For the menus: the number of the item, and whether there is a list above to go on from. */
export const about = li => li?.parentNode.tagName === 'OL' ? { number: numberOf(li), listAbove: !!above(li.parentNode) } : { number: 0, listAbove: false };

/** The item and everything after it, as a list of its own. */
function split(li) {
  const list = li.parentNode;
  if (items(list)[0] === li) return list;
  const after = list.cloneNode(false), rest = [];
  for (let n = li; n; n = n.nextSibling) rest.push(n);
  after.append(...rest);
  list.after(after);
  return after;
}
/** From this item on the numbers begin again. The list keeps its look, and stays apart from the one above because it says where it starts. */
export function restart(li, from = 1) {
  li.removeAttribute('value');
  const list = split(li);
  if (list.tagName === 'OL') list.start = from; else list.removeAttribute('start');
  return list;
}
/** From this item on it is another list, with an empty line before it. */
export function separate(li, line) {
  const list = restart(li);
  if (!isList(list.parentNode) && list.parentNode.tagName !== 'LI' && beside(list, 'previousSibling')) list.before(line);
}
/** Goes on from the list above, with its look. Two lists with nothing between them become one. */
export function carryOn(li) {
  const list = li.parentNode, before = list.tagName === 'OL' && above(list);
  if (!before) return;
  if (beside(list, 'previousSibling') === before) { list.removeAttribute('start'); settle(join(list)); return; }
  dressUp(list, styleOf(before));
  list.start = next(before);
}
export function setNumber(li, n) {
  const list = li.parentNode;
  if (list.tagName !== 'OL' || !(n >= 1 && n <= 32767)) return;
  li.removeAttribute('value');
  if (items(list)[0] === li) list.start = n; else if (numberOf(li) !== n) li.value = n;
}

/** Whether this number is the next one of the list above. */
export const follows = (paragraph, number) => { const list = above(paragraph); return !!list && next(list) === number; };
/** Starts a list from typed text such as "1. ", "a) " or "- ". A higher number goes on from the list above. */
export function start(paragraph, tag, style, from = 1) {
  const before = from > 1 ? above(paragraph) : null, li = enlist(paragraph, tag), alone = li.parentNode, list = join(alone);
  settle(list);
  if (list === alone && items(list).length === 1) {
    if (before) { dressUp(list, styleOf(before)); list.start = from; }
    else if (style && style !== 'disc' && style !== 'decimal') dressUp(list, style);
  }
  fill(li);
  caretStart(li);
}

export function indent(li) {
  const list = li.parentNode;
  if (depth(list) >= deepest) return false;
  const previous = li.previousElementSibling;
  let inner = previous?.tagName === 'LI' ? previous.lastElementChild : previous;
  if (previous?.tagName === 'LI' && isList(inner)) for (let n = inner.nextSibling; n; n = n.nextSibling) if (!spacer(n)) inner = null;
  if (!isList(inner) || inner.tagName !== list.tagName) {
    inner = newList(list.tagName, depth(list) + 1, list);
    if (previous?.tagName === 'LI') previous.append(inner); else li.before(inner);
  }
  // Only this item moves in. Items under it keep their level, as they do in Word.
  const under = li.lastElementChild;
  unsign(li);
  inner.append(li);
  if (isList(under)) { inner.append(...under.childNodes); under.remove(); }
  fill(li);
  settle(inner);
  return true;
}

/** Everything after the item in its list, as a list of its own. */
function tail(li) {
  const list = li.parentNode, rest = [];
  for (let n = li.nextSibling; n; n = n.nextSibling) rest.push(n);
  if (!rest.some(n => n.nodeType === 1)) return null;
  const after = list.cloneNode(false);
  after.removeAttribute('start');
  after.append(...rest);
  return after;
}
const drop = list => { if (!list.children.length) list.remove(); };

/** One level out. A top-level item becomes an ordinary paragraph. */
export function outdent(li) {
  const list = li.parentNode, outer = list.parentNode;
  const rest = tail(li);
  unsign(li);
  if (outer.tagName === 'LI' && isList(outer.parentNode)) {
    const trailing = [];
    for (let n = list.nextSibling; n; n = n.nextSibling) trailing.push(n);
    if (rest) li.append(rest);
    li.append(...trailing);
    outer.after(li);
    drop(list);
    fill(outer);
    settle(li.parentNode);
    return li;
  }
  if (isList(outer)) {
    list.after(li);
    if (rest) li.after(rest);
    drop(list);
    settle(outer);
    return li;
  }
  // The numbers below carry on from the ones above.
  if (rest?.tagName === 'OL') { const from = list.start + items(list).indexOf(li); if (from !== 1) rest.start = from; }
  const made = paragraphs(li);
  list.after(...made);
  if (rest) made.at(-1).after(rest);
  li.remove();
  drop(list);
  return made[0];
}

/** An item's content as ordinary blocks. */
function paragraphs(li) {
  const right = rtl(li), made = [];
  let line = null;
  for (const n of [...li.childNodes]) {
    if (isBlock(n)) { line = null; if (right && !n.dir) n.dir = 'rtl'; made.push(n); continue; }
    if (!line) {
      if (spacer(n) && li.children.length && [...li.children].some(isBlock)) continue;
      line = make('div', li.style.cssText);
      line.style.marginLeft = line.style.marginRight = '';
      if (right) { line.dir = 'rtl'; if (!line.style.textAlign) line.style.textAlign = 'right'; }
      bare(line);
      made.push(line);
    }
    line.append(n);
  }
  if (!made.length || isList(made[0])) made.unshift(make('div', li.style.cssText));
  for (const block of made) if (!isList(block)) fill(block);
  return made;
}

/** Out of every level at once. */
export function release(li) {
  for (let n = li; n?.isConnected && n.tagName === 'LI' && isList(n.parentNode);) n = outdent(n);
}

/** Moves whole selections, keeping their shape: an item already carried along by its parent isn't moved again. */
export function shift(paragraphs, inward) {
  const chosen = [...new Set(paragraphs.map(p => itemOf(p) ?? p))];
  for (const p of chosen) {
    if (p.tagName !== 'LI' || !isList(p.parentNode)) { margin(p, inward); continue; }
    if (inward) indent(p);
    else if (!chosen.some(other => other !== p && other.contains(p))) outdent(p);
  }
}
function margin(p, inward) {
  const side = rtl(p) ? 'marginRight' : 'marginLeft';
  const next = Math.max(0, Math.round((parseFloat(getComputedStyle(p)[side]) * 0.75 + (inward ? half : -half)) * 10) / 10);
  p.style[side] = next ? next + 'pt' : '';
  bare(p);
}

export function direct(paragraph, dir) {
  const li = itemOf(paragraph), keep = ['center', 'justify'];
  for (const e of new Set([li ?? paragraph, paragraph])) {
    e.dir = dir;
    if (keep.includes(getComputedStyle(e).textAlign)) continue;
    e.removeAttribute('align');
    e.style.textAlign = dir === 'rtl' ? 'right' : 'left';
  }
  if (li) settle(li.parentNode);
}
