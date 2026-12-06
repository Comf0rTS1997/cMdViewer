import { send } from './bridge.js';
import { enhanceBlock, enhanceSection } from './enhance.js';
import { forgetWithin, resetLazy } from './lazy.js';
import { rewriteLocalImages } from './localUrls.js';

export const SPY_OFFSET_PX = 96;
const SCROLL_SETTLE_FRAMES = 4;
const RESTORE_STABLE_FRAMES = 8;
const RESTORE_MAX_FRAMES = 600;
const RESTORE_TOLERANCE_PX = 1;
const RESTORING_CLASS = 'restoring-position';
export const HEADING_SELECTOR ='h1[id],h2[id],h3[id],h4[id],h5[id],h6[id]';

// Every insertion makes the browser rebuild a frame whose cost grows with the document, so sections that arrive faster than this wait for the next insertion.
const FLUSH_INTERVAL_MS = 250;

// Any of these means the reader has taken over, so a pending scroll restore stops.
export const USER_SCROLL_EVENTS =['wheel', 'pointerdown', 'keydown', 'touchstart'];

/** A fingerprint of a section's source HTML, so a refreshed document can keep the sections that did not change. */
export function sourceKey(html) {
    let first = 0xdeadbeef;
    let second = 0x41c6ce57;
    for (let index = 0; index < html.length; index++) {
        const code = html.charCodeAt(index);
        first = Math.imul(first ^ code, 2654435761);
        second = Math.imul(second ^ code, 1597334677);
    }

    first = Math.imul(first ^ (first >>> 16), 2246822507) ^ Math.imul(second ^ (second >>> 13), 3266489909);
    second = Math.imul(second ^ (second >>> 16), 2246822507) ^ Math.imul(first ^ (first >>> 13), 3266489909);
    return `${html.length}:${first >>> 0}:${second >>> 0}`;
}

/** Gives each top-level block of a section a fingerprint of its source HTML, which only a section that may be patched needs. */
function keyBlocks(section) {
    for (const block of section.children) {
        block.sourceKey = sourceKey(block.outerHTML);
    }
}

/** How many items at the start, and then at the end, of two lists have the same key; the two never overlap. */
function matchingEnds(current, incoming) {
    let head = 0;
    while (head < incoming.length && head < current.length && current[head].sourceKey === incoming[head].sourceKey) {
        head++;
    }

    let tail = 0;
    while (tail < incoming.length - head && tail < current.length - head
        && current[current.length - 1 - tail].sourceKey === incoming[incoming.length - 1 - tail].sourceKey) {
        tail++;
    }

    return { head, tail };
}

function fragmentOf(nodes) {
    const fragment = document.createDocumentFragment();
    fragment.append(...nodes);
    return fragment;
}

function pageTop(element) {
    return element.getBoundingClientRect().top + scrollY;
}

/** Index of the last element whose top is at or above the viewport offset, or -1; the elements must be in document order. */
export function lastAtOrAbove(elements, offset) {
    let low = 0;
    let high = elements.length - 1;
    let found = -1;
    while (low <= high) {
        const middle = (low + high) >> 1;
        if (elements[middle].getBoundingClientRect().top <= offset) {
            found = middle;
            low = middle + 1;
        } else {
            high = middle - 1;
        }
    }

    return found;
}

/** Parses a section's HTML into a fragment, with local image paths mapped to the virtual host. */
export function parseSectionContent(html) {
    const template = document.createElement('template');
    template.innerHTML = html;
    rewriteLocalImages(template.content);
    return template.content;
}

/** Owns the rendered document: progressive insertion, heading tracking, and scroll restoration. */
export class DocumentView {
    #root;
    #base;
    #activeId = null;
    #pendingAnchor = null;
    #aimingAt = null;
    #restoreScrollY = 0;
    #loadEnded = false;
    #spyQueued = false;
    #spyEnabled = true;
    #batch = document.createDocumentFragment();
    #flushTimer = null;
    #lastFlush = -Infinity;
    #loadedBase = null;
    #patching = false;
    #trackBlocks = false;

    constructor(root, base) {
        this.#root = root;
        this.#base = base;
        addEventListener('scroll', () => this.#queueSpy(), { passive: true });

        // A hidden page throttles timers, so what arrived meanwhile goes in the moment the reader comes back.
        document.addEventListener('visibilitychange', () => {
            if (!document.hidden) {
                this.flush();
            }
        });
        for (const type of USER_SCROLL_EVENTS) {
            addEventListener(type, () => this.#stopRestore(), { capture: true, passive: true });
        }
    }

    /** With patch set, the page stays as it is and only the sections that differ from the new document are swapped in when it ends. */
    begin(baseUrl, keepPosition, patch = false) {
        this.#stopRestore();
        this.#loadEnded = false;
        this.#pendingAnchor = keepPosition ? this.#captureAnchor() : null;
        this.#discardBatch();
        this.#patching = patch && baseUrl === this.#loadedBase && this.#root.hasChildNodes();
        this.#trackBlocks = patch;
        this.#loadedBase = baseUrl;
        if (this.#patching) {
            return;
        }

        resetLazy();
        this.#root.replaceChildren();
        this.#activeId = null;
        this.#base.href = baseUrl;
        if (!keepPosition) {
            scrollTo(0, 0);
        }
    }

    appendSection(html) {
        const section = document.createElement('section');
        section.className = 'chunk';
        section.sourceKey = sourceKey(html);
        section.append(parseSectionContent(html));
        if (this.#trackBlocks) {
            keyBlocks(section);
        }

        this.#batch.append(section);
        this.#flushWhenDue();
    }

    /** Puts the sections received so far into the page at once. */
    flush() {
        // A patch goes in whole when the document ends, because showing half of it would blank the rest.
        if (this.#patching) {
            return;
        }

        clearTimeout(this.#flushTimer);
        this.#flushTimer = null;
        if (!this.#batch.hasChildNodes()) {
            return;
        }

        const sections = [...this.#batch.children];
        this.#root.append(this.#batch);
        for (const section of sections) {
            enhanceSection(section);
        }

        this.#lastFlush = performance.now();
        this.#restoreAnchor();
    }

    end() {
        if (this.#patching) {
            this.#applyPatch();
        }

        this.flush();
        this.#loadEnded = true;
        const anchor = this.#pendingAnchor;
        if (anchor && !this.#restoreAnchor()) {
            // The heading is gone from the new version, so the old scroll offset is the best guess.
            scrollTo(0, anchor.scrollY);
            this.#stopRestore();
        }

        this.#queueSpy();
    }

    /** The windowed view reports headings itself, because most of its sections are empty placeholders. */
    setHeadingTracking(enabled) {
        this.#spyEnabled = enabled;
    }

    /** Scrolls to the point the fraction marks between two headings; a missing heading stands for the top or the end of the document. */
    scrollBetween(fromId, toId, fraction) {
        this.flush();
        const from = fromId ? document.getElementById(fromId) : null;
        const to = toId ? document.getElementById(toId) : null;
        if ((fromId && !from) || (toId && !to)) {
            return;
        }

        const start = from ? pageTop(from) : 0;
        const end = to ? pageTop(to) : Math.max(document.documentElement.scrollHeight - innerHeight, start);
        this.#stopRestore();
        scrollTo(0, start + (end - start) * Math.min(Math.max(fraction, 0), 1));
    }

    scrollToId(id) {
        this.flush();
        const target = document.getElementById(id);
        if (target) {
            this.#stopRestore();
            this.#scrollToElement(target);
        }
    }

    /** Replaces only the stretch of sections between the ones that match at both ends, so untouched diagrams, code and images are left alone. */
    #applyPatch() {
        const incoming = [...this.#batch.children];
        const current = [...this.#root.children];
        this.#batch = document.createDocumentFragment();
        this.#patching = false;
        const { head, tail } = matchingEnds(current, incoming);
        const removed = current.slice(head, current.length - tail);
        const added = incoming.slice(head, incoming.length - tail);
        if (removed.length === added.length) {
            removed.forEach((section, index) => this.#swapSection(section, added[index]));
        } else {
            const following = tail > 0 ? current[current.length - tail] : null;
            for (const section of removed) {
                forgetWithin(section);
                section.remove();
            }

            this.#root.insertBefore(fragmentOf(added), following);
            for (const section of added) {
                enhanceSection(section);
            }
        }

        this.#restoreAnchor();
    }

    /** A section with the same number of blocks as before only has the blocks that differ replaced, so a short document keeps what it did not change too. */
    #swapSection(section, fresh) {
        if (this.#patchBlocks(section, fresh)) {
            return;
        }

        forgetWithin(section);
        section.replaceWith(fresh);
        enhanceSection(fresh);
    }

    #patchBlocks(section, fresh) {
        const current = [...section.children];
        const incoming = [...fresh.children];

        // Blocks of a section that was never patched have no fingerprint, and are then replaced with their section.
        if (current.some(block => block.sourceKey === undefined) || incoming.some(block => block.sourceKey === undefined)) {
            return false;
        }

        const { head, tail } = matchingEnds(current, incoming);
        const following = tail > 0 ? current[current.length - tail] : null;
        for (const block of current.slice(head, current.length - tail)) {
            forgetWithin(block);
            block.remove();
        }

        const added = incoming.slice(head, incoming.length - tail);
        section.insertBefore(fragmentOf(added), following);
        for (const block of added) {
            enhanceBlock(block);
        }

        section.sourceKey = fresh.sourceKey;
        return true;
    }

    // The first section of a load goes in at once, so the first screen appears as early as ever.
    #flushWhenDue() {
        if (this.#patching || this.#flushTimer !== null) {
            return;
        }

        const wait = this.#lastFlush + FLUSH_INTERVAL_MS - performance.now();
        if (wait <= 0) {
            this.flush();
            return;
        }

        this.#flushTimer = setTimeout(() => this.flush(), wait);
    }

    #discardBatch() {
        clearTimeout(this.#flushTimer);
        this.#flushTimer = null;
        this.#batch = document.createDocumentFragment();
        this.#lastFlush = -Infinity;
    }

    /** Remembers the first heading on screen (or the last one above it) and where it sits in the viewport. */
    #captureAnchor() {
        const heading = this.#firstHeadingOnScreen() ?? this.#lastHeadingAbove(0);
        return {
            scrollY,
            id: heading?.id ?? null,
            offset: heading ? heading.getBoundingClientRect().top : 0,
        };
    }

    /** Puts the anchor heading back at its old viewport offset, then keeps it there while skipped sections around it render. */
    #restoreAnchor() {
        const anchor = this.#pendingAnchor;
        const heading = anchor?.id ? document.getElementById(anchor.id) : null;
        if (!heading) {
            return false;
        }

        scrollBy(0, heading.getBoundingClientRect().top - anchor.offset);
        this.#restoreScrollY = scrollY;
        if (this.#aimingAt !== anchor) {
            // The browser's own scroll anchoring would move the page as sections above resize, and this restore would read that as the reader scrolling.
            document.documentElement.classList.add(RESTORING_CLASS);
            this.#aimingAt = anchor;
            requestAnimationFrame(() => this.#reaim(anchor, heading, 0, 0));
        }

        return true;
    }

    // Sections skipped by content-visibility have estimated heights that change as they render, so the anchor drifts until the layout settles.
    #reaim(anchor, heading, frames, stableFrames) {
        if (this.#pendingAnchor !== anchor) {
            return;
        }

        // Only this restore moves the page; any other scroll (find, a jump, a script) means the reader went elsewhere.
        if (Math.abs(scrollY - this.#restoreScrollY) >= RESTORE_TOLERANCE_PX) {
            this.#stopRestore();
            return;
        }

        const drift = heading.getBoundingClientRect().top - anchor.offset;
        const before = scrollY;
        if (Math.abs(drift) >= RESTORE_TOLERANCE_PX) {
            scrollBy(0, drift);
            this.#restoreScrollY = scrollY;
        }

        // A heading too close to the end of the page cannot reach its old offset; not moving counts as settled.
        const stable = scrollY === before;
        const settled = this.#loadEnded && stable && stableFrames + 1 >= RESTORE_STABLE_FRAMES;
        if (settled || frames >= RESTORE_MAX_FRAMES) {
            this.#stopRestore();
            return;
        }

        requestAnimationFrame(() => this.#reaim(anchor, heading, frames + 1, stable ? stableFrames + 1 : 0));
    }

    #stopRestore() {
        this.#pendingAnchor = null;
        this.#aimingAt = null;
        document.documentElement.classList.remove(RESTORING_CLASS);
    }

    // Skipped (content-visibility) sections have estimated heights, so re-aim until the layout settles.
    #scrollToElement(target) {
        let frames = SCROLL_SETTLE_FRAMES;
        const aim = () => {
            target.scrollIntoView({ block: 'start' });
            if (--frames > 0) {
                requestAnimationFrame(aim);
            }
        };
        aim();
    }

    #queueSpy() {
        if (this.#spyQueued) {
            return;
        }

        this.#spyQueued = true;
        requestAnimationFrame(() => {
            this.#spyQueued = false;
            if (this.#spyEnabled) {
                this.#reportActiveHeading();
            }
        });
    }

    #reportActiveHeading() {
        const id = this.#lastHeadingAbove(SPY_OFFSET_PX)?.id ?? null;
        if (id !== this.#activeId) {
            this.#activeId = id;
            send({ type: 'activeHeading', id });
        }
    }

    #firstHeadingOnScreen() {
        const sections = this.#root.children;
        for (let index = Math.max(lastAtOrAbove(sections, 0), 0); index < sections.length; index++) {
            if (sections[index].getBoundingClientRect().top >= innerHeight) {
                return null;
            }

            const headings = sections[index].querySelectorAll(HEADING_SELECTOR);
            const next = headings[lastAtOrAbove(headings, 0) + 1];
            if (next) {
                return next.getBoundingClientRect().top < innerHeight ? next : null;
            }
        }

        return null;
    }

    // Headings inside a section skipped by content-visibility can report stale positions, so only section boxes and the headings of the section at the line are measured.
    #lastHeadingAbove(limit) {
        const sections = this.#root.children;
        const current = lastAtOrAbove(sections, limit);
        for (let index = current; index >= 0; index--) {
            const headings = sections[index].querySelectorAll(HEADING_SELECTOR);
            const found = index === current ? lastAtOrAbove(headings, limit) : headings.length - 1;
            if (found >= 0) {
                return headings[found];
            }
        }

        return null;
    }
}
