const ALL_HIGHLIGHT = 'find-all';
const ACTIVE_HIGHLIGHT = 'find-active';
const ACTIVE_PRIORITY = 1;
const WHITESPACE_RUN = /\s+/g;
const SPACE = ' ';

// A short term in a huge document matches millions of times, and every highlighted range costs memory, so only the first ones are painted.
const MAX_RANGES_PER_CHUNK = 5000;
const MAX_RANGES_TOTAL = 100_000;

// Tags that end a line of text: the host's searchable text puts a space where they start and end, so the page does the same.
const BLOCK_TAGS = new Set([
    'ADDRESS', 'ARTICLE', 'ASIDE', 'BLOCKQUOTE', 'BR', 'DD', 'DETAILS', 'DIV', 'DL', 'DT', 'FIELDSET', 'FIGCAPTION', 'FIGURE', 'FOOTER', 'FORM',
    'H1', 'H2', 'H3', 'H4', 'H5', 'H6', 'HEADER', 'HR', 'LI', 'MAIN', 'NAV', 'OL', 'P', 'PRE', 'SECTION', 'SUMMARY', 'TABLE', 'TBODY', 'TD', 'TFOOT',
    'TH', 'THEAD', 'TR', 'UL',
]);
const SKIPPED_TAGS = new Set(['SCRIPT', 'STYLE', 'TEMPLATE']);

/** Lower case and whitespace runs reduced to one space, the form both the host and the page compare in; null for a blank term. */
export function normalizeTerm(term) {
    const normalized = lowerKeepingLength(term).replace(WHITESPACE_RUN, SPACE).trim();
    return normalized.length > 0 ? normalized : null;
}

// Lower-casing can change a string's length for a few characters, which would break the map back to the DOM, so those stay as they are.
function lowerKeepingLength(text) {
    const lower = text.toLowerCase();
    if (lower.length === text.length) {
        return lower;
    }

    let result = '';
    for (const character of text) {
        const lowered = character.toLowerCase();
        result += lowered.length === character.length ? lowered : character;
    }

    return result;
}

/** The normalised text of a chunk, with enough bookkeeping to turn a position in it back into a place in the DOM. */
class ChunkText {
    #pieces = [];
    #segments = [];
    #length = 0;
    #endsWithSpace = true;

    constructor(section) {
        this.#walk(section);
        this.text = this.#pieces.join('');
    }

    /** The DOM range covering the characters of the normalised text from start up to end. */
    rangeOf(start, end) {
        const first = this.#placeOf(start);
        const last = this.#placeOf(end - 1);
        const range = new Range();
        range.setStart(first.node, first.offset);
        range.setEnd(last.node, last.offset + 1);
        return range;
    }

    #walk(parent) {
        for (let child = parent.firstChild; child; child = child.nextSibling) {
            if (child.nodeType === Node.TEXT_NODE) {
                this.#addText(child);
            } else if (child.nodeType === Node.ELEMENT_NODE && !SKIPPED_TAGS.has(child.tagName)) {
                const isBlock = BLOCK_TAGS.has(child.tagName);
                if (isBlock) {
                    this.#addSeparator();
                }

                this.#walk(child);
                if (isBlock) {
                    this.#addSeparator();
                }
            }
        }
    }

    #addSeparator() {
        if (!this.#endsWithSpace) {
            this.#push(SPACE, null, 0);
        }
    }

    #addText(node) {
        const data = lowerKeepingLength(node.data);
        let position = 0;
        for (const run of data.matchAll(WHITESPACE_RUN)) {
            this.#addWords(node, data, position, run.index);
            if (!this.#endsWithSpace) {
                this.#push(SPACE, node, run.index);
            }

            position = run.index + run[0].length;
        }

        this.#addWords(node, data, position, data.length);
    }

    #addWords(node, data, from, to) {
        if (to > from) {
            this.#push(data.slice(from, to), node, from);
        }
    }

    #push(text, node, offset) {
        this.#pieces.push(text);
        this.#segments.push({ start: this.#length, node, offset });
        this.#length += text.length;
        this.#endsWithSpace = text === SPACE;
    }

    #placeOf(index) {
        let low = 0;
        let high = this.#segments.length - 1;
        while (low < high) {
            const middle = (low + high + 1) >> 1;
            if (this.#segments[middle].start <= index) {
                low = middle;
            } else {
                high = middle - 1;
            }
        }

        const { start, node, offset } = this.#segments[low];
        return { node, offset: offset + (index - start) };
    }
}

/** Highlights every match of a term in the chunks it is shown, with the CSS Custom Highlight API, and knows how many there are in each. */
export class FindHighlighter {
    #term = null;
    #all = new Highlight();
    #active = new Highlight();
    #ranges = new Map();
    #total = 0;

    constructor() {
        this.#active.priority = ACTIVE_PRIORITY;
    }

    get isActive() {
        return this.#term !== null;
    }

    /** Starts a new search; false for a blank term, which highlights nothing. */
    begin(term) {
        this.clear();
        const normalized = normalizeTerm(term);
        if (normalized === null) {
            return false;
        }

        this.#term = normalized;
        CSS.highlights.set(ALL_HIGHLIGHT, this.#all);
        CSS.highlights.set(ACTIVE_HIGHLIGHT, this.#active);
        return true;
    }

    /** Forgets every match and removes the highlights, so no range keeps a node of a closed document alive. */
    clear() {
        this.#term = null;
        this.#ranges.clear();
        this.#all.clear();
        this.#active.clear();
        this.#total = 0;
        CSS.highlights.delete(ALL_HIGHLIGHT);
        CSS.highlights.delete(ACTIVE_HIGHLIGHT);
    }

    /** Highlights the matches in the chunk's section, replacing what was there, and returns how many there are in all. */
    apply(chunk, section) {
        this.release(chunk);
        const text = new ChunkText(section);
        const starts = this.#findStarts(text.text);
        const room = Math.max(Math.min(MAX_RANGES_PER_CHUNK, MAX_RANGES_TOTAL - this.#total), 0);
        const ranges = starts.slice(0, room).map(start => text.rangeOf(start, start + this.#term.length));
        for (const range of ranges) {
            this.#all.add(range);
        }

        this.#ranges.set(chunk, ranges);
        this.#total += ranges.length;
        return starts.length;
    }

    /** Drops the highlights of a chunk that is leaving the page or about to be highlighted again. */
    release(chunk) {
        const ranges = this.#ranges.get(chunk);
        if (!ranges) {
            return;
        }

        for (const range of ranges) {
            this.#all.delete(range);
            this.#active.delete(range);
        }

        this.#total -= ranges.length;
        this.#ranges.delete(chunk);
    }

    /** Marks the ordinal-th match of the chunk as the active one and returns its range, or null when the chunk has fewer matches. */
    activate(chunk, ordinal, section) {
        this.#active.clear();
        const painted = this.#ranges.get(chunk);
        let range = painted?.[ordinal] ?? null;
        if (!range && Number.isInteger(ordinal) && ordinal >= 0) {
            // Matches beyond the painted ones still count, so the active one can be one nobody highlighted.
            const text = new ChunkText(section);
            const start = this.#findStarts(text.text)[ordinal];
            range = start === undefined ? null : text.rangeOf(start, start + this.#term.length);
        }

        if (range) {
            this.#active.add(range);
        }

        return range;
    }

    #findStarts(text) {
        const starts = [];
        for (let at = text.indexOf(this.#term); at !== -1; at = text.indexOf(this.#term, at + this.#term.length)) {
            starts.push(at);
        }

        return starts;
    }
}
