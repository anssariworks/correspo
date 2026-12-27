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

function newList(tag, level) {
  const list = make(tag, 'margin-top: 0px; margin-bottom: 0px;');
  if (tag === 'OL' && numbers[level - 1]) list.type = numbers[level - 1];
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
  if (previous) { previous.append(...list.childNodes); list.remove(); list = previous; }
  const next = beside(list, 'nextSibling');
  const carries = () => next.tagName === 'OL' && next.start > list.start && next.start <= list.start + items(list).length;
  if (next && (!next.hasAttribute('start') || carries())) { list.append(...next.childNodes); next.remove(); }
  return list;
}

function retag(list, tag) {
  if (list.tagName === tag) return list;
  const other = newList(tag, depth(list));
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

// The attribute says the same to programs that don't read the style. Every one of these shows alike wherever the message is opened.
const kinds = { disc: 'disc', circle: 'circle', square: 'square', decimal: '1', 'lower-alpha': 'a', 'upper-alpha': 'A', 'lower-roman': 'i', 'upper-roman': 'I' };
/** Gives the lists these paragraphs are in another bullet or another kind of number. */
export function mark(paragraphs, style) {
  for (const list of new Set(paragraphs.map(p => itemOf(p)?.parentNode).filter(Boolean))) {
    list.style.listStyleType = style;
    if (kinds[style]) list.setAttribute('type', kinds[style]); else list.removeAttribute('type');
  }
}

/** Starts a list from typed text such as "1. ". */
export function start(paragraph, tag, arabic) {
  const li = enlist(paragraph, tag), list = join(li.parentNode);
  settle(list);
  if (arabic && items(list).length === 1) list.style.listStyleType = 'arabic-indic';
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
    inner = newList(list.tagName, depth(list) + 1);
    if (previous?.tagName === 'LI') previous.append(inner); else li.before(inner);
  }
  // Only this item moves in. Items under it keep their level, as they do in Word.
  const under = li.lastElementChild;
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
