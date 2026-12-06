import { ChunkHeights } from './windowedHeights.js';
import { ChunkState } from './windowedPolicy.js';

// Resizing every placeholder costs a layout, so a burst of chunks arriving moves the estimates once per interval.
const RESIZE_INTERVAL_MS = 100;
const MOVE_RATIO = 0.03;
const MIN_SCALE = 0.01;

// Chrome counts layout in 1/64 px units that run out at 2^25 px, and everything below that is stacked at the end, so the document stays clear of it.
export const MAX_DOCUMENT_HEIGHT_PX = 30_000_000;

// What is on the page may take at most this much, which leaves the placeholders room even for a very dense document.
export const MAX_LOADED_HEIGHT_PX = 18_000_000;

/** The font size and column width the text wraps in, which decide how tall a given text is. */
export function readLayout(root) {
    const style = getComputedStyle(root);
    const padding = parseFloat(style.paddingLeft) + parseFloat(style.paddingRight);
    return { fontSize: parseFloat(style.fontSize), columnWidth: root.getBoundingClientRect().width - padding };
}

/**
 * Keeps the height of every chunk that is not on the page believable: measured ones as they were, the rest from the average height per character.
 * The scrollbar therefore spans the whole file and settles as chunks are read, and a document too tall for the layout is compressed to fit.
 */
export class ChunkSizing {
    #root;
    #elements;
    #states;
    #laidOut;
    #heights;
    #layout;
    #keepStable;
    #scale = 1;
    #timer = null;
    #lastResize = -Infinity;

    /** The elements, states and laid-out flags are the view's own arrays; keepStable runs a change to them without the reader's view moving. */
    constructor(root, chars, elements, states, laidOut, keepStable) {
        this.#root = root;
        this.#elements = elements;
        this.#states = states;
        this.#laidOut = laidOut;
        this.#keepStable = keepStable;
        this.#heights = new ChunkHeights(chars);
        this.#layout = readLayout(root);
        this.#scale = this.#fitScale();
    }

    /** The height a chunk off the page takes: what it was or is thought to be, compressed when the whole file would not fit the layout limit. */
    placeholderHeight(index) {
        return this.#heights.height(index) * this.#scale;
    }

    /** The height a loaded chunk takes while the browser skips its contents; once they are laid out it takes its real height. */
    intrinsicSize(index) {
        return `${this.#heights.height(index)}px`;
    }

    measure(index, height) {
        this.#heights.measure(index, height);
    }

    /** Height of each loaded chunk and zero for the rest, to hold the page to what the layout can take. */
    loadedHeights() {
        return Array.from(this.#states, (state, index) => (state === ChunkState.Loaded ? this.#heights.height(index) : 0));
    }

    /** Resizes the placeholders soon, but not more than once per interval; a pending run picks up whatever was measured meanwhile. */
    queueResize() {
        if (this.#timer !== null) {
            return;
        }

        const wait = this.#lastResize + RESIZE_INTERVAL_MS - performance.now();
        if (wait <= 0) {
            this.#resizeIfMoved();
            return;
        }

        this.#timer = setTimeout(() => {
            this.#timer = null;
            this.#resizeIfMoved();
        }, wait);
    }

    /** A new column width or font size changes how every chunk wraps, so what was measured before is rescaled and the loaded chunks are measured again. */
    layoutChanged() {
        const before = this.#layout;
        const layout = readLayout(this.#root);
        if (Math.abs(before.columnWidth - layout.columnWidth) < 1 && before.fontSize === layout.fontSize) {
            return;
        }

        this.#layout = layout;
        this.#keepStable(() => {
            this.#rescaleMeasured(before);
            this.#heights.adoptAverageIfMoved();
            this.#scale = this.#fitScale();
            this.#resizePlaceholders(true);
        });
    }

    dispose() {
        clearTimeout(this.#timer);
        this.#timer = null;
    }

    #resizeIfMoved() {
        this.#lastResize = performance.now();
        const averageMoved = this.#heights.adoptAverageIfMoved();
        const scale = this.#fitScale();
        const scaleMoved = Math.abs(scale - this.#scale) >= this.#scale * MOVE_RATIO;
        if (!averageMoved && !scaleMoved) {
            return;
        }

        this.#scale = scale;
        this.#keepStable(() => this.#resizePlaceholders(scaleMoved));
    }

    /** Gives the chunks without layout their current height; measured ones only change when the scale or the layout does. */
    #resizePlaceholders(includeMeasured) {
        for (let index = 0; index < this.#states.length; index++) {
            const measured = this.#heights.isMeasured(index);
            if (this.#states[index] !== ChunkState.Loaded) {
                if (includeMeasured || !measured) {
                    this.#elements[index].style.height = `${this.placeholderHeight(index)}px`;
                }
            } else if (!this.#laidOut[index] && (includeMeasured || !measured)) {
                this.#elements[index].style.containIntrinsicBlockSize = this.intrinsicSize(index);
            }
        }
    }

    /** The factor that makes the chunks off the page fill the room the loaded ones leave below the layout limit; one when they fit. */
    #fitScale() {
        let loaded = 0;
        let unloaded = 0;
        for (let index = 0; index < this.#states.length; index++) {
            if (this.#states[index] === ChunkState.Loaded) {
                loaded += this.#heights.height(index);
            } else {
                unloaded += this.#heights.height(index);
            }
        }

        const room = MAX_DOCUMENT_HEIGHT_PX - loaded;
        return unloaded > room ? Math.max(room / unloaded, MIN_SCALE) : 1;
    }

    #rescaleMeasured(before) {
        const laidOut = [];
        this.#states.forEach((state, index) => {
            if (state === ChunkState.Loaded && this.#laidOut[index] === 1) {
                laidOut.push(index);
            }
        });

        const oldTotal = laidOut.reduce((total, index) => total + this.#heights.height(index), 0);
        const newHeights = laidOut.map(index => this.#elements[index].getBoundingClientRect().height);
        const newTotal = newHeights.reduce((total, height) => total + height, 0);

        // The chunks near the window show how the text really reflowed; with none, the wrap width and font size stand in.
        const fallback = ((this.#layout.fontSize / before.fontSize) ** 2) * (before.columnWidth / this.#layout.columnWidth);
        this.#heights.scaleMeasured(oldTotal > 0 ? newTotal / oldTotal : fallback);
        laidOut.forEach((index, position) => this.#heights.measure(index, newHeights[position]));
    }
}
