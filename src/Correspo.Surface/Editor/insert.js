// Puts prepared content at the caret without rewriting it. execCommand('insertHTML') would strip and re-inline styles, which ruins pasted tables.
import { caret, caretEnd, caretLeaf, caretStart, editor, fill, holdsBlocks, isBlank, isBlock, isList, make, paragraphOf, range, spacer } from './dom.js';
import { chosen, clear } from './tables.js';

let prefix = '', own = null;
const encode = id => encodeURIComponent(id).replace(/[!'()*]/g, c => '%' + c.charCodeAt(0).toString(16).toUpperCase());
const escape = s => s.replaceAll('&', '&amp;').replaceAll('"', '&quot;').replaceAll('<', '&lt;').replaceAll('>', '&gt;');

/** Pictures are cid: references or web addresses in mail, and private addresses only while they are on screen. The page never asks the internet for one. */
const web = 'web:';
const remote = address => /^\s*https?:\/\//i.test(address) && !address.startsWith(prefix);
export function imagesFrom(address) {
  prefix = address;
  own = new RegExp(address.replace(/[.*+?^${}()|[\]\\/]/g, '\\$&') + '([\\w.~%-]*)', 'g');
}
export const imageAddress = id => prefix + encode(id);
export const mailHtml = html => html.replace(own, (all, id) => { try { const name = decodeURIComponent(id); return escape(name.startsWith(web) ? name.slice(web.length) : 'cid:' + name); } catch { return all; } });

/** Parses inside a template, where nothing loads or runs. */
export function parse(html) {
  const box = document.createElement('template');
  box.innerHTML = html;
  const content = box.content;
  for (const e of content.querySelectorAll('script, iframe, frame, object, embed, link, meta, base')) e.remove();
  for (const e of content.querySelectorAll('*')) {
    for (const { name, value } of [...e.attributes]) {
      if (name.startsWith('on') || name === 'contenteditable') e.removeAttribute(name);
      else if ((name === 'src' || name === 'background') && /^cid:/i.test(value)) e.setAttribute(name, imageAddress(value.slice(4)));
      else if ((name === 'src' || name === 'background') && remote(value)) e.setAttribute(name, imageAddress(web + value.trim()));
      else if (name === 'style' && /url\(\s*["']?(cid|https?):/i.test(value)) e.setAttribute(name, value.replace(/(url\(\s*["']?)([^"')\s]+)/gi, (all, open, address) =>
        /^cid:/i.test(address) ? open + imageAddress(address.slice(4)) : remote(address) ? open + imageAddress(web + address) : all));
    }
  }
  return document.importNode(content, true);
}

const leaf = n => n.nodeType === 1 && ['P', 'DIV', 'LI'].includes(n.tagName) && !holdsBlocks(n);

/** Top-level blocks only: loose text between them gets a paragraph of its own. */
function group(fragment) {
  const made = [];
  let line = null;
  for (const n of [...fragment.childNodes]) {
    if (isBlock(n) || holdsBlocks(n)) { line = null; made.push(n); continue; }
    if (!line && spacer(n)) continue;
    if (!line) made.push(line = make('div'));
    line.append(n);
  }
  return made;
}

export function removeSelection() {
  const block = chosen();
  if (block) { clear(block); caretStart(block.cells[0]); return; }
  if (!range().collapsed) document.execCommand('delete');
  if (!editor.firstChild) editor.append(fill(make('div')));
}

/** Inserts at the caret, leaves the caret after it, and returns the paragraphs that now hold it. */
export function insert(fragment) {
  removeSelection();
  for (const c of [...fragment.childNodes]) if (c.nodeType === 8) c.remove();
  if (!fragment.firstChild) return [];
  return holdsBlocks({ nodeType: 1, querySelector: s => fragment.querySelector(s) }) ? insertBlocks(fragment) : insertInline(fragment);
}

function insertInline(fragment) {
  const block = paragraphOf(caretLeaf(), true), blank = block && isBlank(block), hold = blank && block.querySelector('br');
  const end = fragment.lastChild;
  range().insertNode(fragment);
  if (hold && hold !== end && !end.contains(hold)) hold.remove();
  if (end.nodeType === 3) caret(end, end.length);
  else { const r = document.createRange(); r.setStartAfter(end); getSelection().collapse(r.startContainer, r.startOffset); }
  return block ? [block] : [];
}

function insertBlocks(fragment) {
  const left = paragraphOf(caretLeaf(), true);
  let blocks = group(fragment);
  if (!left) { // between two blocks, for example beside a table
    range().insertNode(fragment);
    caretEnd(blocks.at(-1));
    return blocks;
  }
  const rest = document.createRange();
  rest.selectNodeContents(left);
  rest.setStart(range().startContainer, range().startOffset);
  const right = left.cloneNode(false);
  right.append(rest.extractContents());
  right.removeAttribute('id');
  const inList = left.tagName === 'LI', empty = isBlank(left), fromList = isList(blocks[0]);
  if (inList) blocks = blocks.flatMap(b => {
    if (isList(b)) return [...b.children].filter(c => c.tagName === 'LI');
    const item = make('li');
    if (leaf(b)) { item.append(...b.childNodes); item.style.cssText = b.style.cssText; if (b.dir) item.dir = b.dir; } else item.append(b);
    return [item];
  });
  const touched = [...blocks];
  if (!empty && !fromList && leaf(blocks[0])) { // the first line carries on the paragraph the caret is in
    left.append(...blocks.shift().childNodes);
    touched[0] = left;
  }
  left.after(...blocks);
  let end = blocks.at(-1) ?? left;
  if (empty && blocks.length) left.remove(); else fill(left);
  if (isBlank(right) && (leaf(end) || inList || isList(end))) { caretEnd(isList(end) ? end.lastElementChild ?? end : end); return touched; }
  if (!isBlank(right) && leaf(end)) {
    const next = right.firstChild;
    caretEnd(end);
    const at = getSelection(), [node, offset] = [at.anchorNode, at.anchorOffset];
    if (end.lastChild?.tagName === 'BR') end.lastChild.remove();
    end.append(...right.childNodes);
    if (node.isConnected && node.nodeType === 3) caret(node, offset);
    else { const r = document.createRange(); r.setStartBefore(next); getSelection().collapse(r.startContainer, r.startOffset); }
    return touched;
  }
  end.after(fill(right)); // text can't follow inside a table or a rule
  caretStart(right);
  return touched;
}

/** Plain text in the formatting of the caret, one paragraph per line. */
export function textFragment(text) {
  const lines = text.replace(/\r\n?/g, '\n').replace(/\n$/, '').split('\n'), fragment = document.createDocumentFragment();
  const at = caretLeaf(), block = paragraphOf(at);
  const shell = [];
  for (let n = at.parentNode; block && n && n !== block && n !== editor && !isBlock(n); n = n.parentNode) if (n.tagName !== 'A') shell.push(n);
  const dressed = line => {
    let content = document.createDocumentFragment();
    for (const piece of line.split(/(\t+)/)) {
      if (!piece) continue;
      if (piece[0] === '\t') { const tab = make('span', 'white-space: pre;'); tab.textContent = piece; content.append(tab); }
      else content.append(piece.replace(/ {2,}|^ | $/g, s => '\u00a0'.repeat(s.length)));
    }
    return content;
  };
  if (lines.length === 1) { fragment.append(dressed(lines[0])); return fragment; }
  for (const line of lines) {
    const paragraph = make('div', block && block.tagName !== 'LI' ? block.style.cssText : '');
    if (block?.dir) paragraph.dir = block.dir;
    let content = dressed(line);
    for (const n of shell) { const copy = n.cloneNode(false); copy.removeAttribute('id'); copy.append(content); content = copy; }
    paragraph.append(content);
    fragment.append(fill(paragraph));
  }
  return fragment;
}
