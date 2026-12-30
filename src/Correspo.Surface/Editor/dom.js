// Positions, paragraphs and selections. A paragraph is the smallest block that holds text, as Outlook's user sees it.
import { chosen } from './tables.js';
export const editor = document.getElementById('editor');

const names = 'ADDRESS,ARTICLE,ASIDE,BLOCKQUOTE,CAPTION,CENTER,COL,COLGROUP,DD,DIV,DL,DT,FIGURE,FOOTER,FORM,H1,H2,H3,H4,H5,H6,HEADER,HR,LI,MAIN,NAV,OL,P,PRE,SECTION,TABLE,TBODY,TD,TFOOT,TH,THEAD,TR,UL';
const blocks = new Set(names.split(','));
const textual = new Set('ADDRESS,CENTER,DD,DIV,DT,H1,H2,H3,H4,H5,H6,LI,P,PRE'.split(','));
const structural = new Set('COL,COLGROUP,DL,OL,TABLE,TBODY,TFOOT,THEAD,TR,UL,HR'.split(','));
const media = 'img,hr,table,ul,ol,input,video,object';

export const isBlock = n => n?.nodeType === 1 && blocks.has(n.tagName);
export const isList = n => n?.nodeType === 1 && (n.tagName === 'UL' || n.tagName === 'OL');
export const isCell = n => n?.nodeType === 1 && (n.tagName === 'TD' || n.tagName === 'TH');
export const holdsBlocks = n => n.nodeType === 1 && n.querySelector(names) !== null;
export const isBlank = n => !n.textContent.trim() && !(n.nodeType === 1 && (n.matches(media) || n.querySelector(media)));
export const make = (tag, style = '') => { const e = document.createElement(tag); if (style) e.style.cssText = style; return e; };
export const rtl = n => getComputedStyle(n).direction === 'rtl';
export const spacer = n => n?.nodeType === 8 || (n?.nodeType === 3 && !/[^ \t\r\n\f]/.test(n.data));

/** Puts a list under this place while it fits there, otherwise on the side with more room, where the rest can be scrolled to. */
export function hang(box, spot) {
  box.style.maxHeight = '';
  const size = box.getBoundingClientRect(), below = innerHeight - spot.bottom - 12, over = spot.top - 12, up = size.height > below && over > below, high = Math.min(size.height, up ? over : below);
  box.style.maxHeight = high + 'px';
  box.style.left = Math.max(8, Math.min(spot.left, innerWidth - size.width - 8)) + scrollX + 'px';
  box.style.top = (up ? spot.top - high - 4 : spot.bottom + 4) + scrollY + 'px';
}

/** A blank block has no height without a line break. */
export function fill(block) {
  if (!block.textContent && !block.querySelector(media + ',br')) block.append(make('br'));
  return block;
}

/** The nearest ancestor that satisfies the test, never looking outside the table cell the node is in. */
export function within(node, test) {
  for (let n = node; n && n !== editor; n = n.parentNode) {
    if (test(n)) return n;
    if (isCell(n)) return null;
  }
  return null;
}
export const itemOf = node => within(node, n => n.tagName === 'LI' && isList(n.parentNode));
export const cellOf = node => { for (let n = node; n && n !== editor; n = n.parentNode) if (isCell(n)) return n; return null; };

const isParagraph = n => textual.has(n.tagName) && ![...n.children].some(c => !(n.tagName === 'LI' && isList(c)) && (isBlock(c) || holdsBlocks(c)));

/** The paragraph around a node. Loose text directly inside a cell or a quote has none until wrap gives it one. */
export function paragraphOf(node, wrap = false) {
  let block = node;
  while (block !== editor && !isBlock(block)) block = block.parentNode;
  if (block !== editor && isParagraph(block)) return block;
  if (!wrap || structural.has(block.tagName)) return null;
  const line = make('div');
  if (node === block) {
    if (!isBlank(block) || holdsBlocks(block)) return null;
    block.replaceChildren(line);
    return fill(line);
  }
  let at = node;
  while (at.parentNode !== block) at = at.parentNode;
  const loose = n => n && !isBlock(n) && n.tagName !== 'BR' && !holdsBlocks(n);
  let first = at, last = at;
  while (loose(first.previousSibling)) first = first.previousSibling;
  if (at.tagName !== 'BR') while (loose(last.nextSibling)) last = last.nextSibling;
  if (last.tagName !== 'BR' && last.nextSibling?.tagName === 'BR') last = last.nextSibling;
  first.before(line);
  for (let n = first; n;) { const next = n === last ? null : n.nextSibling; line.append(n); n = next; }
  return fill(line);
}

/** The deepest node at a boundary point. */
export function leafAt(node, offset) {
  if (node.nodeType !== 1 || !node.childNodes.length) return node;
  let back = offset >= node.childNodes.length;
  let n = node.childNodes[back ? node.childNodes.length - 1 : offset];
  if (!back && offset > 0 && isBlock(n) && !isBlock(n.previousSibling)) { n = n.previousSibling; back = true; }
  while (n.nodeType === 1 && n.childNodes.length) n = back ? n.lastChild : n.firstChild;
  return n;
}

export function range() {
  const s = getSelection();
  if (s.rangeCount && editor.contains(s.getRangeAt(0).commonAncestorContainer)) return s.getRangeAt(0);
  caretStart(editor);
  return getSelection().getRangeAt(0);
}
export const caretLeaf = () => { const r = range(); return leafAt(r.startContainer, r.startOffset); };

/** The node after a whole subtree. */
function past(n) {
  while (n !== editor && !n.nextSibling) n = n.parentNode;
  return n === editor ? null : n.nextSibling;
}
/** Every visible leaf the selection touches. A selection that ends just before a paragraph doesn't include it.
 *  It walks from one end to the other, because comparing positions counts siblings and a long quote has thousands. */
export function selectedLeaves(r = null) {
  const block = r ? null : chosen(); // the browser counts everything between the first and the last cell, which is more than the cells that are marked
  if (block) return block.cells.flatMap(c => { const own = document.createRange(); own.selectNodeContents(c); return selectedLeaves(own); });
  r ??= range();
  const { startContainer: from, startOffset: skip, endContainer: to, endOffset: upTo } = r;
  if (r.collapsed) return [leafAt(from, skip)];
  const text = n => n.nodeType === 3, found = [], mixed = new Map();
  const loose = n => { const p = n.parentNode; if (!mixed.has(p)) mixed.set(p, [...p.children].some(isBlock)); return mixed.get(p); };
  const stop = text(to) ? (upTo ? past(to) : to) : to.childNodes[upTo] ?? past(to);
  let n = text(from) ? (skip < from.length ? from : past(from)) : from.childNodes[skip] ?? (from.firstChild ? past(from) : from);
  for (; n && n !== stop; n = n.firstChild ?? past(n)) {
    if (text(n) ? !(spacer(n) && loose(n)) : !n.firstChild && ['BR', 'IMG', 'TD', 'TH', 'DIV', 'P', 'LI'].includes(n.tagName)) found.push(n);
  }
  return found.length ? found : [leafAt(from, skip)];
}
export const selectedParagraphs = wrap => [...new Set(selectedLeaves().map(n => paragraphOf(n, wrap)).filter(Boolean))];

const last = n => n.nodeType === 3 ? n.length : n.childNodes.length;
export function caret(node, offset) { getSelection().collapse(node, Math.min(offset, last(node))); }
export function caretStart(block) {
  let n = block;
  while (n.nodeType === 1 && n.firstChild && !(n.firstChild.nodeType === 1 && ['BR', 'IMG', 'HR'].includes(n.firstChild.tagName))) {
    let next = n.firstChild;
    while (spacer(next) && next.nextSibling) next = next.nextSibling;
    n = next;
  }
  if (n.nodeType === 1 && ['BR', 'IMG', 'HR'].includes(n.tagName)) caret(n.parentNode, [...n.parentNode.childNodes].indexOf(n));
  else caret(n, 0);
}
/** The end of a block's own text, before any list nested in it. */
export function caretEnd(block) {
  let n = block;
  for (;;) {
    let next = n.nodeType === 1 ? n.lastChild : null;
    while (next && (spacer(next) || (n === block && isList(next))) && next.previousSibling) next = next.previousSibling;
    if (!next) return caret(n, last(n));
    if (next.nodeType === 1 && ['BR', 'IMG', 'HR'].includes(next.tagName)) {
      return caret(n, [...n.childNodes].indexOf(next) + (next.tagName === 'BR' ? 0 : 1));
    }
    n = next;
  }
}

// A position is remembered through the nodes beside it, so it survives those nodes moving to another parent.
const pin = (node, offset) => node.nodeType === 3 ? { node, offset }
  : node.childNodes[offset] ? { before: node.childNodes[offset], node, offset }
  : node.lastChild ? { after: node.lastChild, node, offset } : { node, offset };
const point = p => {
  const beside = p.before ?? p.after;
  if (beside && editor.contains(beside)) return [beside.parentNode, [...beside.parentNode.childNodes].indexOf(beside) + (p.after ? 1 : 0)];
  return editor.contains(p.node) ? [p.node, Math.min(p.offset, last(p.node))] : null;
};
export function selectionPins() {
  const s = getSelection();
  if (!s.rangeCount || !editor.contains(s.anchorNode) || !editor.contains(s.focusNode)) return null;
  return { anchor: pin(s.anchorNode, s.anchorOffset), focus: pin(s.focusNode, s.focusOffset) };
}
export function restore(pins) {
  const a = pins && point(pins.anchor), f = pins && point(pins.focus);
  if (a && f) getSelection().setBaseAndExtent(...a, ...f);
}
export function keepSelection(work) {
  const pins = selectionPins(), result = work();
  restore(pins);
  return result;
}

/** Nothing but blank space between the start of the block and the caret. */
export function atStart(block) {
  const r = range();
  if (!r.collapsed || !block.contains(r.startContainer)) return false;
  const before = document.createRange();
  before.setStart(block, 0);
  before.setEnd(r.startContainer, r.startOffset);
  return !before.toString() && !before.cloneContents().querySelector(media + ',br');
}
export function textBefore(block) {
  const r = range(), before = document.createRange();
  before.setStart(block, 0);
  before.setEnd(r.startContainer, r.startOffset);
  return before.toString();
}

const strong = /[\p{L}]/u, rightward = /[\u0590-\u08FF\uFB1D-\uFDFF\uFE70-\uFEFF\u{10800}-\u{10FFF}\u{1E800}-\u{1EFFF}]/u;
/** 'rtl', 'ltr', or null while the text has only digits, spaces and punctuation. */
export function firstStrong(text) {
  const found = strong.exec(text);
  return found ? (rightward.test(found[0]) ? 'rtl' : 'ltr') : null;
}
