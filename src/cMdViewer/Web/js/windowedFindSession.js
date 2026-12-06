import { send } from './bridge.js';
import { FindHighlighter } from './windowedFind.js';

// Highlighting a chunk takes a few milliseconds, so a burst of chunks is worked off in slices that leave room for input.
const SLICE_MS = 12;

// Code highlighting and diagrams rewrite parts of a chunk after it is in, and the highlights over the old nodes have to be redone.
const MUTATION_DEBOUNCE_MS = 150;

// A match closer to the edge than this is moved, so it is not read against the border of the window.
const REVEAL_MARGIN_PX = 64;

/**
 * One find over a windowed document: highlights the term in every chunk that is loaded, tells the host how many matches each holds,
 * and brings the active match into view, loading its chunk first when the page does not have it.
 */
export class FindSession {
    #host;
    #highlighter = new FindHighlighter();
    #term = '';
    #active = null;
    #pendingReveal = null;
    #queue = new Set();
    #pumpTimer = null;
    #dirty = new Set();
    #dirtyTimer = null;
    #observer = null;

    /** The host is the windowed view: it says which chunks are loaded, loads one on request, and runs the scroll settle loop. */
    constructor(host) {
        this.#host = host;
    }

    get isActive() {
        return this.#highlighter.isActive;
    }

    /** Starts a search, replacing any earlier one; a blank term only clears. */
    highlight(term, activeChunk, activeOrdinal) {
        this.clear();
        if (!this.#highlighter.begin(term)) {
            return;
        }

        this.#term = term;
        this.#observe();
        if (Number.isInteger(activeChunk)) {
            this.#active = { chunk: activeChunk, ordinal: Number.isInteger(activeOrdinal) ? activeOrdinal : 0 };
            this.#pendingReveal = this.#active;
        }

        for (const chunk of this.#host.loadedChunks()) {
            this.#queue.add(chunk);
        }

        if (this.#active && !this.#host.section(this.#active.chunk)) {
            this.#host.requestChunk(this.#active.chunk);
        }

        // The chunk with the active match comes first, so the reader sees it without waiting for the rest.
        this.#process(this.#active?.chunk);
        this.#pump();
    }

    clear() {
        clearTimeout(this.#pumpTimer);
        clearTimeout(this.#dirtyTimer);
        this.#pumpTimer = null;
        this.#dirtyTimer = null;
        this.#observer?.disconnect();
        this.#observer = null;
        this.#queue.clear();
        this.#dirty.clear();
        this.#active = null;
        this.#pendingReveal = null;
        this.#term = '';
        this.#highlighter.clear();
    }

    /** Called when the reader scrolls on their own, which ends a reveal that was still waiting for its chunk. */
    cancelReveal() {
        this.#pendingReveal = null;
    }

    chunkShown(index) {
        if (!this.isActive) {
            return;
        }

        if (this.#active?.chunk === index) {
            this.#process(index);
            return;
        }

        this.#queue.add(index);
        this.#pump();
    }

    chunkDropped(index) {
        this.#highlighter.release(index);
        this.#queue.delete(index);
        this.#dirty.delete(index);
    }

    #observe() {
        this.#observer = new MutationObserver(records => this.#onMutations(records));
        this.#observer.observe(this.#host.root, { childList: true, subtree: true });
    }

    #onMutations(records) {
        for (const record of records) {
            const element = record.target.nodeType === Node.ELEMENT_NODE ? record.target : record.target.parentElement;
            const section = element?.closest('.chunk');
            const chunk = section ? Number(section.dataset.chunk) : Number.NaN;
            if (this.#host.section(chunk)) {
                this.#dirty.add(chunk);
            }
        }

        if (this.#dirty.size > 0 && this.#dirtyTimer === null) {
            this.#dirtyTimer = setTimeout(() => this.#redoDirty(), MUTATION_DEBOUNCE_MS);
        }
    }

    #redoDirty() {
        this.#dirtyTimer = null;
        for (const chunk of this.#dirty) {
            this.#queue.add(chunk);
        }

        this.#dirty.clear();
        this.#pump();
    }

    #pump() {
        if (this.#pumpTimer !== null || this.#queue.size === 0) {
            return;
        }

        const started = performance.now();
        for (const chunk of this.#queue) {
            this.#queue.delete(chunk);
            this.#process(chunk);
            if (performance.now() - started >= SLICE_MS) {
                break;
            }
        }

        if (this.#queue.size > 0) {
            this.#pumpTimer = setTimeout(() => {
                this.#pumpTimer = null;
                this.#pump();
            }, 0);
        }
    }

    #process(chunk) {
        const section = chunk === undefined ? null : this.#host.section(chunk);
        if (!section) {
            return;
        }

        this.#queue.delete(chunk);
        const count = this.#highlighter.apply(chunk, section);
        send({ type: 'chunkFindCount', generation: this.#host.generation(), chunk, term: this.#term, count });
        if (this.#active?.chunk === chunk) {
            this.#activate(section);
        }
    }

    #activate(section) {
        const { chunk, ordinal } = this.#active;
        const range = this.#highlighter.activate(chunk, ordinal, section);
        if (!range || !this.#pendingReveal) {
            return;
        }

        this.#pendingReveal = null;
        this.#host.settle(() => this.#bringIntoView(range));
    }

    #bringIntoView(range) {
        const rect = range.getBoundingClientRect();
        if (rect.height === 0) {
            return false;
        }

        // The host's find box covers the bottom of the window, so the match is centred in what is left above it.
        const available = innerHeight - this.#host.bottomInset();
        if (rect.top >= REVEAL_MARGIN_PX && rect.bottom <= available - REVEAL_MARGIN_PX) {
            return true;
        }

        scrollBy(0, rect.top + rect.height / 2 - available / 2);
        return true;
    }
}
