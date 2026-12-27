// What a table or a picture shows while the pointer is at it: lines to drag, buttons that add a row or a column, a frame to resize, and a small bar with what
// can be done. All of it is drawn beside the draft, never in it. The same commands are in the menu of the right mouse button, for those who don't use the pointer.
import { caretStart, cellOf, editor, isBlank, make, paragraphOf, rtl } from './dom.js';
import * as tables from './tables.js';
import * as history from './history.js';

const root = document.documentElement, layer = document.getElementById('tools');
const least = 18, gutter = 26, over = 10; // the narrowest column, and how far beside and above a table it still listens
let host = null; // { exec, tell, post, quote }

const icon = path => '<svg viewBox="0 0 16 16"><path d="' + path + '"/></svg>';
const icons = {
  plus: icon('M8 3v10M3 8h10'), all: icon('M2 2h4M2 2v4M14 2h-4M14 2v4M2 14h4M2 14v-4M14 14h-4M14 14v-4M6 6h4v4H6z'),
  shade: icon('M3 9.2 8.2 4l4.6 4.6-4.4 4.4a1.4 1.4 0 0 1-2 0L3 9.6zM6.4 2.2l3 3M3.2 9.3h9.2M14 11.5c.6.9 1 1.5 1 2a1 1 0 0 1-2 0c0-.5.4-1.1 1-2z'),
  merge: icon('M2 3h12v10H2zM2 8h2.5M11.5 8H14M6.3 6.2 4.5 8l1.8 1.8M9.7 6.2 11.5 8 9.7 9.8'), split: icon('M2 3h12v10H2zM8 3v2.5M8 7v2M8 10.5V13'),
  even: icon('M2 3h12v10H2zM6 3v10M10 3v10'), bin: icon('M2.8 4.2h10.4M6 4.2V2.8h4v1.4M4 4.2l.7 9h6.6l.7-9M6.6 6.6v4.4M9.4 6.6v4.4'), down: icon('M5 6.8 8 9.8l3-3'),
  crop: icon('M4.5 1.5v10h10M1.5 4.5h10v10'), inline: icon('M2 12.5h12M3 9.5V4h6v5.5zM11 9.5h3'), left: icon('M2 3h5.5v5.5H2zM10 3.2h4M10 5.8h4M10 8.4h4M2 11h12M2 13.6h12'),
  right: icon('M8.5 3H14v5.5H8.5zM2 3.2h4M2 5.8h4M2 8.4h4M2 11h12M2 13.6h12'), center: icon('M5 4.5h6v5H5zM2 2h12M2 12h12M2 14.4h12'),
  original: icon('M2 6V2h4M14 10v4h-4M2.4 2.4 6.5 6.5M13.6 13.6 9.5 9.5'), check: icon('M3 8.5 6.5 12 13 4.5'), cross: icon('M4 4l8 8M12 4l-8 8'),
};
const tints = ['#F2F2F2', '#DEEBF7', '#DDF1F0', '#E2F0D9', '#FFF6CC', '#FCE5D4', '#FADBDB', '#E9E0F3', '#BFBFBF', '#9DC3E6', '#92D1CC', '#A9D18E', '#FFE083', '#F4B183', '#F0A3A3', '#C3ABDF',
  '#595959', '#1F5FA8', '#0B7A75', '#3F7D2A', '#8A6100', '#B8561A', '#B3261E', '#6B3FA0'];
const hues = ['Grey', 'Blue', 'Teal', 'Green', 'Yellow', 'Orange', 'Red', 'Purple'], strengths = ['Light', 'Medium', 'Dark'];

const part = (name, tag = 'div') => { const e = document.createElement(tag); e.className = name; e.hidden = true; if (tag === 'button') e.tabIndex = -1; layer.append(e); return e; };
const block = part('block'), seam = part('seam'), line = part('line'), rail = part('rail'), corner = part('round corner', 'button'), plus = part('round plus', 'button'), stretch = part('grip square stretch');
const frame = part('frame'), veils = Array.from({ length: 4 }, () => part('veil')), size = part('size'), bar = part('bar');
const sides = ['nw', 'n', 'ne', 'e', 'se', 's', 'sw', 'w'], grips = sides.map(side => { const e = part('grip ' + side); e.dataset.side = side; e.style.cursor = side + '-resize'; return e; });
corner.innerHTML = icons.all; corner.title = 'Select table'; plus.innerHTML = icons.plus;

/** Lays a part of the tools at a place of the document. */
function put(e, x, y, w = null, h = null) {
  e.style.left = x + 'px'; e.style.top = y + 'px';
  if (w !== null) e.style.width = Math.max(0, w) + 'px';
  if (h !== null) e.style.height = Math.max(0, h) + 'px';
  e.hidden = false;
}
const onPage = box => ({ left: box.left + scrollX, top: box.top + scrollY, right: box.right + scrollX, bottom: box.bottom + scrollY, width: box.width, height: box.height });

/* ---------- What the pointer is at ---------- */

let at = null, grip = null, triple = false; // the part of a table under the pointer, a drag that is going on, and a triple click, whose selection ends in the next cell
const measured = new WeakMap();
let turn = 0;
function measure(table) {
  let known = measured.get(table);
  if (known?.turn !== turn) { const now = tables.layout(table); measured.set(table, known = { turn, now, ...tables.edges(table, now) }); }
  return { ...known, box: table.getBoundingClientRect() };
}

/** The table at a point, or the one whose edge is close. */
function tableNear(x, y) {
  for (const [dx, dy] of [[0, 0], [gutter, 0], [-gutter, 0], [0, over], [gutter, over + 10], [-gutter, over + 10], [0, -12], [-12, -12], [12, -12]]) {
    const found = document.elementsFromPoint(x + dx, y + dy).find(n => editor.contains(n))?.closest('table');
    if (found && editor.contains(found)) return found;
  }
  return null;
}
/** The email that is answered, and a signature, are often built of tables nobody means to change. They show their handles once the caret is in one. */
function idle(table) {
  const cell = cellOf(getSelection().anchorNode);
  if (cell && table.contains(cell)) return false;
  if (table.closest('[data-signature]')) return true;
  const quote = editor.querySelector(host.quote);
  return !!quote && (quote.contains(table) || !!(quote.compareDocumentPosition(table) & Node.DOCUMENT_POSITION_FOLLOWING));
}
function look(x, y) {
  const table = tableNear(x, y);
  if (!table || idle(table)) return null;
  const { box, xs, ys, right, now } = measure(table), across = right ? box.right - x : x - box.left, down = y - box.top;
  const near = (list, v, reach) => { let best = -1; list.forEach((p, i) => { if (Math.abs(p - v) <= reach && (best < 0 || Math.abs(p - v) < Math.abs(list[best] - v))) best = i; }); return best; };
  const inside = (list, v) => Math.max(0, Math.min(list.length - 2, list.findLastIndex(p => p <= v)));
  if (across < -1 && across > -gutter && down > -over && down < box.height + over) {
    const seam = near(ys, down, 8);
    return seam >= 0 ? { table, kind: 'addRow', seam } : { table, kind: 'row', index: inside(ys, down) };
  }
  if (down < -1 && down > -over && across > -over && across < box.width + over) {
    const seam = near(xs, across, 10);
    return seam >= 0 ? { table, kind: 'addColumn', seam } : { table, kind: 'column', index: inside(xs, across) };
  }
  if (across < 0 || down < 0 || across > box.width + 4 || down > box.height + 4) return { table, kind: 'near' };
  const r = inside(ys, down), c = inside(xs, across), v = near(xs, across, 3.5), h = near(ys, down, 3);
  if (v > 0 && (v === xs.length - 1 || now.map[r]?.[v - 1] !== now.map[r]?.[v])) return { table, kind: 'columnLine', seam: v };
  if (h > 0 && (h === ys.length - 1 || now.map[h - 1]?.[c] !== now.map[h]?.[c])) return { table, kind: 'rowLine', seam: h };
  return { table, kind: 'inside' };
}

document.addEventListener('pointermove', e => {
  if (grip || e.buttons) return;
  if (!layer.contains(e.target)) at = look(e.clientX, e.clientY);
  soon();
});
root.addEventListener('mouseleave', () => { if (!grip) { at = null; soon(); } });
/** Writing puts the tools away until the pointer moves again. */
export function hush() { if (!grip && at) { at = null; soon(); } }

/* ---------- Drawing ---------- */

let due = 0;
export const soon = () => { due ||= requestAnimationFrame(draw); };
export function changed() { turn++; soon(); }
new ResizeObserver(changed).observe(editor);
addEventListener('scroll', soon, { passive: true });

/** The picture that is selected, and nothing else with it. */
export function picture() {
  const s = getSelection();
  if (!s.rangeCount || s.isCollapsed) return null;
  const r = s.getRangeAt(0), only = r.startContainer === r.endContainer && r.endOffset === r.startOffset + 1 ? r.startContainer.childNodes?.[r.startOffset] : null;
  return only?.tagName === 'IMG' && editor.contains(only) ? only : null;
}
export function pick(img) {
  const r = document.createRange();
  r.selectNode(img);
  getSelection().removeAllRanges(); getSelection().addRange(r);
}

function draw() {
  due = 0;
  if (cropping && !cropping.img.isConnected) cropping = null;
  const img = cropping?.img ?? picture(), cells = img || triple ? null : tables.chosen();
  for (const e of [block, seam, line, rail, corner, plus, stretch, frame, size, ...veils, ...grips]) e.hidden = true;
  root.classList.toggle('held', !!cells || !!img); // the tools show what is chosen, and the browser's own tint would change the colours of a picture
  if (cells) {
    const { box, xs, ys, right } = measure(cells.table), all = onPage(box), from = xs[cells.c1], to = xs[cells.c2 + 1];
    put(block, right ? all.right - to : all.left + from, all.top + ys[cells.r1], to - from, ys[cells.r2 + 1] - ys[cells.r1]);
  }
  if (at && !at.table.isConnected) at = null;
  const own = cellOf(getSelection().anchorNode), table = grip?.table ?? at?.table;
  if (table && !cropping) handles(table);
  if (img) framing(img);
  if (cropping) showBar('crop', img.getBoundingClientRect(), false);
  else if (img && !grip) showBar('picture', img.getBoundingClientRect(), false);
  else if (!grip && (cells || (own && at && at.table === tables.tableOf(own)))) { const t = cells?.table ?? tables.tableOf(own); showBar('table', t.getBoundingClientRect(), rtl(t)); }
  else hideBar();
}

function handles(table) {
  const { box, xs, ys, right } = measure(table), all = onPage(box), x = s => right ? all.right - s : all.left + s, rooms = root.clientWidth;
  put(corner, Math.min(Math.max(2, right ? all.right + 4 : all.left - 24), rooms - 22), Math.max(2, all.top - 23));
  put(stretch, right ? all.left - 1 : all.right + 1, all.bottom + 1); stretch.style.cursor = right ? 'nesw-resize' : 'nwse-resize';
  if (grip?.kind === 'columnLine') { put(seam, x(xs[grip.seam]) - 1, all.top, 2, all.height); return; }
  if (grip?.kind === 'rowLine') { put(seam, all.left, all.top + ys[grip.seam] - 1, all.width, 2); return; }
  if (grip || !at) return;
  if (at.kind === 'columnLine') { line.className = 'line across'; put(line, x(xs[at.seam]) - 4, all.top, 8, all.height); }
  else if (at.kind === 'rowLine') { line.className = 'line down'; put(line, all.left, all.top + ys[at.seam] - 3.5, all.width, 7); }
  else if (at.kind === 'addRow' || at.kind === 'addColumn') {
    const row = at.kind === 'addRow';
    plus.title = row ? 'Insert row' : 'Insert column';
    if (row) { put(seam, all.left, all.top + ys[at.seam] - 1, all.width, 2); put(plus, Math.min(Math.max(1, right ? all.right + 3 : all.left - 23), rooms - 21), all.top + ys[at.seam] - 10); }
    else { put(seam, x(xs[at.seam]) - 1, all.top, 2, all.height); put(plus, Math.min(Math.max(1, x(xs[at.seam]) - 10), rooms - 21), Math.max(1, all.top - 22)); }
  }
  else if (at.kind === 'row') put(rail, right ? all.right + 1 : Math.max(0, all.left - gutter), all.top + ys[at.index], gutter - 1, ys[at.index + 1] - ys[at.index]);
  else if (at.kind === 'column') { const from = xs[at.index], to = xs[at.index + 1]; put(rail, right ? all.right - to : all.left + from, all.top - over, to - from, over - 1); }
}

function framing(img) {
  const all = onPage(img.getBoundingClientRect()), c = cropping;
  const box = c ? { left: all.left + c.l * all.width, top: all.top + c.t * all.height, right: all.right - c.r * all.width, bottom: all.bottom - c.b * all.height } : all;
  box.width = box.right - box.left; box.height = box.bottom - box.top;
  if (c) {
    put(veils[0], all.left, all.top, all.width, box.top - all.top); put(veils[1], all.left, box.bottom, all.width, all.bottom - box.bottom);
    put(veils[2], all.left, box.top, box.left - all.left, box.height); put(veils[3], box.right, box.top, all.right - box.right, box.height);
  }
  put(frame, box.left, box.top, box.width, box.height);
  for (const g of grips) {
    const s = g.dataset.side, middle = s.length === 1;
    if (middle && (s === 'n' || s === 's' ? box.width : box.height) < 44) continue; // no room between the corners
    put(g, s.includes('w') ? box.left : s.includes('e') ? box.right : box.left + box.width / 2, s.includes('n') ? box.top : s.includes('s') ? box.bottom : box.top + box.height / 2);
  }
  if (grip?.kind === 'picture' || grip?.kind === 'crop') { size.textContent = Math.round(box.width) + ' × ' + Math.round(box.height); put(size, box.left + 8, box.top + 8); }
}

/* ---------- The bar ---------- */

let shown = '', sheet = '';
export const closeSheet = () => { const was = sheet; sheet = ''; shown = ''; if (was) soon(); return !!was; };
function hideBar() { bar.hidden = true; shown = ''; sheet = ''; }

function button(title, look, run, text = '', on = false) {
  const b = document.createElement('button');
  b.tabIndex = -1; b.innerHTML = look; b.title = title; b.className = on ? 'on' : '';
  if (text) b.append(text);
  b.addEventListener('click', run);
  return b;
}
const does = (name, value) => () => { host.exec(name, value); };
const gap = () => document.createElement('i');

function showBar(kind, box, right) {
  const span = kind === 'table' ? tables.span() : null, merged = tables.isMerged(span), place = kind === 'picture' ? placeOf(picture()) : '', colour = span ? tint(span) : '';
  const key = [kind, sheet, merged, span?.cells.length > 1, span?.kind, place, colour].join();
  if (key !== shown) {
    shown = key;
    bar.replaceChildren(...(kind === 'crop' ? cropTools() : kind === 'picture' ? pictureTools(place) : tableTools(span, merged, colour)));
  }
  bar.hidden = false;
  // Below what it belongs to, and never out of sight.
  const { offsetWidth: w, offsetHeight: h } = bar, x = right ? box.right - w : box.left, y = box.bottom + (kind === 'table' ? 12 : 14);
  bar.style.left = Math.max(8, Math.min(x, root.clientWidth - w - 8)) + 'px';
  bar.style.top = Math.max(8, Math.min(y, innerHeight - h - 8)) + 'px';
  const open = bar.querySelector('.sheet');
  if (open) open.className = open.className.replace(/ (over|under)/, '') + (parseFloat(bar.style.top) > open.offsetHeight + 14 ? ' over' : ' under');
}
const tint = span => { const all = new Set(span.cells.map(c => c.style.backgroundColor)); return all.size === 1 ? [...all][0] : ''; };

function tableTools(span, merged, colour) {
  const toggle = name => () => { sheet = sheet === name ? '' : name; shown = ''; soon(); };
  const tools = [button('Cell shading', icons.shade + icons.down, toggle('shade'), '', sheet === 'shade')];
  if (span?.cells.length > 1) tools.push(button('Merge cells', icons.merge, does('mergeCells')));
  if (merged) tools.push(button('Split cell', icons.split, does('splitCell')));
  tools.push(button('Make columns equally wide', icons.even, does('evenColumns')), gap(), button('Delete', icons.bin + icons.down, toggle('delete'), '', sheet === 'delete'));
  if (sheet === 'shade') {
    const box = document.createElement('div'), grid = document.createElement('div');
    box.className = 'sheet over'; grid.className = 'tints';
    tints.forEach((t, i) => { const b = button(strengths[Math.floor(i / 8)] + ' ' + hues[i % 8].toLowerCase(), '', () => { sheet = ''; does('cellShade', t)(); }, '', rgb(t) === colour); b.style.setProperty('--tint', t); grid.append(b); });
    const none = button('No shading', '', () => { sheet = ''; does('cellShade', '')(); }, 'No shading', !colour); none.classList.add('wide');
    box.append(grid, none); tools.push(box);
  }
  if (sheet === 'delete') {
    const box = document.createElement('div'), many = span && span.r1 !== span.r2, wide = span && span.c1 !== span.c2;
    box.className = 'sheet list over';
    for (const [text, name] of [[many ? 'Delete rows' : 'Delete row', 'deleteRow'], [wide ? 'Delete columns' : 'Delete column', 'deleteColumn'], ['Delete table', 'deleteTable']]) box.append(button(text, '', () => { sheet = ''; does(name)(); }, text));
    tools.push(box);
  }
  return tools;
}
const rgb = hex => 'rgb(' + [1, 3, 5].map(i => parseInt(hex.slice(i, i + 2), 16)).join(', ') + ')';

const pictureTools = place => [
  button('Crop', icons.crop, does('cropPicture'), 'Crop'), gap(),
  button('In line with the text', icons.inline, does('placePicture', 'inline'), '', place === 'inline'), button('On the left, text beside it', icons.left, does('placePicture', 'left'), '', place === 'left'),
  button('On the right, text beside it', icons.right, does('placePicture', 'right'), '', place === 'right'), button('Centred on a line of its own', icons.center, does('placePicture', 'center'), '', place === 'center'), gap(),
  button('Original size', icons.original, does('sizePicture', 'original'))];
const cropTools = () => [button('Crop  Enter', icons.check, applyCrop, 'Crop'), button('Cancel  Esc', icons.cross, () => { cropping = null; host.tell(); soon(); }, 'Cancel')];

// A press on a tool must not take the caret out of the text.
layer.addEventListener('mousedown', e => e.preventDefault());

/* ---------- Pictures ---------- */

let cropping = null; // the picture, and what is cut from each side as a share of it
export const isCropping = () => !!cropping;
export const isHeld = () => !!cropping || !!sheet || !!picture() || !!tables.chosen();
/** Esc lets go of one thing at a time. False when there was nothing. */
export function release() {
  if (cropping) cropping = null;
  else if (closeSheet()) return true;
  else if (picture() || tables.chosen()) { const cell = tables.chosen()?.cells[0]; if (cell) caretStart(cell); else getSelection().collapseToEnd(); }
  else return false;
  host.tell(); soon();
  return true;
}

const room = img => {
  let box = img.parentElement;
  while (box !== editor && getComputedStyle(box).display.startsWith('inline')) box = box.parentElement;
  const style = getComputedStyle(box);
  return Math.max(24, box.clientWidth - parseFloat(style.paddingLeft) - parseFloat(style.paddingRight));
};
/** Width and height as attributes, the one form every mail program follows. */
export function setSize(img, width, height) {
  for (const name of ['width', 'height', 'max-width', 'max-height']) img.style.removeProperty(name);
  if (!img.getAttribute('style')?.trim()) img.removeAttribute('style');
  img.width = Math.max(1, Math.round(width)); img.height = Math.max(1, Math.round(height));
}
export function resizePicture(value) {
  const img = picture();
  if (!img?.naturalWidth) return;
  const width = Math.min(room(img), value === 'original' ? img.naturalWidth : img.naturalWidth * Number(value) / 100);
  if (width > 0) setSize(img, width, img.naturalHeight * width / img.naturalWidth);
}

const placeOf = img => {
  if (!img) return '';
  const side = img.style.float || (['left', 'right'].includes(img.align) ? img.align : '');
  if (side === 'left' || side === 'right') return side;
  const p = paragraphOf(img);
  return p && alone(img, p) && ['center', '-webkit-center'].includes(getComputedStyle(p).textAlign) ? 'center' : 'inline';
};
const alone = (img, p) => !p.textContent.trim() && p.querySelectorAll('img').length === 1;
export function placePicture(where) {
  const img = picture();
  if (!img) return;
  const was = placeOf(img);
  // Outlook goes by the attributes, everybody else by the style. Both say the same.
  for (const name of ['float', 'margin', 'margin-left', 'margin-right', 'margin-top', 'margin-bottom']) img.style.removeProperty(name);
  for (const name of ['align', 'hspace', 'vspace']) img.removeAttribute(name);
  if (where === 'left' || where === 'right') {
    img.setAttribute('align', where); img.setAttribute('hspace', '10'); img.setAttribute('vspace', '4');
    img.style.float = where; img.style.margin = where === 'left' ? '4px 14px 6px 0px' : '4px 0px 6px 14px';
  }
  if (!img.getAttribute('style')?.trim()) img.removeAttribute('style');
  let p = paragraphOf(img, true);
  if (where === 'center' && p) {
    if (!alone(img, p)) p = ownLine(img, p);
    p.removeAttribute('align'); p.style.textAlign = 'center';
  } else if (was === 'center' && p) { p.style.textAlign = rtl(p) ? 'right' : ''; if (!p.getAttribute('style')) p.removeAttribute('style'); }
  pick(img);
}
/** Gives a picture in the middle of a text a line of its own, with the words before and after it on theirs. */
function ownLine(img, p) {
  let top = img;
  while (top.parentNode !== p) top = top.parentNode;
  const line = p.tagName === 'LI' ? make('div') : p.cloneNode(false), after = p.tagName === 'LI' ? make('div') : p.cloneNode(false);
  line.removeAttribute('id'); after.removeAttribute('id');
  while (top.nextSibling) after.append(top.nextSibling);
  line.append(top);
  if (p.tagName === 'LI') p.append(line, after); else p.after(line, after);
  if (isBlank(after)) after.remove();
  if (p.tagName !== 'LI' && isBlank(p)) p.remove();
  return line;
}

export function startCrop() {
  const img = picture();
  if (!img?.naturalWidth) return;
  cropping = { img, l: 0, t: 0, r: 0, b: 0 };
  soon();
}
const cuts = new Map();
let ticket = 0;
/** The host cuts the picture itself, so what is cut away isn't in the message any more. */
export function applyCrop() {
  const c = cropping;
  cropping = null;
  if (c && c.l + c.t + c.r + c.b > 0.001) { cuts.set(++ticket, c); host.post({ type: 'crop', href: c.img.getAttribute('src'), ticket, crop: [c.l, c.t, 1 - c.l - c.r, 1 - c.t - c.b] }); }
  host.tell(); soon();
}
export function cropped(id, address) {
  const c = cuts.get(id);
  cuts.delete(id);
  if (!c?.img.isConnected || !address) return false;
  const box = c.img.getBoundingClientRect(), width = box.width * (1 - c.l - c.r), height = box.height * (1 - c.t - c.b);
  history.step(() => { c.img.src = address; setSize(c.img, width, height); pick(c.img); });
  changed(); host.tell();
  return true;
}

document.addEventListener('click', e => {
  if (e.target.tagName === 'IMG' && editor.contains(e.target) && !cropping && !e.shiftKey) { pick(e.target); host.tell(); }
  else if (cropping && !layer.contains(e.target) && e.target !== cropping.img) { cropping = null; host.tell(); soon(); }
});
document.addEventListener('contextmenu', e => { if (e.target.tagName === 'IMG' && editor.contains(e.target)) pick(e.target); }, true);
document.addEventListener('mousedown', e => {
  triple = e.detail >= 3;
  if (!layer.contains(e.target)) closeSheet();
});
document.addEventListener('mouseup', () => {
  if (!triple) return;
  triple = false;
  // Three clicks choose a paragraph. In a cell the browser lets that end in the next one.
  const s = getSelection(), own = cellOf(s.anchorNode), next = cellOf(s.focusNode);
  if (own && next !== own && s.focusOffset === 0) s.setBaseAndExtent(s.anchorNode, s.anchorOffset, own, own.childNodes.length);
  soon();
});

/* ---------- Dragging ---------- */

/** @param move Gets the way from the start, in pixels to the right and down. */
function drag(e, state, move, end = () => { }) {
  if (e.button !== 0) return;
  e.preventDefault();
  e.target.setPointerCapture(e.pointerId);
  history.cut();
  grip = state;
  const from = [e.clientX, e.clientY + scrollY], target = e.target;
  const moved = m => { move(m.clientX - from[0], m.clientY + scrollY - from[1]); changed(); };
  const stop = m => {
    target.removeEventListener('pointermove', moved); target.removeEventListener('pointerup', stop); target.removeEventListener('pointercancel', stop);
    grip = null; end(); history.cut(); changed(); host.tell();
  };
  target.addEventListener('pointermove', moved); target.addEventListener('pointerup', stop); target.addEventListener('pointercancel', stop);
  soon();
}

line.addEventListener('pointerdown', e => {
  if (!at) return;
  const { table, kind, seam: s } = at, { ys, right, now } = measure(table), whole = table.getBoundingClientRect().width;
  if (kind === 'rowLine') { const start = ys[s] - ys[s - 1]; drag(e, { table, kind, seam: s }, (_, dy) => tables.setHeight(now.rows[s - 1], Math.max(8, start + dy))); return; }
  const widths = tables.columnWidths(table), last = s === widths.length, most = tables.roomFor(table);
  drag(e, { table, kind, seam: s }, dx => {
    const by = right ? -dx : dx, next = [...widths];
    if (last) { next[s - 1] = Math.max(least, Math.min(widths[s - 1] + by, widths[s - 1] + Math.max(0, most - whole))); tables.setWidths(table, next, whole + next[s - 1] - widths[s - 1], true); return; }
    const pair = widths[s - 1] + widths[s];
    next[s - 1] = Math.max(Math.min(least, pair / 2), Math.min(widths[s - 1] + by, pair - Math.min(least, pair / 2))); next[s] = pair - next[s - 1];
    tables.setWidths(table, next, whole, true);
  });
});
stretch.addEventListener('pointerdown', e => {
  const table = at?.table;
  if (!table) return;
  const { ys, right, now } = measure(table), widths = tables.columnWidths(table), { width, height } = table.getBoundingClientRect(), most = tables.roomFor(table), tall = ys.slice(1).map((y, i) => y - ys[i]);
  let high = false;
  drag(e, { table, kind: 'stretch' }, (dx, dy) => {
    tables.setWidths(table, widths, Math.max(widths.length * least, Math.min(width + (right ? -dx : dx), Math.max(most, width))), true);
    high ||= Math.abs(dy) > 6; // a hand that only makes the table wider is never quite level
    if (high) now.rows.forEach((row, i) => tables.setHeight(row, tall[i] * Math.max(0.1, (height + dy) / height)));
  });
});
rail.addEventListener('pointerdown', e => {
  if (!at || e.button !== 0) return;
  const { table, kind, index } = at, { box, xs, ys, right } = measure(table), from = [e.clientX, e.clientY];
  editor.focus({ preventScroll: true });
  tables.chooseLines(table, kind, index);
  drag(e, { table, kind: 'choose' }, (dx, dy) => {
    const v = kind === 'row' ? from[1] + dy - box.top : right ? box.right - from[0] - dx : from[0] + dx - box.left, list = kind === 'row' ? ys : xs;
    const to = Math.max(0, Math.min(list.length - 2, list.findLastIndex(p => p <= v)));
    tables.chooseLines(table, kind, index, to);
  });
});
corner.addEventListener('click', () => { if (at) { editor.focus({ preventScroll: true }); tables.chooseLines(at.table, 'table'); host.tell(); soon(); } });
plus.addEventListener('click', () => {
  if (!at) return;
  const { table, kind, seam: s } = at;
  editor.focus({ preventScroll: true });
  history.step(() => { const made = kind === 'addRow' ? tables.insertRowAt(table, s) : tables.insertColumnAt(table, s); if (made) caretStart(made); });
  at = null; changed(); host.tell();
});
for (const g of grips) g.addEventListener('pointerdown', e => {
  const side = g.dataset.side;
  if (cropping) {
    const c = cropping, was = { ...c }, box = c.img.getBoundingClientRect(), least = v => Math.min(0.5, 12 / v), held = (v, other, whole) => Math.max(0, Math.min(v, 1 - other - least(whole)));
    drag(e, { kind: 'crop' }, (dx, dy) => {
      if (side.includes('w')) c.l = held(was.l + dx / box.width, was.r, box.width);
      if (side.includes('e')) c.r = held(was.r - dx / box.width, was.l, box.width);
      if (side.includes('n')) c.t = held(was.t + dy / box.height, was.b, box.height);
      if (side.includes('s')) c.b = held(was.b - dy / box.height, was.t, box.height);
    });
    return;
  }
  const img = picture();
  if (!img) return;
  const { width, height } = img.getBoundingClientRect(), most = Math.max(width, room(img));
  drag(e, { kind: 'picture' }, (dx, dy) => {
    let w = width + (side.includes('w') ? -dx : side.includes('e') ? dx : 0), h = height + (side.includes('n') ? -dy : side.includes('s') ? dy : 0);
    if (side.length === 2) { const scale = Math.max(w / width, h / height); w = width * scale; h = height * scale; } // a corner keeps the shape
    const fit = Math.min(1, most / w);
    if (side.length === 2) { w *= fit; h *= fit; } else w = Math.min(w, most);
    const small = side.length === 2 ? Math.max(1, 12 / Math.min(w, h)) : 1;
    setSize(img, Math.max(12, w * small), Math.max(12, h * small));
  });
});

/** The colours of the window the draft is open in. */
export function tones(next) { for (const [name, value] of Object.entries(next ?? {})) root.style.setProperty('--' + name.toLowerCase(), value); }
export function start(link) { host = link; }
export function reset() { at = grip = cropping = null; sheet = shown = ''; cuts.clear(); changed(); }
