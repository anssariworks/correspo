// Table edits that respect merged cells. Every operation works from a map of which cell really covers each position.
import { caret, caretStart, cellOf, editor, fill, isBlank, leafAt, make, paragraphOf, range, rtl } from './dom.js';

const border = 'border: 1px solid #7F7F7F; padding: 0px 5.4pt; vertical-align: top;';

export function create(rows, columns, right) {
  const table = make('table', 'border-collapse: collapse; width: 100%;');
  table.border = 1; table.cellSpacing = 0; table.cellPadding = 0;
  if (right) table.dir = 'rtl';
  const body = table.createTBody(), width = Math.round(10000 / columns) / 100;
  for (let r = 0; r < rows; r++) {
    const row = body.insertRow();
    for (let c = 0; c < columns; c++) { const cell = row.insertCell(); cell.style.cssText = `width: ${width}%; ${border}`; fill(cell); }
  }
  return table;
}

export const tableOf = cell => { const t = cell?.closest('table'); return t && editor.contains(t) ? t : null; };

export function layout(table) {
  const rows = [...table.rows], map = rows.map(() => []), cells = new Map();
  rows.forEach((row, r) => {
    let c = 0;
    for (const cell of row.cells) {
      while (map[r][c]) c++;
      const height = Math.min(cell.rowSpan || rows.length, rows.length - r), width = cell.colSpan;
      for (let y = 0; y < height; y++) for (let x = 0; x < width; x++) map[r + y][c + x] ??= cell;
      cells.set(cell, { r, c, height, width });
      c += width;
    }
  });
  return { rows, map, cells };
}

function emptyLike(cell) {
  const made = cell.cloneNode(false);
  for (const name of ['rowspan', 'colspan', 'id', 'height']) made.removeAttribute(name);
  return fill(made);
}

/** A new row above or below this cell, made like the row the cell is in. Returns its first cell. */
export function addRow(cell, above = false) {
  const table = tableOf(cell);
  if (!table) return null;
  const own = layout(table).cells.get(cell);
  return insertRow(table, above ? own.r : own.r + own.height - 1, above);
}
function insertRow(table, like, above) {
  const { rows, map, cells } = layout(table), seam = above ? like : like + 1, row = rows[like].cloneNode(false), grown = new Set();
  for (let c = 0; c < map[like].length;) {
    const beside = map[like][c], place = beside && cells.get(beside);
    if (!place) { c++; continue; }
    if (place.r < seam && place.r + place.height > seam) { if (!grown.has(beside)) beside.rowSpan = place.height + 1; grown.add(beside); }
    else { const made = emptyLike(beside); if (place.width > 1) made.colSpan = place.width; row.append(made); }
    c = Math.max(c + 1, place.c + place.width);
  }
  if (above) rows[like].before(row); else rows[like].after(row);
  return row.cells[0] ?? null;
}

/** A new column before or after this cell, as wide as the one the cell is in. Returns the new cell in the same row. */
export function addColumn(cell, before = false) {
  const table = tableOf(cell);
  if (!table) return null;
  const own = layout(table).cells.get(cell);
  return insertColumn(table, before ? own.c : own.c + own.width - 1, before, own.r) ?? cell;
}
function insertColumn(table, like, before, line) {
  const { map, cells } = layout(table), seam = before ? like : like + 1, widths = columnWidths(table), column = plainColumns(table)?.[like];
  let made = null;
  for (const beside of new Set(map.map(l => l[like]).filter(Boolean))) {
    const place = cells.get(beside);
    if (place.c < seam && place.c + place.width > seam) { beside.colSpan = place.width + 1; continue; }
    const next = emptyLike(beside);
    if (place.height > 1) next.rowSpan = place.height;
    if (before) beside.before(next); else beside.after(next);
    if (place.r <= line && place.r + place.height > line) made = next;
  }
  if (before) column?.before(column.cloneNode(false)); else column?.after(column.cloneNode(false));
  // The new column takes its share of the room. A table as wide as the text stays so, and one of its own width grows until it is.
  const whole = widths.reduce((a, b) => a + b, 0);
  widths.splice(seam, 0, widths[like]);
  if (sized(table)) setWidths(table, widths, relative(table) ? whole : Math.min(whole + widths[like], Math.max(whole, roomFor(table))), table.style.tableLayout === 'fixed');
  return made;
}
/** A row or a column beside the chosen cells: above, below, before or after. Returns the new cell the caret goes to. */
export function extend(side) {
  const at = span();
  if (!at) return null;
  if (side === 'above' || side === 'below') {
    const first = insertRow(at.table, side === 'above' ? at.r1 : at.r2, side === 'above');
    return first && (layout(at.table).map[first.parentNode.rowIndex]?.[at.c1] ?? first); // in the column the caret was in
  }
  return side === 'before' ? insertColumn(at.table, at.c1, true, at.r1) : insertColumn(at.table, at.c2, false, at.r1);
}
/** At a line between two rows or columns, counted from the first edge of the table. */
export const insertRowAt = (table, line) => line === 0 ? insertRow(table, 0, true) : insertRow(table, line - 1, false);
export const insertColumnAt = (table, line) => line === 0 ? insertColumn(table, 0, true, 0) : insertColumn(table, line - 1, false, 0);

/* ---------- Measures ---------- */

/** A table without any width takes what its words need, and nothing here changes that until a line is dragged. */
const sized = table => !!(table.style.width || table.getAttribute('width')) || [...table.rows].some(row => [...row.cells].some(c => c.style.width || c.getAttribute('width')));
const relative = table => /%\s*$/.test(table.style.width || table.getAttribute('width') || '');
/** How wide a table can be where this one stands. */
export function roomFor(table) {
  const box = table.parentElement, style = getComputedStyle(box);
  return Math.max(40, box.clientWidth - parseFloat(style.paddingLeft) - parseFloat(style.paddingRight));
}
/** Where every line between two columns is, from the edge the table's text starts at, and every line between two rows from its top. */
export function edges(table, now = layout(table)) {
  const box = table.getBoundingClientRect(), right = rtl(table), count = Math.max(1, ...now.map.map(l => l.length));
  const xs = new Array(count + 1).fill(null), from = r => right ? box.right - r.right : r.left - box.left, to = r => right ? box.right - r.left : r.right - box.left;
  for (const [cell, place] of now.cells) { const own = cell.getBoundingClientRect(); xs[place.c] ??= from(own); xs[place.c + place.width] ??= to(own); }
  xs[0] ??= 0; xs[count] ??= box.width;
  for (let i = 1; i < count; i++) if (xs[i] === null) { let next = i; while (xs[next] === null) next++; const step = (xs[next] - xs[i - 1]) / (next - i + 1); for (let k = i; k < next; k++) xs[k] = xs[k - 1] + step; }
  const ys = now.rows.map(row => row.getBoundingClientRect().top - box.top);
  ys.push((now.rows.at(-1)?.getBoundingClientRect().bottom ?? box.bottom) - box.top);
  return { xs, ys, right, box };
}
export function columnWidths(table) { const { xs } = edges(table); return xs.slice(1).map((x, i) => Math.max(1, x - xs[i])); }

/**
 * Writes the widths down in shares of the table, which mean the same in every program, whatever room its cells keep around their text.
 * @param exact The columns are as wide as they were dragged, even where a long word would ask for more.
 */
export function setWidths(table, widths, total, exact) {
  const sum = widths.reduce((a, b) => a + b, 0), share = v => Math.round(v / sum * 10000) / 100 + '%', plain = v => Math.max(1, Math.round(parseFloat(v))) + '%', { cells, map } = layout(table);
  for (const [cell, place] of cells) {
    const own = share(widths.slice(place.c, place.c + place.width).reduce((a, b) => a + b, 0));
    if (cell.style.width !== own) cell.style.width = own;
    if (cell.getAttribute('width') !== plain(own)) cell.setAttribute('width', plain(own)); // whole numbers are all an attribute can say everywhere
  }
  const count = Math.max(...map.map(l => l.length));
  let columns = plainColumns(table);
  if (columns?.length !== count) {
    for (const old of table.querySelectorAll(':scope > colgroup, :scope > col')) old.remove();
    columns = null;
  }
  if (!columns && exact) { // the first row may hold merged cells, and then only these say how wide each column is
    const group = make('colgroup');
    columns = widths.map(() => make('col'));
    group.append(...columns);
    if (table.caption) table.caption.after(group); else table.prepend(group);
  }
  columns?.forEach((c, i) => { c.style.width = share(widths[i]); c.removeAttribute('width'); });
  if (exact && table.style.tableLayout !== 'fixed') table.style.tableLayout = 'fixed';
  const whole = Math.round(total);
  if (relative(table) && Math.abs(whole - table.getBoundingClientRect().width) < 1.5) return;
  if (whole >= Math.floor(roomFor(table)) - 1) { table.style.width = '100%'; table.setAttribute('width', '100%'); }
  else { table.style.width = whole + 'px'; table.setAttribute('width', whole); }
}
/** The height of a row. Its text always fits, so a row never gets lower than that. */
export function setHeight(row, height) {
  const own = Math.max(0, Math.round(height)) + 'px';
  row.removeAttribute('height');
  for (const cell of row.cells) if (cell.rowSpan === 1) { cell.style.height = ''; cell.removeAttribute('height'); }
  if (row.style.height !== own) row.style.height = own;
}
/** Makes the chosen columns equally wide, or all of them. */
export function evenColumns() {
  const at = span();
  if (!at) return;
  const widths = columnWidths(at.table), whole = widths.reduce((a, b) => a + b, 0), all = at.c1 === at.c2;
  const [from, to] = all ? [0, widths.length - 1] : [at.c1, at.c2], each = widths.slice(from, to + 1).reduce((a, b) => a + b, 0) / (to - from + 1);
  setWidths(at.table, widths.map((w, i) => i >= from && i <= to ? each : w), whole, true);
}

/* ---------- Chosen cells ---------- */

let single = null; // one cell chosen as a cell, by its row, its column or the corner of the table, and the selection that stands for it
const same = at => { const s = getSelection(); return at.anchor === s.anchorNode && at.from === s.anchorOffset && at.focus === s.focusNode && at.to === s.focusOffset; };

/** The block of cells between two cells, grown until no merged cell is cut. */
function blockOf(table, a, b) {
  const { rows, map, cells } = layout(table), p = cells.get(a), q = cells.get(b);
  if (!p || !q) return null;
  let r1 = Math.min(p.r, q.r), c1 = Math.min(p.c, q.c), r2 = Math.max(p.r + p.height, q.r + q.height) - 1, c2 = Math.max(p.c + p.width, q.c + q.width) - 1;
  const inside = new Set();
  for (let again = true; again;) {
    again = false; inside.clear();
    for (let r = r1; r <= r2; r++) for (let c = c1; c <= c2; c++) {
      const cell = map[r][c], k = cells.get(cell);
      if (!k) continue;
      inside.add(cell);
      if (k.r < r1 || k.c < c1 || k.r + k.height - 1 > r2 || k.c + k.width - 1 > c2) {
        r1 = Math.min(r1, k.r); c1 = Math.min(c1, k.c); r2 = Math.max(r2, k.r + k.height - 1); c2 = Math.max(c2, k.c + k.width - 1); again = true;
      }
    }
  }
  const wide = c1 === 0 && c2 >= Math.max(...map.map(l => l.length)) - 1, tall = r1 === 0 && r2 === rows.length - 1;
  return { table, first: a, last: b, r1, c1, r2, c2, cells: [...inside], kind: wide && tall ? 'table' : wide ? 'rows' : tall ? 'columns' : 'cells' };
}
/** The cells the selection stands for: several cells of one table, or a whole table. Null for text inside one cell and for text around a table. */
export function chosen() {
  const s = getSelection();
  if (!s.rangeCount || s.isCollapsed || !editor.contains(s.anchorNode) || !editor.contains(s.focusNode)) return null;
  const r = s.getRangeAt(0), only = r.startContainer === r.endContainer && r.endOffset === r.startOffset + 1 ? r.startContainer.childNodes[r.startOffset] : null;
  if (only?.tagName === 'TABLE') { const all = only.querySelectorAll(':scope > * > tr > td, :scope > * > tr > th'); return all.length ? blockOf(only, all[0], all[all.length - 1]) : null; }
  for (let a = cellOf(s.anchorNode); a; a = cellOf(tableOf(a).parentNode)) for (let b = cellOf(s.focusNode); b; b = cellOf(tableOf(b).parentNode)) {
    if (tableOf(a) !== tableOf(b)) continue;
    return a !== b || (single?.cell === a && same(single)) ? blockOf(tableOf(a), a, b) : null;
  }
  return null;
}
/** Chooses all cells between these two. */
export function choose(a, b) {
  const s = getSelection();
  s.setBaseAndExtent(a, 0, b, b.childNodes.length);
  single = a === b ? { cell: a, anchor: s.anchorNode, from: s.anchorOffset, focus: s.focusNode, to: s.focusOffset } : null;
}
/** Chooses rows, columns or the whole table by their numbers. */
export function chooseLines(table, kind, from = 0, to = from) {
  const { map } = layout(table), wide = Math.max(...map.map(l => l.length)) - 1, tall = map.length - 1;
  const [r1, c1, r2, c2] = kind === 'row' ? [from, 0, to, wide] : kind === 'column' ? [0, from, tall, to] : [0, 0, tall, wide];
  const a = map[r1]?.[c1] ?? map[r1]?.find(Boolean), b = map[r2]?.[c2] ?? map[r2]?.findLast(Boolean);
  if (a && b) choose(a, b);
}
/** The chosen cells, or the one the caret is in. */
export function span() {
  const block = chosen();
  if (block) return block;
  const cell = cellOf(range().startContainer);
  return cell ? blockOf(tableOf(cell), cell, cell) : null;
}

/** Takes the text out of cells and leaves the cells. */
export function clear(block) {
  for (const cell of block.cells) {
    if (isBlank(cell) && !cell.querySelector('ul, ol')) continue;
    const line = paragraphOf(leafAt(cell, 0)), kept = line && line !== cell && cell.contains(line) && line.tagName !== 'LI' ? line.cloneNode(false) : null;
    cell.replaceChildren(...(kept ? [fill(kept)] : []));
    fill(cell);
  }
  choose(block.first, block.last);
}
/** Takes chosen rows, columns or the table itself away. A block in the middle of a table can't go without the table falling apart, so it is emptied. */
export function remove(block) {
  if (block.kind === 'table') deleteTable(block.table);
  else if (block.kind === 'rows') deleteRows(); else if (block.kind === 'columns') deleteColumns(); else clear(block);
}
/** The chosen cells as a table of their own, for the clipboard. */
export function copyOf(block) {
  const { map, cells } = layout(block.table), made = block.table.cloneNode(false), body = make('tbody'), lines = [];
  made.removeAttribute('id');
  for (let r = block.r1; r <= block.r2; r++) {
    const row = make('tr'), words = [];
    for (const cell of new Set(map[r].slice(block.c1, block.c2 + 1).filter(Boolean))) {
      const top = cells.get(cell).r === r;
      if (top) row.append(cell.cloneNode(true));
      words.push(top ? cell.innerText.trim().replace(/\s*\n\s*/g, ' ') : '');
    }
    body.append(row); lines.push(words.join('\t'));
  }
  made.append(body);
  return { html: made.outerHTML, text: lines.join('\r\n') };
}

/** One cell in place of the chosen ones, with everything that was in them. */
export function merge() {
  const block = chosen();
  if (!block || block.cells.length < 2) return;
  const { rows, map, cells } = layout(block.table), into = map[block.r1][block.c1];
  for (const cell of block.cells) {
    if (cell === into) continue;
    if (!isBlank(cell)) {
      if (isBlank(into)) into.replaceChildren(); else paragraphOf(leafAt(into, 0), true); // words without a line of their own would run into the next cell's
      paragraphOf(leafAt(cell, 0), true);
      into.append(...cell.childNodes);
    }
    cell.remove();
  }
  into.colSpan = block.c2 - block.c1 + 1;
  into.rowSpan = block.r2 - block.r1 + 1;
  // A row that has no cell of its own left has no height either, and some programs draw it as an empty one.
  for (let r = block.r2; r > block.r1; r--) {
    if (rows[r].cells.length) continue;
    for (const cell of new Set(map[r].filter(Boolean))) { const now = cells.get(cell); if (cell.isConnected && now.r < r && cell.rowSpan > 1) cell.rowSpan--; }
    rows[r].remove();
  }
  for (const name of ['rowspan', 'colspan']) if (into.getAttribute(name) === '1') into.removeAttribute(name);
  fill(into);
  choose(into, into);
}
/** Gives every place that a merged cell covers a cell of its own again. */
export function split() {
  const at = span();
  if (!at) return;
  for (const cell of at.cells) {
    const { rows, cells } = layout(at.table), place = cells.get(cell);
    if (place.width === 1 && place.height === 1) continue;
    const own = () => { const made = emptyLike(cell); made.style.width = ''; made.removeAttribute('width'); return made; };
    cell.removeAttribute('colspan'); cell.removeAttribute('rowspan');
    for (let x = 1; x < place.width; x++) cell.after(own());
    for (let y = 1; y < place.height; y++) {
      const row = rows[place.r + y], next = [...row.cells].find(c => cells.get(c)?.c > place.c), made = Array.from({ length: place.width }, own);
      if (next) next.before(...made); else row.append(...made);
    }
  }
  if (sized(at.table)) setWidths(at.table, columnWidths(at.table), at.table.getBoundingClientRect().width, at.table.style.tableLayout === 'fixed');
}
export const isMerged = block => !!block && block.cells.some(c => c.colSpan > 1 || c.rowSpan > 1);

/** The colour behind cells. An empty one takes it away. On a dark colour the text turns white, unless it has a colour of its own. */
export function shade(colour) {
  const at = span();
  if (!at) return;
  const dark = colour && luminance(colour) < 0.18;
  for (const cell of at.cells) {
    cell.style.background = '';
    cell.style.backgroundColor = colour || '';
    if (colour) cell.setAttribute('bgcolor', colour); else cell.removeAttribute('bgcolor');
    if (dark) cell.style.color = '#FFFFFF'; else if (/^(#fff(fff)?|white|rgb\(255, 255, 255\))$/i.test(cell.style.color)) cell.style.color = '';
    if (!cell.getAttribute('style')?.trim()) cell.removeAttribute('style');
  }
}
function luminance(colour) {
  const m = /^#(..)(..)(..)$/.exec(colour);
  if (!m) return 1;
  const [r, g, b] = m.slice(1).map(h => { const v = parseInt(h, 16) / 255; return v <= 0.03928 ? v / 12.92 : ((v + 0.055) / 1.055) ** 2.4; });
  return 0.2126 * r + 0.7152 * g + 0.0722 * b;
}

const plainColumns = table => { const all = [...table.querySelectorAll(':scope > colgroup > col, :scope > col')]; return all.length && all.every(c => c.span === 1) ? all : null; };

export function deleteRows() {
  const at = span();
  if (!at) return;
  for (let r = at.r2; r >= at.r1; r--) removeRow(at.table, r);
  finish(at.table, at.r1, at.c1);
}
function removeRow(table, r) {
  const { rows, map, cells } = layout(table);
  for (const cell of new Set(map[r].filter(Boolean))) {
    const place = cells.get(cell);
    if (place.height === 1) continue;
    cell.rowSpan = place.height - 1;
    if (place.r !== r) continue;
    // The merged cell starts here but continues below, so it moves down with its content.
    const next = [...rows[r + 1].cells].find(c => cells.get(c).c > place.c);
    if (next) next.before(cell); else rows[r + 1].append(cell);
  }
  const part = rows[r].parentNode;
  rows[r].remove();
  if (part !== table && !part.rows.length) part.remove();
}

export function deleteColumns() {
  const at = span();
  if (!at) return;
  const { table } = at, first = at.c1, end = at.c2 + 1, widths = columnWidths(table), whole = widths.reduce((a, b) => a + b, 0), columns = plainColumns(table);
  for (let c = end - 1; c >= first; c--) {
    const now = layout(table);
    for (const cell of new Set(now.map.map(line => line[c]).filter(Boolean))) {
      const { width } = now.cells.get(cell);
      if (width > 1) cell.colSpan = width - 1; else cell.remove();
    }
    columns?.[c]?.remove();
  }
  const left = widths.toSpliced(first, end - first);
  // The other columns keep their widths, and the table gets narrower. One as wide as the text gives them the room instead.
  if (left.length && sized(table) && table.querySelector('td, th')) setWidths(table, left, relative(table) ? whole : left.reduce((a, b) => a + b, 0), table.style.tableLayout === 'fixed');
  finish(table, at.r1, first);
}

function finish(table, r, c) {
  if (!table.querySelector('td, th')) { deleteTable(table); return; }
  const { map } = layout(table), line = map[Math.min(r, map.length - 1)];
  caretStart(line[Math.min(c, line.length - 1)] ?? table.querySelector('td, th'));
}

export function deleteTable(table = tableOf(cellOf(range().startContainer))) {
  if (!table) return;
  const line = fill(make('div'));
  const after = table.nextElementSibling;
  if (after && !after.matches('table, hr')) { table.remove(); caretStart(after); return; }
  table.replaceWith(line);
  caretStart(line);
}

/** Tab moves on and adds a row after the last cell. Returns false when Shift+Tab has nowhere to go. */
export function step(cell, back) {
  const all = [...tableOf(cell).rows].flatMap(r => [...r.cells]), next = all[all.indexOf(cell) + (back ? -1 : 1)] ?? (back ? null : addRow(cell));
  if (!next) return false;
  if (isBlank(next)) caretStart(next);
  else { getSelection().selectAllChildren(next); if (!getSelection().toString()) caret(next, 0); }
  return true;
}
