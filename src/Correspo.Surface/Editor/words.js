// A left click on a word that is marked shows what it could be, right under it, as Office does. The keyboard stays in the text: whoever goes on typing puts the word right by hand, and the list is gone.
import { editor, hang, make } from './dom.js';

const box = document.getElementById('words');
let host = null, ticket = 0, word = null;

export function start(given) { host = given; }
export const isOpen = () => !box.hidden;
export function close() { ticket++; word = null; if (box.hidden) return; box.hidden = true; box.replaceChildren(); host.told(); }

/** Whether the click fell on these letters and not beside them, where the browser puts the caret at the nearest word as well. */
const on = (r, e) => [...r.getClientRects()].some(c => e.clientX >= c.left - 1 && e.clientX <= c.right + 1 && e.clientY >= c.top - 2 && e.clientY <= c.bottom + 4);
function across(node, from, to) { const r = document.createRange(); r.setStart(node, from); r.setEnd(node, to); return r; }

editor.addEventListener('click', e => {
  if (e.detail !== 1 || e.ctrlKey || e.shiftKey || e.altKey || !getSelection().isCollapsed || editor.contentEditable !== 'true' || !editor.spellcheck) return;
  if (e.target.closest?.('a[href], [contenteditable="false"]') || e.target.tagName === 'IMG') return;
  const { word: at, slip } = host.under();
  if (slip && on(slip.range, e)) { list(slip.range, [{ text: slip.put, strong: true, take: () => host.settle(true) }, { text: 'Leave it as it is', take: () => host.settle(false) }]); return; }
  if (!at || at.text.length < 2 || !on(across(at.node, at.from, at.to), e)) return;
  // Only Windows knows whether it is wrong.
  word = at; host.post({ type: 'word', ticket: ++ticket, text: at.text });
});

/** The answer: nothing for a word that is right, otherwise what it could be. */
export function show(id, found) {
  if (id !== ticket || !word || !found || !word.node.isConnected || word.node.data.slice(word.from, word.to) !== word.text || !getSelection().isCollapsed) return;
  const { node, from, to, text } = word;
  list(across(node, from, to), [...found.map(f => ({ text: f, strong: true, take: () => host.swap(f) })), ...(found.length ? [] : [{ text: 'No suggestions' }]), { text: 'Add to dictionary', apart: true, take: () => host.post({ type: 'learn', text }) }]);
}
function list(where, rows) {
  box.replaceChildren(...rows.map(r => {
    const row = make('div'), name = make(r.strong ? 'b' : 'span');
    row.setAttribute('role', 'option'); if (r.apart) row.className = 'apart'; if (!r.take) { row.className = 'none'; row.setAttribute('aria-disabled', 'true'); }
    name.textContent = r.text; name.dir = 'auto'; row.append(name);
    row.addEventListener('pointerdown', e => { e.preventDefault(); e.stopPropagation(); if (r.take && !e.button) { close(); r.take(); } });
    return row;
  }));
  box.hidden = false;
  hang(box, where.getBoundingClientRect());
  host.told();
}

document.addEventListener('keydown', e => {
  if (box.hidden || /^(Shift|Control|Alt|Meta)$/.test(e.key)) return;
  if (e.key === 'Escape') { e.preventDefault(); e.stopImmediatePropagation(); }
  close();
}, true);
editor.addEventListener('beforeinput', close);
editor.addEventListener('blur', close);
addEventListener('blur', close);
addEventListener('resize', close);
document.addEventListener('contextmenu', close, true);
document.addEventListener('pointerdown', e => { if (!box.contains(e.target)) close(); }, true);
