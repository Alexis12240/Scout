using System.Collections.Generic;
using System.Text.Json;

namespace Scout;

/// <param name="Current">The match being read, or -1 when there is none.</param>
/// <param name="Partial">The page is so long that only its first part was read.</param>
internal readonly record struct HtmlMatches(int Current, int Total, bool Partial)
{
    internal static readonly HtmlMatches None = new(-1, 0, false);

    /// <summary>What the script answers: [current, total, partial].</summary>
    internal static HtmlMatches Read(string answer)
    {
        using var json = JsonDocument.Parse(answer);
        return json.RootElement is { ValueKind: JsonValueKind.Array } parts && parts.GetArrayLength() == 3
            ? new(parts[0].GetInt32(), parts[1].GetInt32(), parts[2].GetBoolean())
            : None;
    }
}

/// <summary>The search inside a page. It paints over the text with highlights, so the page itself is not changed.</summary>
internal static class HtmlFind
{
    /// <param name="go">Also goes to the first match. Otherwise the page stays where it is.</param>
    internal static string Search(IReadOnlyList<string> terms, bool go) => "(" + Script + ")(" + JsonSerializer.Serialize(terms) + (go ? ",1)" : ",0)");
    /// <summary>What the page says, as the search read it.</summary>
    internal const string Read = "(() => window[Symbol.for('scout.find')]?.text ?? '')()";
    /// <summary>Goes to the first match between two letters of what was read, or to the place itself when there is none.</summary>
    internal static string Go(int at, int from, int to) => "(" + Script + ")(null,0,[" + at + "," + from + "," + to + "])";
    internal static string Step(int by) => "(" + Script + ")(null," + by + ")";

    // Like MatchFinder: capitals and accents do not matter, and a match may cross letters of several styles, but not two paragraphs.
    const string Script = """
        (terms, by, place) => {
          const key = Symbol.for('scout.find'), none = [-1, 0, false];
          if (!window.CSS || !CSS.highlights || !document.body) return none;
          const centre = range => {
            // The paragraph first, for the boxes that scroll on their own, and then the place itself.
            range.startContainer.parentElement.scrollIntoView({ block: 'center', inline: 'nearest', behavior: 'instant' });
            const spot = range.getBoundingClientRect();
            window.scrollBy({ top: spot.top + spot.height / 2 - innerHeight / 2, behavior: 'instant' });
          };
          // With another size, what was found stays in sight if it was.
          const sight = window[Symbol.for('scout.sight')] ??= (() => {
            const kept = { range: null, seen: false };
            let size = innerWidth + 'x' + innerHeight;
            const usable = () => kept.range?.startContainer.isConnected;
            addEventListener('scroll', () => {
              if (size !== innerWidth + 'x' + innerHeight || !usable()) return;
              const spot = kept.range.getBoundingClientRect();
              kept.seen = spot.bottom > 0 && spot.top < innerHeight;
            }, { passive: true });
            addEventListener('resize', () => {
              size = innerWidth + 'x' + innerHeight;
              if (kept.seen && usable() && innerHeight > 0) kept.centre(kept.range);
            });
            return kept;
          })();
          sight.centre = centre;
          const goTo = range => { sight.range = range; centre(range); sight.seen = true; };
          if (terms) { sight.range = null; sight.seen = false; }
          const search = words => {
            const maxText = 2000000, maxMatches = 5000;
            const nodes = [], owner = [], spots = [], blocks = new Map(), seen = new Map();
            const letters = [];
            let block = null, partial = false;
            const flat = c => c < '\x80' ? c.toLowerCase() : c.normalize('NFD').replace(/\p{M}/gu, '').toLowerCase();
            const add = (c, node, at) => { letters.push(c); owner.push(node); spots.push(at); };
            const blockOf = e => {
              if (!blocks.has(e)) {
                const inside = ['inline', 'contents', 'ruby'].includes(getComputedStyle(e).display) && e.parentElement;
                blocks.set(e, inside ? blockOf(e.parentElement) : e);
              }
              return blocks.get(e);
            };
            const visible = e => {
              if (!seen.has(e)) seen.set(e, !e.closest('script,style,noscript,textarea,select') && (!e.checkVisibility || e.checkVisibility({ visibilityProperty: true })));
              return seen.get(e);
            };
            const walk = document.createTreeWalker(document.body, NodeFilter.SHOW_TEXT | NodeFilter.SHOW_ELEMENT);
            for (let node = walk.nextNode(); node; node = walk.nextNode()) {
              if (node.nodeType === 1) { if (node.nodeName === 'BR') add('\n', -1, 0); continue; }
              if (!visible(node.parentElement) || node.parentElement.matches('details:not([open])')) continue;
              const mine = blockOf(node.parentElement);
              if (mine !== block) { add('\n', -1, 0); block = mine; }
              const index = nodes.push(node) - 1, data = node.data;
              if (letters.length + data.length > maxText) { partial = true; break; }
              for (let i = 0; i < data.length; i++) {
                if (/\s/.test(data[i])) { if (!' \n'.includes(letters[letters.length - 1])) add(' ', index, i); }
                else for (const c of flat(data[i])) add(c, index, i);
              }
            }
            const text = letters.join(''), found = [];
            for (const word of new Set(words.map(w => [...w].map(flat).join('').replace(/\s+/g, ' ').trim()).filter(w => w)))
              for (let at = text.indexOf(word); at >= 0; at = text.indexOf(word, at + word.length)) found.push([at, at + word.length]);
            found.sort((a, b) => a[0] - b[0] || a[1] - b[1]);
            const merged = [];
            for (const [from, to] of found) {
              const last = merged[merged.length - 1];
              if (last && from < last[1]) last[1] = Math.max(last[1], to); else merged.push([from, to]);
            }
            if (merged.length > maxMatches) { merged.length = maxMatches; partial = true; }
            const ranges = merged.map(([from, to]) => {
              const range = new Range(), end = nodes[owner[to - 1]];
              let stop = spots[to - 1] + 1;
              while (stop < end.length && /\p{M}/u.test(end.data[stop])) stop++;
              range.setStart(nodes[owner[from]], spots[from]);
              range.setEnd(end, stop);
              return range;
            });
            return { words, ranges, partial, current: -1, text, merged, spot: at => { while (at < owner.length && owner[at] < 0) at++; return at < owner.length ? [nodes[owner[at]], spots[at]] : null; } };
          };
          let state = window[key];
          if (terms) state = search(terms);
          else if (!state) return none;
          else if (state.ranges.some(r => !r.startContainer.isConnected || r.collapsed)) {
            // The page changed what it shows since it was searched.
            const before = state.current;
            state = search(state.words);
            state.current = Math.min(before, state.ranges.length - 1);
          }
          const { ranges } = state, total = ranges.length;
          if (total && by) state.current = state.current < 0 ? (by < 0 ? total - 1 : 0) : ((state.current + by) % total + total) % total;
          if (place) {
            const [at, from, to] = place, near = state.merged.map(([a], i) => [a, i]).filter(([a]) => a >= from && a < to);
            const found = near.find(([a]) => a >= at) ?? near[near.length - 1];
            if (found) state.current = found[1];
            else {
              const start = state.spot(at);
              if (start?.[0].isConnected) {
                const here = new Range();
                here.setStart(...start);
                here.setEnd(start[0], Math.min(start[0].length, start[1] + 1));
                goTo(here);
              }
            }
          }
          window[key] = state;
          if (!total) {
            CSS.highlights.delete('scout-match');
            CSS.highlights.delete('scout-current');
            return [-1, 0, state.partial];
          }
          if (!document[key]) {
            const sheet = new CSSStyleSheet();
            sheet.replaceSync('::highlight(scout-match){background-color:rgba(255,185,40,.4)}' +
              '::highlight(scout-current){background-color:#ffb928;color:#14141b}' +
              '@media (forced-colors:active){::highlight(scout-match),::highlight(scout-current){background-color:Highlight;color:HighlightText}::highlight(scout-current){text-decoration:underline}}');
            document.adoptedStyleSheets = [...document.adoptedStyleSheets, sheet];
            document[key] = true;
          }
          const all = new Highlight();
          for (const range of ranges) all.add(range);
          CSS.highlights.set('scout-match', all);
          if (state.current < 0) {
            CSS.highlights.delete('scout-current');
            return [-1, total, state.partial];
          }
          const now = ranges[state.current], strong = new Highlight(now);
          strong.priority = 1;
          CSS.highlights.set('scout-current', strong);
          goTo(now);
          return [state.current, total, state.partial];
        }
        """;
}
