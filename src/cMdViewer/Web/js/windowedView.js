import { send } from './bridge.js';
import { HEADING_SELECTOR, lastAtOrAbove, parseSectionContent, SPY_OFFSET_PX, USER_SCROLL_EVENTS } from './documentView.js';
import { enhanceSection } from './enhance.js';
import { forgetWithin } from './lazy.js';
import { FindSession } from './windowedFindSession.js';
import { ChunkState, pickVictims, planRequests } from './windowedPolicy.js';
import { ChunkSizing, MAX_LOADED_HEIGHT_PX } from './windowedSizing.js';

const WINDOWED_CLASS = 'windowed';

// Visibility changes while the reader drags the scrollbar are collapsed into one request once the thumb rests.
const REQUEST_DEBOUNCE_MS = 60;
const SCROLL_SETTLE_FRAMES = 4;
const SHIFT_EPSILON_PX = 0.01;

/**
 * A document too large to hold at once: one placeholder per chunk, of which only those near the reader hold content.
 * The host serves chunks on request; this view decides which to ask for and which to drop, and keeps the reading position still meanwhile.
 */
export class WindowedView {
    #root;
    #document;
    #active = false;
    #generation = 0;
    #budget = 0;
    #chars = [];
    #states = new Uint8Array(0);
    #laidOut = new Uint8Array(0);
    #elements = [];
    #headings = [];
    #sizing = null;
    #visible = new Set();
    #focus = 0;
    #intersections = null;
    #layoutObserver = null;
    #layoutQueued = false;
    #carry = 0;
    #snapshot = null;
    #requestTimer = null;
    #goal = null;
    #readyChunk = -1;
    #activeId = null;
    #spyQueued = false;
    #settleToken = 0;
    #find;

    constructor(root, documentView) {
        this.#root = root;
        this.#document = documentView;
        this.#find = new FindSession(this.#findHost());
        addEventListener('scroll', () => this.#queueSpy(), { passive: true });

        // Captured on the root, because the event is not guaranteed to bubble from the chunk that raised it.
        root.addEventListener('contentvisibilityautostatechange', event => this.#onSkipChange(event), true);
        for (const type of USER_SCROLL_EVENTS) {
            addEventListener(type, () => this.#cancelNavigation(), { capture: true, passive: true });
        }
    }

    get active() {
        return this.#active;
    }

    begin(message) {
        // Read while the old document is still laid out the way the reader saw it.
        const offset = message.keepPosition ? this.#viewportTopOf(message.anchorId) : null;
        this.#reset();
        this.#document.begin(message.baseUrl, false);
        this.#document.setHeadingTracking(false);
        document.documentElement.classList.add(WINDOWED_CLASS);
        this.#generation = message.generation;
        this.#budget = message.budgetChars;
        this.#chars = message.chunkChars;
        this.#states = new Uint8Array(this.#chars.length);
        this.#laidOut = new Uint8Array(this.#chars.length);
        this.#headings = new Array(this.#chars.length);
        this.#buildPlaceholders();
        this.#active = true;
        this.#open(message.anchorChunk ?? 0, message.anchorId, offset);
    }

    /** Leaves the windowed document, so the classic view can take over the page. */
    stop() {
        if (!this.#active) {
            return;
        }

        this.#reset();
        document.documentElement.classList.remove(WINDOWED_CLASS);
        this.#document.setHeadingTracking(true);
    }

    receiveChunk({ generation, index, html }) {
        const state = this.#states[index];
        if (!this.#isCurrent(generation) || state === undefined || state === ChunkState.Loaded) {
            return;
        }

        this.#show(index, html);
        this.#sizing.queueResize();
        this.#trim();
        this.#reachGoal(index);
        this.#find.chunkShown(index);
        this.#completeOpening(index);
        this.#queueSpy();
    }

    scrollToChunkHeading({ generation, chunk, id }) {
        if (!this.#isCurrent(generation) || this.#states[chunk] === undefined) {
            return;
        }

        // A newer jump replaces any older one that is still waiting for its chunk.
        this.#cancelNavigation();
        const target = document.getElementById(id);
        if (target) {
            this.#aim(target, null);
            return;
        }

        // The id is in none of the loaded chunks, so a loaded chunk without it has nothing to wait for.
        if (this.#states[chunk] !== ChunkState.Loaded) {
            this.#goal = { chunk, id, offset: null };
            this.#navigateToChunk(chunk);
        }
    }

    scrollToId(id) {
        const target = document.getElementById(id);
        if (!target) {
            send({ type: 'anchorMissing', generation: this.#generation, id });
            return;
        }

        this.#cancelNavigation();
        this.#aim(target, null);
    }

    highlightFind({ generation, term, activeChunk, activeOrdinal }) {
        if (this.#isCurrent(generation)) {
            // A step to the next match must not be pulled back by the previous reveal that is still re-aiming.
            this.#cancelNavigation();
            this.#find.highlight(term, activeChunk, activeOrdinal);
        }
    }

    clearFind({ generation }) {
        if (this.#isCurrent(generation)) {
            this.#find.clear();
        }
    }

    #findHost() {
        return {
            root: this.#root,
            generation: () => this.#generation,
            section: index => (this.#states[index] === ChunkState.Loaded ? this.#elements[index] : null),
            loadedChunks: () => this.#loadedChunksNearestFirst(),
            requestChunk: index => {
                if (this.#states[index] !== undefined) {
                    this.#navigateToChunk(index);
                }
            },
            settle: adjust => this.#settle(adjust),
            bottomInset: () => parseFloat(getComputedStyle(document.documentElement).getPropertyValue('--bottom-inset')) || 0,
        };
    }

    #loadedChunksNearestFirst() {
        const loaded = [];
        this.#states.forEach((state, index) => {
            if (state === ChunkState.Loaded) {
                loaded.push(index);
            }
        });

        return loaded.sort((a, b) => Math.abs(a - this.#focus) - Math.abs(b - this.#focus));
    }

    #reset() {
        this.#active = false;
        clearTimeout(this.#requestTimer);
        this.#requestTimer = null;
        this.#intersections?.disconnect();
        this.#intersections = null;
        this.#layoutObserver?.disconnect();
        this.#layoutObserver = null;
        this.#sizing?.dispose();
        this.#sizing = null;
        this.#find.clear();
        this.#cancelNavigation();
        this.#visible.clear();
        this.#elements = [];
        this.#headings = [];
        this.#readyChunk = -1;
        this.#carry = 0;
        this.#snapshot = null;
        this.#activeId = null;
    }

    #isCurrent(generation) {
        return this.#active && generation === this.#generation;
    }

    #viewportTopOf(id) {
        const element = id ? document.getElementById(id) : null;
        return element ? element.getBoundingClientRect().top : null;
    }

    #buildPlaceholders() {
        this.#elements = this.#chars.map(() => document.createElement('section'));
        this.#sizing = new ChunkSizing(this.#root, this.#chars, this.#elements, this.#states, this.#laidOut, change => this.#keepViewStable(change));
        const fragment = document.createDocumentFragment();
        this.#elements.forEach((section, index) => {
            section.className = 'chunk';
            section.dataset.chunk = String(index);
            section.style.height = `${this.#sizing.placeholderHeight(index)}px`;
            fragment.append(section);
        });
        this.#root.append(fragment);

        this.#intersections = new IntersectionObserver(entries => this.#onIntersections(entries));
        for (const section of this.#elements) {
            this.#intersections.observe(section);
        }

        this.#layoutObserver = new ResizeObserver(() => this.#onLayoutChanged());
        this.#layoutObserver.observe(this.#root);
    }

    // The skip event can arrive after the reader's next scroll step and would make that step look like a shift, so the shift is measured in the layout pass itself.
    #onLayoutChanged() {
        this.#restoreFromSnapshot();
        this.#queueLayoutCheck();
    }

    // The check resizes placeholders, which would resize the observed element again inside the same observer pass, so it waits for the next frame.
    #queueLayoutCheck() {
        if (this.#layoutQueued) {
            return;
        }

        this.#layoutQueued = true;
        requestAnimationFrame(() => {
            this.#layoutQueued = false;
            this.#sizing?.layoutChanged();
        });
    }

    /** Scrolls to the chunk the document opens at and asks for it first; a heading inside it is aligned once the chunk arrives. */
    #open(chunk, anchorId, offset) {
        if (this.#chars.length === 0) {
            send({ type: 'windowReady', generation: this.#generation });
            return;
        }

        const first = Math.min(chunk, this.#chars.length - 1);
        this.#readyChunk = first;
        this.#goal = anchorId ? { chunk: first, id: anchorId, offset } : null;
        if (first > 0) {
            this.#navigateToChunk(first);
        } else {
            this.#focus = first;
            this.#requestAround([first]);
        }
    }

    /** Puts the placeholder of the chunk at the top of the window and asks for the chunk before anything else. */
    #navigateToChunk(chunk) {
        this.#focus = chunk;
        this.#elements[chunk].scrollIntoView({ block: 'start' });

        // The jump is the reader's new place, so layout the browser does there must not be measured against the place left behind.
        this.#takeSnapshot();
        this.#requestAround([chunk]);
    }

    #completeOpening(index) {
        if (this.#readyChunk === index) {
            this.#readyChunk = -1;
            send({ type: 'windowReady', generation: this.#generation });
        }
    }

    #windowState(visible) {
        return { states: this.#states, chars: this.#chars, visible, focus: this.#focus, budget: this.#budget };
    }

    #visibleSorted() {
        return [...this.#visible].sort((a, b) => a - b);
    }

    #onIntersections(entries) {
        for (const entry of entries) {
            const index = Number(entry.target.dataset.chunk);
            if (entry.isIntersecting) {
                this.#visible.add(index);
            } else {
                this.#visible.delete(index);
            }
        }

        if (this.#visible.size > 0) {
            const sorted = this.#visibleSorted();
            this.#focus = (sorted[0] + sorted[sorted.length - 1]) >> 1;
        }

        this.#trim();
        clearTimeout(this.#requestTimer);
        this.#requestTimer = setTimeout(() => this.#requestAround(this.#visibleSorted()), REQUEST_DEBOUNCE_MS);
    }

    /** Asks for the given chunks and then their neighbours, skipping everything already loaded or on its way. */
    #requestAround(visible) {
        const wanted = planRequests(this.#windowState(visible));
        if (wanted.length === 0) {
            return;
        }

        for (const index of wanted) {
            this.#states[index] = ChunkState.Requested;
        }

        send({ type: 'chunksRequested', generation: this.#generation, indexes: wanted });
    }

    // A chunk the browser skips has no layout, which is most of its cost, so it takes the height it is believed to have until it comes near the window.
    #show(index, html) {
        const section = this.#elements[index];
        const content = parseSectionContent(html);
        this.#keepViewStable(() => {
            section.style.height = '';
            section.style.containIntrinsicBlockSize = this.#sizing.intrinsicSize(index);
            section.replaceChildren(content);
        });

        this.#states[index] = ChunkState.Loaded;
        this.#headings[index] = [...section.querySelectorAll(HEADING_SELECTOR)];
        enhanceSection(section);

        // A chunk the window is already on is laid out as it goes in, so its real height is known now.
        if (this.#laidOut[index] === 1) {
            this.#measureLoaded(index);
        }
    }

    /** Takes the real height of a chunk that is laid out, and keeps it as the height the chunk has whenever the browser skips it again. */
    #measureLoaded(index) {
        const section = this.#elements[index];
        this.#sizing.measure(index, section.getBoundingClientRect().height);
        section.style.containIntrinsicBlockSize = this.#sizing.intrinsicSize(index);
    }

    /** The browser starts or stops skipping the contents of a chunk, placeholders included; once a loaded chunk is laid out its real height is known. */
    #onSkipChange(event) {
        const index = Number(event.target.dataset?.chunk);
        if (!this.#active || Number.isNaN(index)) {
            return;
        }

        this.#laidOut[index] = event.skipped ? 0 : 1;
        if (event.skipped) {
            return;
        }

        if (this.#states[index] === ChunkState.Loaded) {
            this.#measureLoaded(index);
            this.#sizing.queueResize();
        }
    }

    /** Drops the loaded chunks farthest from the reader once the character budget or the height the layout can take is spent. */
    #trim() {
        const state = this.#windowState(this.#visibleSorted());
        const bySource = pickVictims({ ...state, weights: this.#chars });
        const byHeight = pickVictims({ ...state, weights: this.#sizing.loadedHeights(), budget: MAX_LOADED_HEIGHT_PX });
        const victims = [...new Set([...bySource, ...byHeight])].filter(index => !this.#isOnScreen(index));
        if (victims.length === 0) {
            return;
        }

        // Chunks laid out a moment ago are measured before they go; the rest were never laid out and have nothing to measure.
        const laidOut = victims.filter(index => this.#laidOut[index] === 1);
        const heights = laidOut.map(index => this.#elements[index].getBoundingClientRect().height);
        laidOut.forEach((index, position) => this.#sizing.measure(index, heights[position]));
        this.#keepViewStable(() => victims.forEach(index => this.#drop(index)));
        this.#sizing.queueResize();
        send({ type: 'chunksReleased', generation: this.#generation, indexes: victims });
    }

    #drop(index) {
        const section = this.#elements[index];
        this.#find.chunkDropped(index);
        forgetWithin(section);
        section.style.height = `${this.#sizing.placeholderHeight(index)}px`;
        section.replaceChildren();
        this.#states[index] = ChunkState.Pending;
        this.#headings[index] = undefined;
    }

    // The visible set lags one frame behind a jump, so a chunk the reader just landed on is kept even if it looks far away.
    #isOnScreen(index) {
        const { top, bottom } = this.#elements[index].getBoundingClientRect();
        return bottom > 0 && top < innerHeight;
    }

    /** The chunk whose position the reader's view is held to: the loaded one at the middle of the window, else the first loaded one on screen, else the first on screen at all. */
    #stabilityAnchor() {
        const middle = lastAtOrAbove(this.#elements, innerHeight / 2);
        if (middle >= 0 && this.#states[middle] === ChunkState.Loaded && this.#elements[middle].getBoundingClientRect().bottom > innerHeight / 2) {
            return this.#elements[middle];
        }

        let fallback = null;
        for (let index = Math.max(lastAtOrAbove(this.#elements, 0), 0); index < this.#elements.length; index++) {
            const { top, bottom } = this.#elements[index].getBoundingClientRect();
            if (top >= innerHeight) {
                break;
            }

            if (bottom > 0 && this.#states[index] === ChunkState.Loaded) {
                return this.#elements[index];
            }

            if (bottom > 0) {
                fallback ??= this.#elements[index];
            }
        }

        return fallback;
    }

    // The browser's scroll anchoring usually corrects the shift during the layout this forces, which leaves nothing to offset here.
    #keepViewStable(change) {
        const anchor = this.#stabilityAnchor();
        const before = anchor?.getBoundingClientRect();
        change();
        if (anchor) {
            const after = anchor.getBoundingClientRect();

            // A chunk that resized under the viewport has no stable top to hold, and its blank placeholder has nothing to keep still.
            if (Math.abs(after.height - before.height) < SHIFT_EPSILON_PX) {
                this.#applyShift(after.top - before.top);
            }
        }

        this.#takeSnapshot();
    }

    // The window moves in whole device pixels, so what a scroll could not apply is carried into the next one instead of adding up as drift.
    #applyShift(shift) {
        const wanted = shift + this.#carry;
        const unit = 1 / devicePixelRatio;
        const applied = Math.round(wanted / unit) * unit;
        this.#carry = wanted - applied;
        if (applied !== 0) {
            scrollBy(0, applied);
        }
    }

    /** Remembers where the anchor chunk is, so a layout change the page did not make itself, such as the browser laying a chunk out, can be measured against it. */
    #takeSnapshot() {
        const anchor = this.#stabilityAnchor();
        const rect = anchor?.getBoundingClientRect();
        this.#snapshot = anchor ? { element: anchor, top: rect.top, height: rect.height } : null;
    }

    // The browser does not hold the window still when it lays out a chunk above it, so the page offsets that shift from what the last snapshot showed.
    #restoreFromSnapshot() {
        const snapshot = this.#snapshot;
        if (snapshot?.element.isConnected) {
            const { top, height } = snapshot.element.getBoundingClientRect();
            if (Math.abs(height - snapshot.height) < SHIFT_EPSILON_PX) {
                this.#applyShift(top - snapshot.top);
            }
        }

        this.#takeSnapshot();
    }

    #reachGoal(index) {
        const goal = this.#goal;
        if (goal?.chunk !== index) {
            return;
        }

        this.#goal = null;
        const target = goal.id ? document.getElementById(goal.id) : null;
        if (target) {
            this.#aim(target, goal.offset);
        }
    }

    #aim(target, offset) {
        this.#settle(() => {
            if (!target.isConnected) {
                return false;
            }

            if (offset === null) {
                target.scrollIntoView({ block: 'start' });
            } else {
                scrollBy(0, target.getBoundingClientRect().top - offset);
            }

            return true;
        });
    }

    // Layout around the target can still settle for a few frames, so the aim is repeated until the reader takes over.
    #settle(adjust) {
        const token = ++this.#settleToken;
        let frames = SCROLL_SETTLE_FRAMES;
        const step = () => {
            if (token !== this.#settleToken || adjust() === false) {
                return;
            }

            this.#takeSnapshot();
            if (--frames > 0) {
                requestAnimationFrame(step);
            }
        };

        step();
    }

    #cancelNavigation() {
        this.#settleToken++;
        this.#goal = null;
        this.#find.cancelReveal();
    }

    #queueSpy() {
        if (!this.#active || this.#spyQueued) {
            return;
        }

        this.#spyQueued = true;
        requestAnimationFrame(() => {
            this.#spyQueued = false;
            this.#takeSnapshot();
            this.#reportActiveHeading();
        });
    }

    #reportActiveHeading() {
        const id = this.#active ? this.#headingAtLine() : undefined;
        if (id !== undefined && id !== this.#activeId) {
            this.#activeId = id;
            send({ type: 'activeHeading', id });
        }
    }

    /** Id of the last heading above the reading line, null above the first one, or undefined while an unloaded chunk hides the answer. */
    #headingAtLine() {
        const current = lastAtOrAbove(this.#elements, SPY_OFFSET_PX);
        for (let index = current; index >= 0; index--) {
            const headings = this.#headings[index];
            if (!headings) {
                return undefined;
            }

            const found = index === current ? lastAtOrAbove(headings, SPY_OFFSET_PX) : headings.length - 1;
            if (found >= 0) {
                return headings[found].id;
            }
        }

        return null;
    }
}
