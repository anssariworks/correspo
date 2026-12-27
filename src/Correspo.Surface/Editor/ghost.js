// The words the writer will probably go on with, in grey after the caret. They lie over the page, outside the draft, so they can't be saved, sent, copied or
// undone. Only when they are taken do they become text, as one step of their own.
import { caretLeaf, cellOf, editor, firstStrong, make, paragraphOf, range, rtl } from './dom.js';

const box = document.getElementById('ghost'), pause = 100, noticed = 300, longest = 400;
let host = null;     // { post, step, quote }
let on = false, ticket = 0, timer = 0, taking = false;
let asked = '';      // the line the last question was about
let shown = null;    // { line, words, at, first, taken }: what stands there now and the line before it, and what was offered at first
let quiet = false;   // something else was written, so this word is left alone

export function start(given) { host = given; }
export function reset(wanted) { shown = null; box.textContent = ''; clearTimeout(timer); ticket++; on = wanted; quiet = false; }

/** The line up to the caret, or null where nothing is suggested: beside text that goes on, in a table, a link, a signature or a quoted email. */
function place() {
  const s = getSelection();
  if (!on || !s.isCollapsed || !editor.contains(s.anchorNode) || document.activeElement !== editor || !document.hasFocus()) return null;
  const r = range(), leaf = caretLeaf(), holder = leaf.nodeType === 1 ? leaf : leaf.parentElement, p = paragraphOf(leaf);
  if (!p || p.tagName === 'PRE' || cellOf(leaf) || holder.closest('[data-signature], blockquote, a[href], [contenteditable="false"]')) return null;
  const quote = editor.querySelector(host.quote);
  if (quote && (quote.contains(p) || quote.compareDocumentPosition(p) & Node.DOCUMENT_POSITION_FOLLOWING)) return null;
  const before = document.createRange(), after = document.createRange();
  before.setStart(p, 0); before.setEnd(r.startContainer, r.startOffset); after.selectNodeContents(p); after.setStart(r.startContainer, r.startOffset);
  // A line may also end with a line break inside the paragraph.
  const own = before.cloneContents(), rest = after.cloneContents(), last = [...own.querySelectorAll('br')].at(-1), next = rest.querySelector('br'), other = document.createRange();
  if (last) { other.setStart(own, 0); other.setEndAfter(last); other.deleteContents(); }
  if (next) { other.setStartBefore(next); other.setEnd(rest, rest.childNodes.length); other.deleteContents(); }
  if (rest.textContent.trim() || rest.querySelector('img')) return null;
  const text = own.textContent.replace(/\s+/g, ' ').trimStart(), line = text.length > longest ? text.slice(text.indexOf(' ', text.length - longest) + 1) : text;
  return { line, p, holder, right: rtl(p), rect: r.getClientRects()[0] };
}

/** Puts the words where the next letter will stand, in its font. What no longer fits on the line isn't offered. */
function lay({ p, holder, right, rect }, words) {
  const style = getComputedStyle(holder), room = p.getBoundingClientRect(), edges = getComputedStyle(p);
  for (const name of ['fontFamily', 'fontSize', 'fontWeight', 'fontStyle', 'letterSpacing']) box.style[name] = style[name];
  box.dir = right ? 'rtl' : 'ltr';
  const text = make('span'), space = right ? rect.left - room.left - parseFloat(edges.paddingLeft) : room.right - parseFloat(edges.paddingRight) - rect.right;
  box.replaceChildren(text);
  for (text.textContent = words; words && text.getBoundingClientRect().width > space;) text.textContent = words = words.replace(/\s*\S+$/, '');
  if (!words) return '';
  box.style.left = (right ? rect.left - text.getBoundingClientRect().width : rect.right) + scrollX + 'px'; box.style.top = '0';
  box.style.top = rect.top - text.getBoundingClientRect().top + 'px';
  return words;
}

/** Called after each change that typing made. The next letters of the grey words only shorten them. Anything else puts them away, and a short rest brings the next question. */
export function typed(e) {
  if (!on || taking) return;
  clearTimeout(timer); ticket++;
  const letters = e.inputType === 'insertText' ? e.data ?? '' : '', now = letters ? place() : null;
  if (/\s$/.test(letters) || /^insert(Paragraph|LineBreak)$/.test(e.inputType)) quiet = false;
  if (shown) {
    const follows = now && letters.length < shown.words.length && shown.words.slice(0, letters.length).toLowerCase() === letters.replace(/\u00a0/g, ' ').toLowerCase();
    if (follows) { const words = lay(now, shown.words.slice(letters.length)); if (words) { shown = { ...shown, line: now.line, words }; return; } }
    if (letters && !follows && !/\s$/.test(letters)) quiet = true;
    hide(!follows && !!letters);
  }
  if (now && !quiet) timer = setTimeout(ask, pause);
}
function ask() {
  const now = place();
  if (!now?.rect || now.line.length < 2) return;
  asked = now.line; host.post({ type: 'suggest', ticket, text: asked });
}
export function show(id, words) {
  const now = id === ticket && !shown ? place() : null;
  if (!now?.rect || now.line !== asked) return false;
  // Words that run the other way would stand on the wrong side of the caret.
  const way = now.right ? 'rtl' : 'ltr', before = firstStrong([...now.line].reverse().join(''));
  if (firstStrong(words) !== way || before && before !== way) return false;
  words = lay(now, words);
  if (words.trim().length < 2) { box.textContent = ''; return false; }
  shown = { line: now.line, words, first: now.line, all: words, at: performance.now(), taken: 0 };
  host.post({ type: 'ghost' });
  return true;
}

/** @param passed The writer saw the words and went on with others. */
export function hide(passed = false) {
  clearTimeout(timer); ticket++;
  if (!shown) return;
  const { first, all, at, taken } = shown;
  shown = null; box.textContent = '';
  host.post({ type: 'gone', text: first, words: taken || passed && performance.now() - at >= noticed ? all : '', taken });
}
/** The caret or the text may have moved in some other way than by typing. */
export function check() { if (shown && !taking && place()?.line !== shown.line) hide(); }

function take(words) {
  taking = true;
  try { host.step(() => document.execCommand('insertText', false, words)); } finally { taking = false; }
  const rest = shown.words.slice(words.length), now = place();
  shown.taken = shown.all.length - rest.length;
  if (!rest || !now?.rect || !(shown.words = lay(now, rest))) return hide();
  shown.line = now.line;
}

document.addEventListener('keydown', e => {
  if (!shown || /^(Shift|Control|Alt|AltGraph|Meta|CapsLock)$/.test(e.key)) return;
  const plain = !e.ctrlKey && !e.shiftKey && !e.altKey && !e.metaKey, onward = e.key === (box.dir === 'rtl' ? 'ArrowLeft' : 'ArrowRight');
  const act = e.isComposing ? null : plain && (e.key === 'Tab' || onward) ? () => take(shown.words) : e.ctrlKey && !e.shiftKey && !e.altKey && onward ? () => take(/^\s*\S+/.exec(shown.words)[0])
    : plain && e.key === 'Escape' ? () => { quiet = true; hide(true); } : null;
  if (act) { e.preventDefault(); e.stopImmediatePropagation(); act(); }
  else if (e.key.length > 1 || e.ctrlKey || e.metaKey) hide(); // a letter is looked at once it is written
}, true);
editor.addEventListener('blur', () => hide());
addEventListener('blur', () => hide());
addEventListener('resize', () => hide());
document.addEventListener('pointerdown', () => { quiet = false; hide(); }, true);
