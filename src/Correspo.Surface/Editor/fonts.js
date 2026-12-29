// The recipient's program knows nothing of this editor's own font. Text that names none looks right here and like anything at all there. So everything the
// writer put into an email says its font and its size, however it came in: typed, pasted, dropped, or opened from a draft of another program.
import { editor, holdsBlocks, isBlock, spacer } from './dom.js';

const faced = e => !!e.style.fontFamily || e.hasAttribute('face');
const sized = e => !!e.style.fontSize || (e.tagName === 'FONT' && e.hasAttribute('size'));
/** Signatures stay as they were made. */
const kept = '.correspo-signature, [data-signature], [contenteditable="false"]';
/** Quoted emails with a box of their own. After any other mark everything is quoted. */
const boxed = '.correspo-quote, [data-quote], blockquote[type="cite"], .gmail_quote';
const inline = n => n.nodeType === 3 ? !spacer(n) : n.nodeType === 1 && !isBlock(n) && !holdsBlocks(n);

/** What the paragraph around a node says already. The box of a quoted email speaks for that email only, not for an answer written into it. */
export function said(node) {
  let font = false, size = false;
  for (let n = node; n && n !== editor; n = n.parentNode) {
    if (n.nodeType !== 1) continue;
    if (n.classList.contains('correspo-quote')) break;
    font ||= faced(n);
    size ||= sized(n);
  }
  return { font, size };
}

/** What the text directly inside a block leaves open. A line break counts where there is nothing else, because it gives an empty line its height. */
function open(block, font, size) {
  const lacks = { font: false, size: false };
  const words = block.textContent.trim() !== '';
  const look = (n, f, s) => {
    if (n.nodeType === 3) { if (n.data.trim()) { lacks.font ||= !f; lacks.size ||= !s; } return; }
    if (n.nodeType !== 1 || isBlock(n) || holdsBlocks(n)) return;
    f ||= faced(n);
    s ||= sized(n);
    if (n.tagName === 'BR' && !words) { lacks.font ||= !f; lacks.size ||= !s; }
    if (!f || !s) for (const c of n.childNodes) look(c, f, s);
  };
  for (const n of block.childNodes) look(n, font, size);
  return lacks;
}

/** Added behind what is there, letter for letter: the browser would write the rest anew, and drop what it doesn't know, such as Excel's number formats. */
function write(e, font, size) {
  if (!font && !size) return;
  const was = (e.getAttribute('style') ?? '').replace(/[;\s]+$/, '');
  e.setAttribute('style', [was, font && 'font-family: ' + font, size && 'font-size: ' + size + 'pt'].filter(Boolean).join('; ') + ';');
}
/** The names of a font in the browser's own spelling, with quotes where they are needed. */
const spelt = look => { const probe = document.createElement('i'); probe.style.fontFamily = look.font; return { font: probe.style.fontFamily, size: look.size }; };

/** @returns false where the email below the text begins. */
function visit(e, font, size, look, marks) {
  if (e.matches(kept) || e.tagName === 'PRE') return true;
  if (marks && e.matches(marks)) return e.matches(boxed);
  if (e.tagName === 'TABLE') font = size = false; // some programs begin anew inside a table
  font ||= faced(e);
  size ||= sized(e);
  if (font && size && !e.getElementsByTagName('table').length) return true;
  const item = e.tagName === 'LI'; // its number or bullet is drawn in its own font
  if (!font || !size) {
    const lacks = item ? { font: !font, size: !size } : [...e.childNodes].some(inline) ? open(e, font, size) : null;
    if (lacks) {
      const heading = /^H[1-6]$/.test(e.tagName); // it is large because it is a heading
      write(e, lacks.font && look.font, lacks.size && !heading && look.size);
      font ||= lacks.font;
      size ||= lacks.size;
    }
  }
  for (const c of e.children) if ((isBlock(c) || holdsBlocks(c)) && !visit(c, font, size, look, marks)) return false;
  return true;
}

/** Has these blocks say what they leave open. */
export function state(blocks, look) { look = spelt(look); for (const e of blocks) if (e.isConnected) { const { font, size } = said(e.parentNode); visit(e, font, size, look, null); } }

/** The same for everything the writer wrote: not the email below it, and not a signature. */
export function stateAll(look, marks) {
  look = spelt(look);
  for (const e of [...editor.children]) {
    if (editor.dir === 'rtl' && !e.matches(marks) && !e.matches(kept)) direct(e);
    if (!visit(e, false, false, look, marks)) break;
  }
}
/** The editor lends its direction as well. A paragraph that was pasted from a web page often names none, and would lie the wrong way round at the recipient. */
function direct(e) { if (!e.dir && !e.style.direction && e.textContent.trim()) e.dir = 'rtl'; }

/** A paragraph that was copied out of a quoted email can bring along the mark of the quote. A quote always holds paragraphs, so a paragraph is none. */
export function unmark() {
  for (const e of editor.querySelectorAll('.correspo-quote')) {
    if (holdsBlocks(e) || e.parentElement.closest('.correspo-quote')) continue;
    e.classList.remove('correspo-quote');
    if (!e.classList.length) e.removeAttribute('class');
    delete e.dataset.source;
  }
}
