// Undo and redo for everything, whoever made the change. The browser's own history covers typing and execCommand only, and breaks once
// anything else edits the document. This one records what actually happened to the nodes and plays it backwards.
import { editor, selectionPins, restore } from './dom.js';

const limit = 300, pause = 1500;
const watched = { subtree: true, childList: true, attributes: true, attributeOldValue: true, characterData: true, characterDataOldValue: true };

let undone = [], done = [], open = null, before = null, changed = () => { };
const observer = new MutationObserver(collect);
observer.observe(editor, watched);

export const onChange = action => { changed = action; };
export const canUndo = () => done.length > 0 || !!open?.steps.length;
export const canRedo = () => undone.length > 0;

function collect(records) {
  // The box the document stands in is not the document. Its colour and direction belong to the screen, and changing them is nothing to undo or to save.
  records = records.filter(r => r.target !== editor || r.type !== 'attributes');
  if (!records.length) return;
  open ??= { kind: '', steps: [], first: new Map(), before, at: 0 };
  for (const r of records) {
    if (r.type === 'childList') {
      open.steps.push({ target: r.target, added: [...r.addedNodes], removed: [...r.removedNodes], next: r.nextSibling, previous: r.previousSibling });
      continue;
    }
    // Only the first old value matters within one step, which keeps a long run of typing small.
    const name = r.type === 'attributes' ? r.attributeName : '';
    let seen = open.first.get(r.target);
    if (!seen) open.first.set(r.target, seen = new Set());
    if (seen.has(name)) continue;
    seen.add(name);
    open.steps.push({ target: r.target, name, value: r.oldValue });
  }
  open.at = performance.now();
  undone = [];
  changed();
}
const flush = () => collect(observer.takeRecords());

/** Ends the current step. The next change starts a new one. */
export function cut() {
  flush();
  if (open?.steps.length) {
    open.after = selectionPins();
    open.first = null;
    done.push(open);
    if (done.length > limit) done.shift();
  }
  open = null;
  before = selectionPins();
}

/** Announces the kind of edit about to happen. Typing joins the previous typing, unless the user paused or moved. */
export function expect(kind, joins) {
  flush();
  if (joins && open?.steps.length && open.kind === kind && performance.now() - open.at < pause) return;
  cut();
  open = { kind, steps: [], first: new Map(), before, at: performance.now() };
}

/** Runs one change as one undo step of its own. */
export function step(work) {
  cut();
  try { return work(); } finally { cut(); }
}

/** A change that nobody made and nobody sees, so there is nothing to undo or to save. */
export function quiet(work) {
  flush();
  try { return work(); } finally { observer.takeRecords(); }
}

export function reset() {
  observer.takeRecords();
  undone = []; done = []; open = null; before = selectionPins();
}

function swap(s) {
  if (s.added) return;
  const current = s.name ? s.target.getAttribute(s.name) : s.target.data;
  if (!s.name) s.target.data = s.value;
  else if (s.value === null) s.target.removeAttribute(s.name);
  else s.target.setAttribute(s.name, s.value);
  s.value = current;
}
function place(s, gone, back) {
  for (const n of gone) if (n.parentNode === s.target) n.remove();
  const anchor = s.next?.parentNode === s.target ? s.next : s.previous?.parentNode === s.target ? s.previous.nextSibling : s.previous ? null : s.target.firstChild;
  for (const n of back) s.target.insertBefore(n, anchor);
}

function replay(from, to, backwards) {
  cut();
  const edit = from.pop();
  if (!edit) return;
  for (const s of backwards ? edit.steps.toReversed() : edit.steps) {
    if (s.added) backwards ? place(s, s.added, s.removed) : place(s, s.removed, s.added);
    else swap(s);
  }
  observer.takeRecords();
  to.push(edit);
  restore(backwards ? edit.before : edit.after);
  before = selectionPins();
  changed();
}
export const undo = () => replay(done, undone, true);
export const redo = () => replay(undone, done, false);
