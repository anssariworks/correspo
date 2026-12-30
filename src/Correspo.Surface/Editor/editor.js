// The editor page. The host calls window.correspo; everything the user does comes back as small messages.
import * as history from './history.js';
import * as lists from './lists.js';
import * as tables from './tables.js';
import * as styles from './styles.js';
import * as handles from './handles.js';
import * as mention from './mention.js'; // before the next one, whose keys it takes while its list is open
import * as words from './words.js';
import * as ghost from './ghost.js';
import * as fix from './fix.js';
import * as fonts from './fonts.js';
import { atStart, caretLeaf, caretStart, cellOf, editor, fill, firstStrong, isBlank, isBlock, itemOf, keepSelection, make, paragraphOf,
  range, rtl, selectedLeaves, selectedParagraphs, textBefore } from './dom.js';
import { imageAddress, imagesFrom, insert, mailHtml, parse, removeSelection, textFragment } from './insert.js';

let settings = null, token = '', loaded = false;
const post = message => chrome.webview.postMessage({ ...message, token });
const step = history.step;
const css = on => document.execCommand('styleWithCSS', false, on);
const run = (command, value, styled = false) => { css(styled); document.execCommand(command, false, value); };

/* ---------- Formatting ---------- */

const keywords = { 7: 'xxx-large', 6: 'xx-large', 5: 'x-large', 4: 'large' };
let pending = null; // a size chosen with nothing selected, waiting for the next character

// The browser only knows seven legacy sizes. It marks the right text with one that isn't used anywhere, and the mark is then replaced with points.
function setSize(value) {
  const points = Math.round(Number(value) * 10) / 10;
  if (!(points >= 1 && points <= 1638)) return;
  const mark = [7, 6, 5, 4].find(k => !marked(k).length) ?? 7;
  run('fontSize', mark, true);
  pending = { mark, points, at: position() };
  applySize();
}
const marked = k => editor.querySelectorAll(`[style*="font-size: ${keywords[k]}"], font[size="${k}"]`);
function applySize() {
  const found = pending ? [...marked(pending.mark)] : [];
  for (const e of found) {
    e.removeAttribute('size');
    e.style.fontSize = pending.points + 'pt';
    const space = paragraphOf(e)?.style.lineHeight; // written in per cent, which is of the size it stands beside
    if (space) e.style.lineHeight = space;
  }
  if (found.length) pending = null;
}
const position = () => { const s = getSelection(); return [s.anchorNode, s.anchorOffset, s.focusNode, s.focusOffset]; };
const moved = at => position().some((v, i) => v !== at[i]);

// The sizes Word's grow and shrink buttons walk through. Ctrl+] and Ctrl+[ move one point instead.
const sizes = [8, 9, 10, 10.5, 11, 12, 14, 16, 18, 20, 22, 24, 26, 28, 36, 48, 72];
/** The size the selection starts with, for a selection that has more than one. */
function sizeNow() {
  const now = look().size;
  if (now) return now;
  const first = selectedLeaves()[0] ?? caretLeaf(), e = first.nodeType === 1 ? first : first.parentElement;
  return e && editor.contains(e) ? Math.round(parseFloat(getComputedStyle(e).fontSize) * 7.5) / 10 : settings.fontSize;
}
function stepSize(up) {
  const now = sizeNow();
  setSize(up ? sizes.find(s => s > now) ?? Math.min(now + 10, 400) : sizes.findLast(s => s < now) ?? Math.max(1, now - 1));
}

// The pen: the highlight chosen last. Ctrl+H puts it on, and takes it off text that already has it.
let marker = '#FFF59D';
const brush = document.createElement('canvas').getContext('2d');
const plain = value => !value || /^(none|transparent)$/i.test(value);
/** Any CSS colour as #RRGGBB, the way the state reports colours. */
const named = value => { brush.fillStyle = '#000'; brush.fillStyle = value; return brush.fillStyle.toUpperCase(); };
function highlight(value) {
  if (!plain(value)) marker = value;
  run('hiliteColor', plain(value) ? 'transparent' : value, true);
  if (plain(value)) unmark();
}
function toggleHighlight(value) {
  if (!plain(value)) marker = value;
  highlight(look().highlight === named(marker) ? '' : marker);
}
/** Taking a highlight off leaves nothing behind: a span that only says "transparent" would travel with the message for no reason. */
function unmark() {
  if (range().collapsed) return;
  const clear = /^(transparent|rgba\(0, 0, 0, 0\))$/, spans = new Set();
  for (const leaf of selectedLeaves()) {
    let found = null;
    for (let e = leaf.nodeType === 1 ? leaf : leaf.parentElement; e && e !== editor && !isBlock(e); e = e.parentElement) {
      if (e.tagName === 'SPAN' && clear.test(e.style.backgroundColor)) found ??= e;
      else if (hex(getComputedStyle(e).backgroundColor)) { found = null; break; } // it still covers a colour further out
    }
    if (found) spans.add(found);
  }
  if (!spans.size) return;
  keepSelection(() => {
    for (const e of spans) {
      e.style.backgroundColor = '';
      if (!e.getAttribute('style')?.trim()) e.removeAttribute('style');
      if (!e.attributes.length) e.replaceWith(...e.childNodes);
    }
  });
}

// A draft is written in this ink, whatever the screen shows. A dark page draws its text in another one, and the browser writes a colour down only
// where it differs from what it sees. So a colour is chosen, and the first letter after it typed, with the written ink in place for that moment:
// Black on plain text is then no colour at all, on a dark page as on a white one.
const ink = '#1B1B1B';
let lent = null, armed = null; // the ink of the screen while it is put aside, and where the caret was when a colour was chosen with nothing selected
function lend() {
  if (lent !== null || !document.documentElement.classList.contains('dark')) return;
  lent = editor.style.color;
  editor.style.color = ink;
}
function giveBack() {
  if (lent === null) return;
  editor.style.color = lent;
  lent = null;
}
function setColor(value) {
  if (!value) return;
  lend();
  try { run('foreColor', value, true); } finally { giveBack(); }
  armed = range().collapsed ? position() : null;
}

function align(value) {
  for (const p of selectedParagraphs(true)) {
    const target = itemOf(p) ?? p;
    for (const e of new Set([target, p])) { e.removeAttribute('align'); e.style.textAlign = value; }
  }
}

/** Back to the draft's own look. Alignment, direction and lists stay, as they do in Outlook. */
function clearFormatting() {
  pending = null;
  // The browser counts alignment as formatting when a whole paragraph is selected.
  const aligned = selectedParagraphs().map(p => [p, p.style.textAlign]);
  run('removeFormat');
  for (const [p, was] of aligned) if (was && !p.style.textAlign) p.style.textAlign = was;
  for (const p of selectedParagraphs()) {
    if (p.querySelector('[style], font')) continue; // only part of it was selected, and the rest keeps its look
    p.style.fontFamily = settings.fontFamily;
    p.style.fontSize = settings.fontSize + 'pt';
  }
}

/* The format painter: takes the look of the text at the caret and puts it on whatever is selected next. */

const flags = { bold: 'bold', italic: 'italic', underline: 'underline', strike: 'strikeThrough', subscript: 'subscript', superscript: 'superscript' };
let painter = null; // the look it holds, and whether it stays after one use
/** The look of the selected text in the ink of the draft, so nothing of a dark screen is taken along. */
function sample() {
  lend();
  try {
    const first = selectedLeaves()[0], e = first.nodeType === 1 ? first : first.parentElement, style = getComputedStyle(e), look = { font: style.fontFamily, size: Math.round(parseFloat(style.fontSize) * 7.5) / 10, color: hex(style.color), highlight: '' };
    for (let p = e; p && p !== editor && !isBlock(p) && !look.highlight; p = p.parentElement) look.highlight = hex(getComputedStyle(p).backgroundColor);
    for (const [key, command] of Object.entries(flags)) look[key] = document.queryCommandState(command);
    return look;
  } finally { giveBack(); }
}
function paintFormat(value) {
  painter = value === 'stop' || (painter && value !== 'keep') ? null : { look: painter?.look ?? sample(), keep: value === 'keep' };
  document.documentElement.classList.toggle('painting', !!painter);
}
function paint() {
  const wanted = painter.look, aligned = selectedParagraphs().map(p => [p, p.style.textAlign]);
  run('removeFormat');
  for (const [p, was] of aligned) if (was && !p.style.textAlign) p.style.textAlign = was;
  const now = sample();
  if (now.font !== wanted.font) run('fontName', wanted.font, true);
  if (now.size !== wanted.size) setSize(wanted.size);
  if (now.color !== wanted.color) setColor(wanted.color);
  if (now.highlight !== wanted.highlight) { if (wanted.highlight) run('hiliteColor', wanted.highlight, true); else { run('hiliteColor', 'transparent', true); unmark(); } }
  for (const [key, command] of Object.entries(flags)) if (document.queryCommandState(command) !== wanted[key]) run(command);
}
document.addEventListener('mouseup', () => setTimeout(() => {
  if (!painter || !editor.contains(getSelection().anchorNode)) return;
  if (range().collapsed && !styles.selectWord()) return; // a click on a word means that word
  step(() => overCells('', paint));
  if (!painter.keep) paintFormat('stop');
  tell();
}));

const chosen = new WeakSet(); // paragraphs whose direction the user set, which typing must not change
function direct(dir) {
  for (const p of selectedParagraphs(true)) { lists.direct(p, dir); chosen.add(p); }
}

function address(text) {
  const value = String(text ?? '').trim();
  if (/^(https?|mailto|tel):/i.test(value)) return value;
  if (!value || /^[a-z][a-z\d+.-]*:(?!\d)/i.test(value) || /\s/.test(value)) return null;
  return /^[^@/]+@[^@/]+$/.test(value) ? 'mailto:' + value : 'https://' + value;
}
const linkAt = () => { const n = caretLeaf(); const a = (n.nodeType === 1 ? n : n.parentElement)?.closest('a[href]'); return a && editor.contains(a) ? a : null; };
function link(value) {
  const href = address(value);
  if (!href) return;
  const existing = linkAt();
  if (existing && range().collapsed) { existing.setAttribute('href', href); return; }
  if (!range().collapsed) { run('createLink', href); return; }
  const a = make('a');
  a.setAttribute('href', href);
  a.textContent = String(value).trim();
  insert(fragmentOf(a));
}
function unlink() {
  const a = linkAt();
  if (a && range().collapsed) keepSelection(() => a.replaceWith(...a.childNodes)); else run('unlink');
}
const fragmentOf = (...nodes) => { const f = document.createDocumentFragment(); f.append(...nodes); return f; };

function insertTable(value) {
  const [rows, columns] = String(value ?? '').split(/\D+/).filter(Boolean).map(Number);
  const right = rtl(paragraphOf(caretLeaf()) ?? editor);
  const table = tables.create(Math.min(rows || 2, 200), Math.min(columns || 2, 63), right);
  insert(fragmentOf(table));
  caretStart(table.rows[0].cells[0]);
}

const cell = () => cellOf(range().startContainer);
/** Runs a formatting command in every chosen cell. The browser would reach the cells between them as well. */
function overCells(name, work) {
  const block = tables.chosen();
  if (!block) return work();
  const flag = flags[name], own = c => getSelection().selectAllChildren(c), full = block.cells.filter(c => !isBlank(c));
  const off = !!flag && full.length > 0 && full.every(c => { own(c); return document.queryCommandState(flag); });
  for (const c of full) { own(c); if (!flag || document.queryCommandState(flag) === off) work(); }
  tables.choose(block.first, block.last);
}
const perCell = new Set([...Object.keys(flags), 'font', 'size', 'color', 'highlight', 'toggleHighlight', 'clearFormatting', 'grow', 'shrink', 'growPoint', 'shrinkPoint', 'changeCase']);
/** A change after which the numbers are counted again, in the same undo step. */
const change = work => step(() => { work(); lists.count(editor); });
const atItem = work => () => { const li = itemOf(caretLeaf()); if (li) keepSelection(() => work(li)); };
function list(tag, style) {
  if (!style || !selectedParagraphs(true).every(p => lists.isListed(p, tag))) keepSelection(() => lists.toggle(style ? selectedParagraphs(true).filter(p => !lists.isListed(p, tag)) : selectedParagraphs(true), tag));
  if (style) keepSelection(() => lists.mark(selectedParagraphs(true), style));
}
const beside = side => () => { const c = cell(); if (c) caretStart(tables.extend(side) ?? c); };
const lines = kind => () => { const at = tables.span(); if (at) tables.chooseLines(at.table, kind, kind === 'row' ? at.r1 : at.c1, kind === 'row' ? at.r2 : at.c2); };
const commands = {
  bold: () => run('bold'), italic: () => run('italic'), underline: () => run('underline'), strike: () => run('strikeThrough'),
  subscript: () => run('subscript'), superscript: () => run('superscript'),
  font: v => v && run('fontName', v, true), size: setSize, color: setColor,
  highlight, toggleHighlight, clearFormatting,
  alignLeft: () => align('left'), alignCenter: () => align('center'), alignRight: () => align('right'), justify: () => align('justify'),
  leftToRight: () => direct('ltr'), rightToLeft: () => direct('rtl'),
  bullets: v => list('UL', v), numbering: v => list('OL', v),
  restartList: atItem(li => lists.restart(li)), separateList: atItem(li => lists.separate(li, paragraph())), continueList: atItem(lists.carryOn),
  setNumber: v => atItem(li => lists.setNumber(li, Math.round(Number(v))))(),
  indent: () => keepSelection(() => lists.shift(selectedParagraphs(true), true)),
  outdent: () => keepSelection(() => lists.shift(selectedParagraphs(true), false)),
  link, unlink, insertTable,
  addRowAbove: beside('above'), addRowBelow: beside('below'), addColumnBefore: beside('before'), addColumnAfter: beside('after'),
  selectTable: lines('table'), selectRow: lines('row'), selectColumn: lines('column'),
  mergeCells: tables.merge, splitCell: tables.split, evenColumns: tables.evenColumns, cellShade: tables.shade,
  placePicture: handles.placePicture, sizePicture: handles.resizePicture,
  deleteRow: () => tables.deleteRows(), deleteColumn: () => tables.deleteColumns(), deleteTable: () => tables.deleteTable(),
  horizontalRule: () => insert(fragmentOf(make('hr'))),
  changeCase: styles.changeCase, lineSpacing: styles.spacing, quote: () => keepSelection(styles.quote),
  style: v => keepSelection(() => { for (const p of selectedParagraphs(true)) styles.restyle(p, v, settings); }),
  paintFormat,
  grow: () => stepSize(true), shrink: () => stepSize(false),
  growPoint: () => setSize(sizeNow() + 1), shrinkPoint: () => setSize(Math.max(1, sizeNow() - 1)),
};

function exec(name, value) {
  ghost.hide();
  editor.focus({ preventScroll: true });
  range();
  if (name === 'undo' || name === 'redo') { history[name](); if (name === 'undo') fix.undone(); pending = null; settle(); }
  else if (name === 'selectAll') getSelection().selectAllChildren(editor);
  else if (name === 'cut') { step(() => document.execCommand('cut')); settle(); }
  else if (name === 'copy') document.execCommand('copy');
  else if (name === 'cropPicture') handles.startCrop();
  else if (pendingFormat(name)) { history.cut(); commands[name](value); }
  else { change(() => perCell.has(name) ? overCells(name, () => commands[name](value)) : commands[name](value)); settle(); }
  handles.changed();
  tell();
  return true;
}
// With nothing selected these only arm the next character, so there is nothing to undo yet.
const pendingFormat = name => range().collapsed && ['bold', 'italic', 'underline', 'strike', 'subscript', 'superscript', 'font', 'size', 'color', 'highlight', 'toggleHighlight',
  'grow', 'shrink', 'growPoint', 'shrinkPoint'].includes(name);

/** The document never becomes a bare box: there is always a paragraph to type in. */
function settle() {
  if (editor.firstChild && !(editor.childNodes.length === 1 && editor.firstChild.tagName === 'BR')) return;
  editor.replaceChildren(paragraph());
  caretStart(editor);
}
function paragraph() {
  const p = make('div');
  p.style.fontFamily = settings.fontFamily;
  p.style.fontSize = settings.fontSize + 'pt';
  if (settings.rightToLeft) { p.dir = 'rtl'; p.style.textAlign = 'right'; }
  return fill(p);
}

/* ---------- Typing ---------- */

/** The recipient has no idea what this editor's defaults are, so text typed into an unstyled paragraph states its font. */
function dress(p) {
  if (/^(H\d|PRE)$/.test(p.tagName)) return;
  const { font, size } = fonts.said(caretLeaf());
  let dir = false;
  for (let n = caretLeaf(); n && n !== editor; n = n.parentNode) dir ||= !!n.dir;
  if (!font) p.style.fontFamily = settings.fontFamily;
  if (!size) p.style.fontSize = settings.fontSize + 'pt';
  if (!dir && settings.rightToLeft) lists.direct(p, 'rtl');
}

function detect(p) {
  const item = itemOf(p);
  if (chosen.has(p) || (item && [...item.parentNode.children].some(o => o !== item && !isBlank(o)))) return;
  const found = firstStrong(p.textContent);
  if (found === 'rtl' && !rtl(p)) lists.direct(p, 'rtl');
  else if (found === 'ltr' && rtl(p) && !settings.rightToLeft) lists.direct(p, 'ltr');
}

let fresh = null, composing = false, source = null;
function inspect() {
  const node = caretLeaf(), p = paragraphOf(node), around = p ?? (node === editor || cellOf(node) === node ? node : null);
  fresh = around ? { blank: isBlank(around), undecided: !firstStrong(around.textContent) } : null;
}
function typed(data) {
  applySize();
  if (fresh?.blank || fresh?.undecided) {
    const p = keepSelection(() => paragraphOf(caretLeaf(), true));
    if (p) { if (fresh.blank) dress(p); if (fresh.undecided) detect(p); }
    fresh = null;
  }
  if (data === ' ' && !autoList()) fix.ended();
}
function autoList() {
  const { startContainer: node, startOffset: offset } = range();
  if (node.nodeType !== 3 || itemOf(node)) return;
  // As in Word: a dash or a star, and 1. 1) (1) a. a) i. and so on.
  const found = /^(?:([-–*•])|(\(?)(\d{1,3}|[aAiI١])([.)]))[ \u00a0]$/.exec(node.data.slice(0, offset));
  if (!found || found[2] && found[4] !== ')') return;
  const p = keepSelection(() => paragraphOf(node, true));
  if (!p || !['P', 'DIV'].includes(p.tagName) || textBefore(p).length !== offset) return;
  const digits = /^\d/.test(found[3]), from = digits ? Number(found[3]) : 1;
  if (from < 1 || from > 1 && !lists.follows(p, from)) return;
  const kind = found[1] ? (/[-–]/.test(found[1]) ? 'dash' : 'disc') : digits ? 'decimal' : { a: 'lower-alpha', A: 'upper-alpha', i: 'lower-roman', I: 'upper-roman', '١': 'arabic-indic' }[found[3]];
  change(() => { // a step of its own, so one undo gives back the typed characters
    const marker = document.createRange();
    marker.setStart(p, 0);
    marker.setEnd(node, offset);
    marker.deleteContents();
    lists.start(p, found[1] ? 'UL' : 'OL', found[4] === ')' && kind !== 'arabic-indic' ? found[2] + kind + ')' : kind, from);
  });
  return true;
}

editor.addEventListener('beforeinput', e => {
  const type = e.inputType;
  if (type === 'historyUndo' || type === 'historyRedo') { e.preventDefault(); exec(type === 'historyUndo' ? 'undo' : 'redo'); return; }
  if (type === 'formatSetBlockTextDirection') { e.preventDefault(); return; } // the shortcut is handled below, for lists as well
  const block = e.inputType.startsWith('format') ? null : tables.chosen();
  if (block && type !== 'insertFromDrop') {
    // Delete takes the words out of the chosen cells. Backspace takes the rows, the columns or the table itself away. Whatever is written instead starts in the first cell.
    e.preventDefault();
    step(() => { if (type === 'deleteContentBackward') tables.remove(block); else tables.clear(block); });
    if (!type.startsWith('delete')) { caretStart(block.cells[0]); if (type === 'insertText' && e.data) document.execCommand('insertText', false, e.data); }
    settle(); tell();
    return;
  }
  if (type === 'insertText' || type === 'insertCompositionText' || type === 'insertReplacementText') {
    // The letter that takes a colour chosen just before. Should the browser not write it after all, the ink of the screen is back before it draws again.
    if (armed) { lend(); requestAnimationFrame(giveBack); }
    if (composing && fresh) { history.expect('type', true); return; }
    history.expect('type', type !== 'insertReplacementText');
    inspect();
    return;
  }
  if (type === 'deleteContentBackward' && range().collapsed) {
    const node = caretLeaf(), li = itemOf(node);
    if (li && atStart(li)) { e.preventDefault(); change(() => caretStart(lists.outdent(li))); tell(); return; }
  }
  if (type === 'insertParagraph') {
    const li = itemOf(caretLeaf());
    if (li && range().collapsed && isBlank(li)) { e.preventDefault(); change(() => caretStart(lists.outdent(li))); tell(); return; }
    if (range().collapsed) fix.ended(true);
    source = paragraphOf(caretLeaf());
    if (!li && source && range().collapsed && isBlank(source) && styles.endsQuote(source)) { e.preventDefault(); step(() => styles.leaveQuote(source)); source = null; tell(); return; }
  }
  if (type === 'insertLineBreak' && range().collapsed) fix.ended(true);
  history.expect(type, type.startsWith('delete'));
});
editor.addEventListener('compositionstart', () => { composing = true; ghost.hide(); history.expect('type', true); inspect(); });
editor.addEventListener('compositionend', () => { composing = false; typed(''); tell(); });
editor.addEventListener('input', e => {
  giveBack();
  if (composing) return;
  if (e.inputType === 'insertText' || e.inputType === 'insertReplacementText') typed(e.data);
  else if (e.inputType === 'insertParagraph' && source) {
    const next = paragraphOf(caretLeaf());
    if (chosen.has(source)) chosen.add(next ?? source);
    // A heading is one line. What follows it is ordinary text again.
    if (next && next !== source && styles.isHeading(source) && isBlank(next)) caretStart(styles.restyle(next, 'normal', settings));
    source = null;
  }
  if (e.inputType.startsWith('delete')) settle();
  if (/^(delete|insertParagraph)/.test(e.inputType)) lists.count(editor); // still part of the same step
  tell();
  fix.check();
  mention.typed();
  if (mention.isOpen()) ghost.hide(); else ghost.typed(e);
});

/* ---------- Keys ---------- */

// Virtual key codes, because an Arabic layout reports Arabic letters for the same shortcuts.
const keys = { 66: 'bold', 73: 'italic', 85: 'underline', 90: 'undo', 89: 'redo', '+90': 'redo', 76: 'alignLeft', 69: 'alignCenter', 82: 'alignRight', 74: 'justify',
  '+76': 'bullets', 32: 'clearFormatting', 77: 'indent', 187: 'subscript', '+187': 'superscript', 221: 'growPoint', 219: 'shrinkPoint', '+190': 'grow', '+188': 'shrink',
  72: 'toggleHighlight', '+67': 'paintFormat' };
let turn = null, side = 'ShiftLeft';

editor.addEventListener('keydown', e => {
  if (e.key === 'Shift') side = e.code || (e.location === 2 ? 'ShiftRight' : 'ShiftLeft');
  turn = (e.key === 'Shift' && e.ctrlKey) || (e.key === 'Control' && e.shiftKey) ? side : null;
  if (e.isComposing || e.altKey || e.metaKey) return;
  if (e.key === 'Escape') { if (handles.release()) { e.preventDefault(); tell(); } return; }
  if (handles.isCropping()) { if (!/^(Shift|Control)$/.test(e.key)) { e.preventDefault(); if (e.key === 'Enter') handles.applyCrop(); } return; }
  if (!/^(Shift|Control)$/.test(e.key)) handles.hush();
  if (e.key === 'Tab' && !e.ctrlKey) { e.preventDefault(); tab(e.shiftKey); return; }
  if (e.key === 'F3' && e.shiftKey && !e.ctrlKey) { e.preventDefault(); exec('changeCase', 'next'); return; }
  if (!e.ctrlKey) return;
  if (e.key === 'Enter') { e.preventDefault(); return; } // Send belongs to the application, never a stray line in the draft
  if (e.shiftKey && e.keyCode === 86) { e.preventDefault(); post({ type: 'pasteText' }); return; }
  const name = keys[(e.shiftKey ? '+' : '') + e.keyCode];
  if (name) { e.preventDefault(); exec(name); }
});
editor.addEventListener('keyup', e => {
  if (turn && (e.key === 'Shift' || e.key === 'Control')) exec(turn === 'ShiftRight' ? 'rightToLeft' : 'leftToRight');
  turn = null;
});

function tab(back) {
  const node = caretLeaf(), all = selectedParagraphs(false);
  if (itemOf(node)) exec(back ? 'outdent' : 'indent');
  else if (cellOf(node)) step(() => tables.step(cellOf(node), back));
  else if (all.length > 1) exec(back ? 'outdent' : 'indent');
  else if (!back) step(() => { removeSelection(); inspect(); insert(textFragment('\t')); typed(''); });
  else if (all[0] && atStart(all[0]) && parseFloat(getComputedStyle(all[0])[rtl(all[0]) ? 'marginRight' : 'marginLeft'])) exec('outdent');
  else post({ type: 'leave' });
  tell();
}

/* ---------- Paste, drop and links ---------- */

const held = new Map();
let ticket = 0, dragging = false;

function pictureOnly(html) {
  const box = document.createElement('template');
  box.innerHTML = html;
  return box.content.querySelectorAll('img').length === 1 && !box.content.textContent.replace(/<!--.*?-->/gs, '').trim();
}
function sendFiles(via, list) {
  const hand = some => chrome.webview.postMessageWithAdditionalObjects({ type: 'files', token }, some);
  try { hand(list); return; } catch { } // one of them isn't a file on disk
  const loose = list.filter(file => { try { hand([file]); return false; } catch { return true; } });
  send(via, loose);
}
function receive(data, via) {
  const html = data.getData('text/html'), text = data.getData('text/plain'), list = [...data.files];
  if (list.length && (via === 'drop' || !html || pictureOnly(html))) sendFiles(via, list);
  else if (html) { held.set(++ticket, range().cloneRange()); post({ type: 'paste', html, text, ticket }); }
  else if (text) insertText(text);
}
/** Where a paste was asked for. Cleaning takes a moment, and the user may have typed on. */
function returnTo(id) {
  const where = held.get(id);
  held.delete(id);
  if (!where || !editor.contains(where.commonAncestorContainer)) return () => { };
  const now = range(), same = now.startContainer === where.startContainer && now.startOffset === where.startOffset && now.endOffset === where.endOffset;
  if (same) return () => { };
  const live = now.cloneRange(); // follows its text even when the paste splits the node it is in
  getSelection().removeAllRanges();
  getSelection().addRange(where);
  return () => { getSelection().removeAllRanges(); getSelection().addRange(live); };
}
/** Font and size at the caret, also when they were only just chosen for the next letter. After a heading comes ordinary text. */
function here() {
  const node = caretLeaf(), p = paragraphOf(node), usual = { font: settings.fontFamily, size: settings.fontSize };
  if (p && styles.isHeading(p)) return usual;
  const style = getComputedStyle(node.nodeType === 1 ? node : node.parentElement);
  return { font: (range().collapsed && document.queryCommandValue('fontName')) || style.fontFamily || usual.font, size: pending?.points ?? (Math.round(parseFloat(style.fontSize) * 7.5) / 10 || usual.size) };
}
function insertHtml(html, id = 0) {
  editor.focus({ preventScroll: true });
  change(() => { const back = returnTo(id), look = here(); fonts.state(insert(parse(html)), look); back(); });
  reveal();
  settle();
  tell();
  return true;
}
function insertText(text, id = 0) {
  editor.focus({ preventScroll: true });
  step(() => {
    const back = returnTo(id);
    removeSelection();
    inspect();
    const first = fresh, touched = insert(textFragment(text));
    if (first?.blank && touched[0]) dress(touched[0]);
    touched.forEach((p, i) => { if (i || first?.undecided) keepSelection(() => detect(p)); });
    fresh = null;
    back();
  });
  reveal();
  tell();
  return true;
}
function insertImage(id, width, height) {
  const img = make('img'), box = getComputedStyle(editor), room = editor.clientWidth - parseFloat(box.paddingLeft) - parseFloat(box.paddingRight);
  img.src = imageAddress(id);
  img.alt = '';
  if (width > 0 && height > 0) { const scale = Math.min(1, room / width); img.width = Math.round(width * scale); img.height = Math.round(height * scale); }
  step(() => insert(fragmentOf(img)));
  reveal();
  tell();
  return true;
}
function reveal() {
  const r = range(), box = r.getClientRects()[0] ?? caretLeaf().parentElement?.getBoundingClientRect();
  if (box && (box.bottom > innerHeight || box.top < 0)) scrollBy(0, box.bottom - innerHeight + 40);
}

for (const type of ['copy', 'cut']) editor.addEventListener(type, e => {
  const block = tables.chosen();
  if (!block) return; // the browser copies everything between the first and the last cell
  const { html, text } = tables.copyOf(block);
  e.preventDefault();
  e.clipboardData.setData('text/html', html); e.clipboardData.setData('text/plain', text);
  if (type === 'cut') { step(() => tables.clear(block)); tell(); }
});
editor.addEventListener('paste', e => { e.preventDefault(); receive(e.clipboardData, 'paste'); });
document.addEventListener('dragstart', () => { dragging = true; });
document.addEventListener('dragend', () => { dragging = false; });
document.addEventListener('dragover', e => { if (!dragging) { e.preventDefault(); e.dataTransfer.dropEffect = 'copy'; } });
document.addEventListener('drop', e => {
  if (dragging) { history.cut(); return; } // moving text around inside the draft
  e.preventDefault();
  const at = document.caretRangeFromPoint(e.clientX, e.clientY);
  if (at && editor.contains(at.startContainer) && !e.dataTransfer.files.length) { getSelection().removeAllRanges(); getSelection().addRange(at); }
  receive(e.dataTransfer, 'drop');
});
for (const type of ['click', 'auxclick']) document.addEventListener(type, e => {
  const a = e.target.closest?.('a[href]');
  if (!a) return;
  e.preventDefault();
  if (type === 'click' && e.ctrlKey) post({ type: 'link', href: a.getAttribute('href') });
});

/** Sends the content of files that have no path of their own, such as a copied picture or an attachment dragged out of another program. */
async function send(via, files) {
  const token = settings.token; // reading takes a moment, and the next draft may be open by then
  if (files.length) post({ type: 'coming', taken: files.length }); // so that nothing is sent without them
  for (const file of files) {
    const data = await new Promise((done, fail) => { const r = new FileReader(); r.onload = () => done(r.result); r.onerror = fail; r.readAsDataURL(file); }).catch(() => null);
    if (data === null) { chrome.webview.postMessage({ type: 'file', token, via, name: file.name }); continue; }
    const size = file.type.startsWith('image/') ? await createImageBitmap(file).catch(() => null) : null;
    chrome.webview.postMessage({ type: 'file', token, via, name: file.name, contentType: file.type, data: data.slice(data.indexOf(',') + 1), width: size?.width ?? 0, height: size?.height ?? 0 });
    size?.close();
  }
}

/* ---------- Signature ---------- */

const quoteMarks = '.correspo-quote, #divRplyFwdMsg, #appendonsend, [data-quote], blockquote[type="cite"], .gmail_quote, div[style*="border-top" i][style*="#E1E1E1" i], div[style*="border-top" i][style*="225, 225, 225"], div[style*="border-top" i][style*="#B5C4DF" i]';
/** A company signature is one piece, so that nothing in it changes by accident. A double click opens it for its writer, and from then on it is text like any other. */
const seal = s => { if (s.dataset.signature.startsWith('company:')) s.contentEditable = 'false'; };
const companys = e => e.target.closest?.('[data-signature^="company:"][contenteditable="false"]');
editor.addEventListener('click', e => { if (e.detail === 1 && companys(e)) post({ type: 'sealed' }); });
editor.addEventListener('dblclick', e => {
  const s = companys(e), at = s && document.caretRangeFromPoint(e.clientX, e.clientY); if (!s || editor.contentEditable !== 'true') return;
  e.preventDefault();
  step(() => { s.setAttribute('data-signature', 'changed:' + s.dataset.signature.slice('company:'.length)); s.removeAttribute('contenteditable'); });
  if (at && s.contains(at.startContainer)) getSelection().collapse(at.startContainer, at.startOffset);
  tell();
});
function replaceSignature(id, html, above, usual) {
  let quote = editor.querySelector(quoteMarks);
  const old = [...editor.querySelectorAll('[data-signature]')].find(s => !quote || (s.compareDocumentPosition(quote) & Node.DOCUMENT_POSITION_FOLLOWING && !quote.contains(s)));
  const line = [...editor.querySelectorAll('.correspo-closing')].find(s => !quote || (s.compareDocumentPosition(quote) & Node.DOCUMENT_POSITION_FOLLOWING && !quote.contains(s)));
  const content = parse(html ?? '');
  const made = isBlank({ nodeType: 1, textContent: content.textContent, matches: () => false, querySelector: s => content.querySelector(s) }) ? null : make('div');
  if (made) {
    made.className = 'correspo-signature'; // the name drafts and replies know it by
    made.setAttribute('data-signature', id);
    seal(made);
    // Always blocks inside, so pressing Enter in a signature can't split the marked element itself.
    if ([...content.children].some(isBlock)) made.append(content); else { const line = make('div'); line.append(content); made.append(line); }
  }
  const lead = () => {
    if (line && (!made || !above) && line.textContent.trim() === usual) line.remove();
    else if (made && above && !line) { const say = make('div'); say.className = 'correspo-closing'; const words = make('div'); words.textContent = above; say.append(words, paragraph()); made.before(say); }
  };
  step(() => keepSelection(() => {
    place(); lead();
  }));
  function place() {
    if (old) { if (made) old.replaceWith(made); else old.remove(); return; }
    if (!made) return;
    while (quote && quote.parentNode !== editor && quote.parentNode.firstElementChild === quote) quote = quote.parentNode;
    // An empty line stands above the signature and one below it. Those an earlier signature left behind are used again.
    const last = quote ? quote.previousElementSibling : editor.lastElementChild, empty = n => n && n.childNodes.length && isBlank(n) && !n.matches('[data-signature]');
    if (empty(last) && empty(last.previousElementSibling)) last.before(made); else { if (quote) quote.before(made); else editor.append(made); made.after(paragraph()); }
    if (!empty(made.previousElementSibling)) made.before(paragraph());
    if (!made.previousElementSibling.previousElementSibling) made.before(paragraph());
  }
  settle();
  if (!editor.contains(getSelection().anchorNode)) caretStart(editor);
  tell();
  return true;
}

/* ---------- State ---------- */

const hex = value => {
  const m = /^rgba?\((\d+), (\d+), (\d+)(?:, ([\d.]+))?\)$/.exec(value);
  return !m || m[4] === '0' ? '' : '#' + m.slice(1, 4).map(v => Number(v).toString(16).padStart(2, '0')).join('').toUpperCase();
};
/** Font, size and colours of the selected text. A mixed selection has none in common. */
function look() {
  const seen = { font: new Set(), size: new Set(), color: new Set(), highlight: new Set() };
  for (const n of selectedLeaves().slice(0, 400)) {
    const e = n.nodeType === 1 ? n : n.parentElement, style = getComputedStyle(e);
    let back = '';
    for (let p = e; p && p !== editor && !isBlock(p) && !back; p = p.parentElement) back = hex(getComputedStyle(p).backgroundColor);
    seen.font.add(style.fontFamily.split(',')[0].replace(/["']/g, '').trim());
    seen.size.add(Math.round(parseFloat(style.fontSize) * 7.5) / 10);
    seen.color.add(hex(style.color));
    seen.highlight.add(back);
  }
  const one = (set, none) => set.size === 1 ? [...set][0] : none;
  const now = { font: one(seen.font, ''), size: one(seen.size, 0), color: one(seen.color, ''), highlight: one(seen.highlight, '') };
  if (range().collapsed) {
    // Formatting chosen before typing lives in the browser's typing style, not in the document.
    const font = document.queryCommandValue('fontName').split(',')[0].replace(/["']/g, '').trim();
    if (font) now.font = font;
    now.color = hex(document.queryCommandValue('foreColor')) || now.color;
    if (pending) now.size = pending.points;
  }
  return now;
}
function state() {
  const node = caretLeaf(), p = paragraphOf(node) ?? node, block = p.nodeType === 1 ? p : p.parentElement, style = getComputedStyle(block);
  const list = itemOf(node)?.parentNode.tagName, on = name => document.queryCommandState(name), right = style.direction === 'rtl';
  const align = { center: 'center', '-webkit-center': 'center', justify: 'justify', left: 'left', '-webkit-left': 'left', right: 'right', '-webkit-right': 'right', end: right ? 'left' : 'right' }[style.textAlign] ?? (right ? 'right' : 'left');
  return { bold: on('bold'), italic: on('italic'), underline: on('underline'), strike: on('strikeThrough'), bullets: list === 'UL', numbering: list === 'OL', align,
    rightToLeft: right, ...look(), canUndo: history.canUndo(), canRedo: history.canRedo(), link: linkAt()?.getAttribute('href') ?? null,
    hasSelection: !range().collapsed, ...about(), bulletStyle: list ? lists.styleOf(itemOf(node).parentNode) : '', ...lists.about(itemOf(node)), subscript: on('subscript'), superscript: on('superscript'), painting: !!painter, ...styles.state(node, block) };
}

/** What the tools for tables and pictures need to know. */
function about() {
  const at = tables.span(), shades = at ? [...new Set(at.cells.map(c => hex(getComputedStyle(c).backgroundColor)))] : [];
  return { inTable: !!at, cells: tables.chosen()?.cells.length ?? 0, merged: tables.isMerged(at), shade: shades.length === 1 ? shades[0] : '', picture: !!handles.picture(), held: handles.isHeld() || mention.isOpen() || words.isOpen() };
}
/** The same for the menu of the right mouse button, with the word under the pointer and what is marked there. */
let word = null, slip = null;
function offers() {
  word = styles.oneWord(); slip = fix.at();
  const li = itemOf(caretLeaf());
  return { ...about(), word: word?.text ?? '', before: /([\p{L}'’]+)\s+$/u.exec(word?.node.data.slice(0, word.from) ?? '')?.[1] ?? '', slip: slip?.text ?? '', put: slip?.put ?? '', bullets: li?.parentNode.tagName === 'UL', ...lists.about(li), selected: !range().collapsed };
}
/** Puts another word in the place of the one the menu was opened on. */
function swapWord(text) {
  if (!word?.node.isConnected || word.node.data.slice(word.from, word.to) !== word.text) return false;
  const { node, from, to } = word;
  word = null;
  step(() => node.replaceData(from, to - from, text));
  getSelection().collapse(node, from + text.length);
  tell();
  return true;
}
/** Has the browser look at every word again, after one was added to the dictionary. */
function respell() { editor.spellcheck = false; editor.offsetWidth; editor.spellcheck = true; return true; }
function settleSlip(take) { if (slip) { fix.settle(slip, take); slip = null; tell(); } return true; }

let telling = 0, saving = 0, told = '', edits = 0;
function tell() {
  if (!loaded || telling) return;
  telling = setTimeout(() => {
    telling = 0;
    const now = state(), text = JSON.stringify(now);
    if (text !== told) { told = text; post({ type: 'state', state: now }); }
  }, 25);
}
document.addEventListener('selectionchange', () => {
  if (pending && moved(pending.at)) pending = null;
  if (armed && moved(armed)) armed = null;
  if (editor.contains(getSelection().anchorNode)) tell();
  handles.soon(); ghost.check(); mention.check();
});
history.onChange(() => {
  tell(); handles.changed(); ghost.check();
  // From the first change, not the last: someone who never stops typing still gets saved.
  if (loaded) saving ||= setTimeout(() => { saving = 0; post({ type: 'changed', ticket: ++edits }); }, 100);
});

/* ---------- Dark page ---------- */

// A dark page is a picture of the draft, never the draft. A pane above the text turns light into dark and keeps every hue, and pictures stand
// above that pane as they are. Nothing in the document changes, so what is saved and sent holds only the colours the writer chose.
const shade = document.getElementById('shade');
const channels = value => { const m = /^#(..)(..)(..)$/.exec(named(value)); return m ? m.slice(1).map(h => parseInt(h, 16) / 255) : [0, 0, 0]; };
/** hue-rotate(180deg), which undoes itself. */
const turned = c => { const light = 2 * (0.213 * c[0] + 0.715 * c[1] + 0.072 * c[2]); return c.map(v => light - v); };
function paper(background, foreground, dark, tones) {
  const root = document.documentElement;
  handles.tones(tones);
  root.classList.toggle('dark', !!dark);
  root.style.colorScheme = dark ? 'dark' : 'light';
  if (!dark) { root.style.background = background; editor.style.color = foreground; return true; }
  // Strong enough that white becomes the page colour, so content with a white background of its own sits flush on the page.
  const amount = Math.min(1, Math.max(0.75, 1 - Math.min(...turned(channels(background)))));
  /** The colour that the pane shows as the wanted one. */
  const before = wanted => 'rgb(' + turned(channels(wanted)).map(v => Math.round(255 * Math.min(1, Math.max(0, (amount - v) / (2 * amount - 1))))).join(', ') + ')';
  shade.style.backdropFilter = `invert(${amount}) hue-rotate(180deg)`;
  root.style.background = before(background);
  editor.style.color = before(foreground);
  return true;
}

/* ---------- Host ---------- */

function load(next) {
  loaded = false;
  clearTimeout(telling); clearTimeout(saving);
  telling = saving = edits = 0; told = ''; pending = fresh = source = armed = lent = null; held.clear(); paintFormat('stop');
  settings = next;
  token = next.token;
  imagesFrom(next.images);
  document.documentElement.lang = editor.lang = next.language;
  paper(next.background, next.foreground, next.dark, next.tones);
  handles.reset(); ghost.reset(!!next.suggest); mention.reset(!!next.people); words.close(); fix.reset(next.help);
  editor.style.paddingRight = next.edge ? 'max(8px, calc(24px - ' + next.edge + 'px))' : ''; // the scroll bar beside the page has its room there
  Object.assign(editor.style, { fontFamily: next.fontFamily, fontSize: next.fontSize + 'pt' });
  editor.dir = next.rightToLeft ? 'rtl' : 'ltr';
  editor.contentEditable = next.readOnly ? 'false' : 'true';
  const content = parse(next.html);
  editor.replaceChildren(content);
  fonts.unmark();
  // Loose text gets a paragraph, which can say its font. A draft from a phone is often nothing but lines.
  for (const n of [...editor.childNodes]) { if (n.nodeType === 1 && n.matches(quoteMarks)) break; if (n.nodeType === 3 && n.data.trim() && n.parentNode === editor) paragraphOf(n, true); }
  editor.querySelectorAll('[data-signature]').forEach(seal);
  if (![...editor.childNodes].some(n => n.nodeType === 1 || (n.nodeType === 3 && n.data.trim()))) editor.replaceChildren(paragraph());
  caretStart(editor);
  scrollTo(0, 0);
  history.reset();
  loaded = true;
  tell();
  return true;
}

document.execCommand('defaultParagraphSeparator', false, 'div');
handles.start({ exec, tell, post, quote: quoteMarks });
ghost.start({ post, step, quote: quoteMarks });
fix.start({ step, quote: quoteMarks });
mention.start({ post, change, opened: () => { ghost.hide(); tell(); } });
words.start({ post, told: () => { if (words.isOpen()) ghost.hide(); tell(); }, under: () => { offers(); return { word, slip }; }, swap: swapWord, settle: settleSlip });
window.correspo = {
  suggest: ghost.show, people: mention.show, words: words.show, help: next => { fix.wants(next); return true; },
  about: offers, swapWord, respell, settleSlip, cropped: (ticket, id) => handles.cropped(ticket, id ? imageAddress(id) : null),
  load, exec, insertHtml, insertText, insertImage, replaceSignature, paper,
  html: () => { if (!loaded) throw new Error('No document'); if (!settings.readOnly && !composing) history.quiet(() => { fonts.unmark(); fonts.stateAll({ font: settings.fontFamily, size: settings.fontSize }, quoteMarks); }); return mailHtml(editor.innerHTML.replace(/(<div\b[^<>]*\bdata-signature="company:[^<>]*?) contenteditable="false"/g, '$1')); },
  // How often something was changed, with a change that is about to be told. What is told later carries its own number.
  edits: () => { if (saving) { clearTimeout(saving); saving = 0; edits++; } return edits; },
  hold: () => { held.set(++ticket, range().cloneRange()); return ticket; },
  focus: start => { editor.focus({ preventScroll: true }); if (start) { caretStart(editor); scrollTo(0, 0); } else range(); return true; },
};
