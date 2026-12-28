// Case, headings, quotes and the space between lines. All of it is written into the message itself, in the few forms that Outlook's own reader understands.
import { caretLeaf, caretStart, editor, isBlank, isBlock, isList, itemOf, make, paragraphOf, range, rtl, selectedLeaves, selectedParagraphs, spacer } from './dom.js';
import { bare } from './lists.js';

/* ---------- Case ---------- */

const letter = /\p{L}/u, inWord = /[\p{L}\p{M}\p{N}'’]/u, ending = /[.!?؟…]/, closing = /["'”’)\]»]/;

function wordAt() {
  const { startContainer: node, startOffset: at } = range();
  if (node.nodeType !== 3) return null;
  for (const m of node.data.matchAll(/[\p{L}\p{M}\p{N}'’_-]+/gu)) if (m.index <= at && m.index + m[0].length >= at) return { node, from: m.index, to: m.index + m[0].length };
  return null;
}
/** The one word that is selected, with or without the space beside it. A double click takes the space after the word along. */
function chosenWord() {
  const parts = reach().filter(p => p.node.data.slice(p.from, p.to).trim());
  if (parts.length !== 1) return null;
  const { node, from, to } = parts[0], text = node.data.slice(from, to), first = from + text.length - text.trimStart().length, last = to - (text.length - text.trimEnd().length);
  for (const m of node.data.matchAll(/[\p{L}\p{M}\p{N}'’_-]+/gu)) if (m.index <= first && m.index + m[0].length >= last) return { node, from: m.index, to: m.index + m[0].length };
  return null;
}
/** The word at the caret, or the selection when it is one word. */
export function oneWord() {
  const word = range().collapsed ? wordAt() : chosenWord();
  if (!word) return null;
  const text = word.node.data.slice(word.from, word.to), at = /^['’_-]*/.exec(text)[0].length, own = text.slice(at).replace(/['’_-]+$/, '');
  return own ? { node: word.node, from: word.from + at, to: word.from + at + own.length, text: own } : null;
}
/** Selects the word the caret is in. False when it is in none. */
export function selectWord() {
  const word = wordAt();
  if (word) getSelection().setBaseAndExtent(word.node, word.from, word.node, word.to);
  return !!word;
}
/** The selected pieces of text, or the word at the caret. */
function reach() {
  const r = range();
  if (r.collapsed) return [wordAt()].filter(Boolean);
  return selectedLeaves().filter(n => n.nodeType === 3)
    .map(node => ({ node, from: node === r.startContainer ? r.startOffset : 0, to: node === r.endContainer ? r.endOffset : node.length })).filter(p => p.to > p.from);
}

export function changeCase(kind) {
  const parts = reach(), at = range().collapsed ? range().startOffset : -1;
  if (!parts.length) return;
  if (kind === 'next') { // capitals, small letters, first letters, and round again
    const all = parts.map(p => p.node.data.slice(p.from, p.to)).join('');
    kind = all === all.toLocaleLowerCase() ? 'capitalize' : all === all.toLocaleUpperCase() ? 'lower' : 'upper';
  }
  const up = c => c.toLocaleUpperCase(), down = c => c.toLocaleLowerCase();
  let block = null, word = false, start = true, ended = false, length = 0;
  const pass = c => { // follows the text, so the first letter of a word or a sentence is known as such even where the selection begins inside one
    const first = letter.test(c) ? { word: !word, sentence: start } : null;
    word = inWord.test(c);
    if (word) start = ended = false;
    else if (ending.test(c)) ended = true;
    else if (/\s/.test(c)) { start ||= ended; ended = false; }
    else if (!closing.test(c)) ended = false;
    return first;
  };
  for (const { node, from, to } of parts) {
    const now = paragraphOf(node) ?? node.parentNode;
    if (now !== block) {
      block = now; word = ended = false; start = true;
      const before = document.createRange();
      before.setStart(block, 0);
      before.setEnd(node, from);
      for (const c of before.toString()) pass(c);
    }
    let text = '';
    for (const c of node.data.slice(from, to)) {
      const first = pass(c);
      text += !first ? c : kind === 'upper' ? up(c) : kind === 'lower' ? down(c) : kind === 'toggle' ? (c === up(c) ? down(c) : up(c)) : (kind === 'capitalize' ? first.word : first.sentence) ? up(c) : down(c);
    }
    length = text.length; // some letters become two, as the German sharp s does
    if (node.data.slice(from, to) !== text) node.data = node.data.slice(0, from) + text + node.data.slice(to);
  }
  const [first, last] = [parts[0], parts.at(-1)];
  if (at >= 0) getSelection().collapse(first.node, Math.min(at, first.node.length)); else getSelection().setBaseAndExtent(first.node, first.from, last.node, last.from + length);
}

/* ---------- Headings ---------- */

const headings = { heading1: ['H1', 20, 12], heading2: ['H2', 16, 8], heading3: ['H3', 14, 8] }, colour = '#0F4761';
export const isHeading = p => /^H[1-6]$/.test(p.tagName);

function plain(p) {
  for (const e of [...p.querySelectorAll('[style], font')]) {
    if (isBlock(e) || (itemOf(e) && itemOf(e) !== itemOf(p))) continue; // an item nested under this one keeps its look
    for (const name of ['fontFamily', 'fontSize', 'color', 'lineHeight']) e.style[name] = '';
    for (const name of ['size', 'color', 'face']) if (e.tagName === 'FONT') e.removeAttribute(name);
    bare(e);
    if (['SPAN', 'FONT'].includes(e.tagName) && !e.attributes.length) e.replaceWith(...e.childNodes);
  }
}
/** Makes a paragraph a heading, or ordinary text again. Returns the block that holds the text now. */
export function restyle(p, name, settings) {
  const next = headings[name];
  plain(p);
  let block = p;
  if (p.tagName === 'LI') {
    if (next) { // the item keeps its number, and the heading stands inside it
      block = make(next[0]);
      const own = [];
      for (let n = p.firstChild; n && !isList(n); n = n.nextSibling) own.push(n);
      block.append(...own);
      p.prepend(block);
    }
  } else if (next ? p.tagName !== next[0] : isHeading(p)) {
    if (!next && p.parentNode.tagName === 'LI') { block = p.parentNode; p.replaceWith(...p.childNodes); } else {
      block = make(next?.[0] ?? 'div', p.style.cssText);
      if (p.dir) block.dir = p.dir;
      if (p.align) block.align = p.align;
      block.append(...p.childNodes);
      p.replaceWith(block);
    }
  }
  Object.assign(block.style, { fontFamily: settings.fontFamily, fontSize: (next?.[1] ?? settings.fontSize) + 'pt' });
  if (next) Object.assign(block.style, { color: colour, fontWeight: 'normal', marginTop: next[2] + 'pt', marginBottom: '4pt' });
  else for (const side of isHeading(p) || p.tagName !== 'LI' ? ['color', 'fontWeight', 'marginTop', 'marginBottom'] : []) block.style[side] = '';
  return block;
}

/* ---------- Quotes ---------- */

/** A quote made here. The email under a reply is one of another kind and is left alone. */
const quoteOf = n => { for (let e = n; e && e !== editor; e = e.parentNode) if (e.tagName === 'BLOCKQUOTE' && e.getAttribute('type') !== 'cite' && !e.className) return e; return null; };

export function quote() {
  const all = selectedParagraphs(true), held = new Set(all.map(quoteOf));
  if (all.length && !held.has(null)) { for (const q of held) q.replaceWith(...q.childNodes); return; }
  let box = null;
  for (const p of all) {
    if (quoteOf(p)) continue;
    let top = p;
    while (['LI', 'UL', 'OL'].includes(top.parentNode.tagName)) top = top.parentNode;
    let next = box?.nextSibling;
    while (spacer(next)) next = next.nextSibling;
    if (!box || next !== top) {
      const right = rtl(p);
      box = make('blockquote', right ? 'margin: 0 8pt 0 0; border-right: 3px solid #C8C8C8; padding: 0 10pt 0 0; color: #595959;' : 'margin: 0 0 0 8pt; border-left: 3px solid #C8C8C8; padding: 0 0 0 10pt; color: #595959;');
      top.before(box);
    }
    box.append(top);
  }
}
/** Enter on an empty last line of a quote leaves it, as it does in a list. */
export const endsQuote = p => { const q = quoteOf(p); return !!q && p.parentNode === q && !p.nextElementSibling; };
export function leaveQuote(p) {
  const q = quoteOf(p);
  q.after(p);
  if (isBlank(q)) q.remove();
  caretStart(p);
}

/* ---------- Space between lines ---------- */

// Outlook reads this measure in per cent only. A single line is 1.2 times the letters, so one and a half lines are 180 per cent, as the new Outlook writes them.
const single = 120, extra = { before: ['marginTop', '12pt'], after: ['marginBottom', '8pt'] };
const blocksOf = p => new Set([itemOf(p) ?? p, p]);
/** What stands before or after a paragraph, whether it was chosen here or comes with the paragraph itself, as it does with those of many web pages. */
const roomOf = (e, side) => parseFloat(getComputedStyle(e)[side]) || 0;

export function spacing(value) {
  const all = selectedParagraphs(true);
  if (extra[value]) {
    const [side, room] = extra[value], on = !all.every(p => roomOf(itemOf(p) ?? p, side) > 0);
    for (const p of all) { const e = itemOf(p) ?? p; e.style[side] = on ? room : ''; if (!on && roomOf(e, side) > 0) e.style[side] = '0px'; bare(e); }
    return;
  }
  const lines = Number(value);
  if (!(lines >= 0.5 && lines <= 10)) return;
  const height = lines === 1 ? '' : Math.round(lines * single) + '%';
  for (const p of all) for (const e of blocksOf(p)) {
    e.style.lineHeight = height;
    // The share is taken of each text's own size, so larger words in the line get their own room.
    for (const sized of e.querySelectorAll('[style*="font-size"]')) { if (itemOf(sized) === itemOf(e)) sized.style.lineHeight = height; }
    bare(e);
  }
}

export function state(node, block) {
  const height = block.style?.lineHeight ?? '', share = /^([\d.]+)%$/.exec(height), item = itemOf(node) ?? block;
  return { style: { H1: 'heading1', H2: 'heading2', H3: 'heading3' }[block.tagName] ?? 'normal', quote: !!quoteOf(node), spacing: height === '' ? 1 : share ? Math.round(share[1] / single * 100) / 100 : 0,
    spaceBefore: !isHeading(block) && item.nodeType === 1 && roomOf(item, 'marginTop') > 0, spaceAfter: !isHeading(block) && item.nodeType === 1 && roomOf(item, 'marginBottom') > 0 };
}
