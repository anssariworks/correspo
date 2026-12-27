namespace Correspo.Surface;

/// <summary>
/// Marks the words somebody searched all mail for in the email they opened, and goes from one to the next. The browser's own search finds one piece of text
/// as it is written. This one takes several words, finds them as the mail search does (from their beginning, without regard to capitals, accents and the forms of
/// Arabic letters) and starts where they stand closest together. It draws over the text and changes nothing in it.
/// </summary>
static class Seek
{
    /// <summary>A function of the words and of what to do: 0 begins, 1 looks again because more of the email has arrived, 2 goes on, 3 goes back, 4 ends. It says the number of the match it is at and how many there are.</summary>
    internal const string Script = """
        ((words, what, jump) => {
          const Word = '\\p{L}\\p{N}\\p{Co}', key = 'correspoSeek', old = globalThis[key], page = document.scrollingElement;
          const end = () => { CSS.highlights.delete('correspo-found'); CSS.highlights.delete('correspo-here'); delete globalThis[key]; };
          if (what === 4 || !document.body || !page) { end(); return [0, 0]; }
          if (what > 1) { if (!old?.spots.length) return [0, 0]; old.at = (old.at + (what === 2 ? 1 : old.spots.length - 1)) % old.spots.length; old.went = true; return show(old, true); }
          if (what === 1 && !old) return [0, 0];
          const known = new Map(), fold = c => { let f = known.get(c); if (f === undefined) { f = /[\p{Cf}\p{Mn}\u0640]/u.test(c) ? '' : c.normalize('NFKD').replace(/\p{Mn}/gu, '').toLowerCase()
            .replace(/[\u0660-\u0669]/g, d => d.charCodeAt(0) - 0x660).replace(/[\u06F0-\u06F9]/g, d => d.charCodeAt(0) - 0x6F0).replace(/\u0629/g, '\u0647').replace(/[\u0649\u06CC]/g, '\u064A').replace(/\u06A9/g, '\u0643').replace(/\u0671/g, '\u0627'); known.set(c, f); } return f; };
          if (what === 0) { end(); words = words.map(w => ({ whole: w.whole, parts: [...w.text].map(fold).join('').match(new RegExp(`[${Word}]+`, 'gu')) })).filter(w => w.parts); } else words = old.words;
          if (!words.length) return [0, 0];
          // The text as one line, with a break wherever the page has one, and the place each letter came from.
          let text = ''; const nodes = [], starts = [], from = [], blocks = new Map(), seen = new Map();
          const block = e => { let b = blocks.get(e); if (b === undefined) { b = !e.parentElement || !/^(inline|contents)$/.test(getComputedStyle(e).display) ? e : block(e.parentElement); blocks.set(e, b); } return b; };
          const visible = e => { let v = seen.get(e); if (v === undefined) seen.set(e, v = e.checkVisibility({ visibilityProperty: true })); return v; };
          const walk = document.createTreeWalker(document.body, NodeFilter.SHOW_TEXT | NodeFilter.SHOW_ELEMENT); let last = null;
          for (let n; n = walk.nextNode();) {
            if (n.nodeType === 1) { if (n.tagName === 'BR') { text += '\n'; from.push(0); } continue; }
            const e = n.parentElement; if (!n.data.trim() && last !== block(e) || /^(STYLE|SCRIPT|TITLE)$/.test(e.tagName) || !visible(e)) continue;
            const b = block(e); if (b !== last) { text += '\n'; from.push(0); last = b; }
            nodes.push(n); starts.push(text.length); let i = 0;
            for (const c of n.data) { const f = c < '\x80' ? c.toLowerCase() : fold(c); text += f; for (let k = 0; k < f.length; k++) from.push(i); i += c.length; }
          }
          const any = words.map((w, i) => `(?<w${i}>${w.parts.join(`[^${Word}]+`)}${w.whole ? `(?![${Word}])` : ''})`), found = [];
          // Longer words first: of "cover" and "covers" the longer one is the one meant where both fit.
          any.sort((a, b) => b.length - a.length);
          for (const m of text.matchAll(new RegExp(`(?<![${Word}])(?:${any.join('|')})`, 'gu'))) { found.push({ at: m.index, to: m.index + m[0].length, word: Object.keys(m.groups).find(g => m.groups[g] !== undefined) }); if (found.length === 5000) break; }
          let k = 0; const place = at => { while (k + 1 < starts.length && starts[k + 1] <= at) k++; while (k && starts[k] > at) k--; return k; };
          const spots = found.map(f => { const r = document.createRange(), a = place(f.at), b = place(f.to - 1), z = nodes[b].data; r.setStart(nodes[a], from[f.at]); let to = from[f.to - 1]; to += z.codePointAt(to) > 0xFFFF ? 2 : 1; while (to < z.length && /[\p{Mn}\p{Cf}]/u.test(z[to])) to++; r.setEnd(nodes[b], to); return r; });
          const now = { words, spots, at: 0, went: false, y: old?.y };
          if (what === 1 && old.went) now.at = Math.min(old.at, spots.length - 1), now.went = true;
          else {
            // Where all the words that occur stand closest together.
            const kinds = new Set(found.map(f => f.word)).size, count = new Map(); let left = 0, best = Infinity;
            found.forEach((f, i) => { count.set(f.word, (count.get(f.word) ?? 0) + 1);
              while (count.size === kinds) { const wide = f.to - found[left].at; if (wide < best) { best = wide; now.at = left; } const w = found[left++].word, c = count.get(w) - 1; if (c) count.set(w, c); else count.delete(w); } });
          }
          globalThis[key] = now;
          if (!document.adoptedStyleSheets.some(s => s.seek)) { const s = new CSSStyleSheet(); s.seek = true; s.replaceSync('::highlight(correspo-found){background-color:#FFE45C;color:#000}::highlight(correspo-here){background-color:#FF9632;color:#000}'); document.adoptedStyleSheets = [...document.adoptedStyleSheets, s]; }
          const all = new Highlight(...spots); CSS.highlights.set('correspo-found', all);
          // More has arrived above it. The place is kept only while nobody has moved the page.
          return show(now, what === 0 ? jump : now.y !== undefined && Math.abs(page.scrollTop - now.y) < 1);

          function show(s, go) {
            const r = s.spots[s.at]; if (!r) return [0, 0];
            const here = new Highlight(r); here.priority = 1; CSS.highlights.set('correspo-here', here);
            if (go) {
              for (let e = r.startContainer.parentElement; e && e !== document.body; e = e.parentElement) if (e.scrollWidth > e.clientWidth + 1 && /auto|scroll/.test(getComputedStyle(e).overflowX)) { const b = r.getBoundingClientRect(), o = e.getBoundingClientRect(); if (b.left < o.left || b.right > o.right) e.scrollLeft += b.left - o.left - 40; }
              const b = r.getBoundingClientRect(), high = innerHeight, room = Math.min(48, high / 6);
              const y = b.top < room || b.bottom > high - room ? page.scrollTop + b.top - high / 3 : page.scrollTop, x = b.left < 0 || b.right > innerWidth ? page.scrollLeft + b.left - 40 : page.scrollLeft;
              scrollTo({ top: y, left: x, behavior: 'instant' }); s.y = page.scrollTop;
            }
            return [s.at + 1, s.spots.length];
          }
        })
        """;
}
