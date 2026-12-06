// Used until the first chunk is measured; close to what a page of prose, code and tables takes per source character at the default font and column.
export const DEFAULT_PX_PER_CHAR = 0.44;

// Placeholders are rewritten only when the average moved this much, so the scrollbar does not twitch on every chunk.
const REESTIMATE_RATIO = 0.03;

/** Heights in CSS pixels of every chunk: measured once a chunk has been shown, else its source length times the average height per character seen so far. */
export class ChunkHeights {
    #chars;
    #measured;
    #measuredHeight = 0;
    #measuredChars = 0;
    #defaultPxPerChar = DEFAULT_PX_PER_CHAR;
    #appliedPxPerChar = DEFAULT_PX_PER_CHAR;

    constructor(chars) {
        this.#chars = chars;
        this.#measured = new Float64Array(chars.length).fill(Number.NaN);
    }

    /** Total measured height over total measured characters, so long chunks count for more and the value settles as chunks are read. */
    get pxPerChar() {
        return this.#measuredChars > 0 ? this.#measuredHeight / this.#measuredChars : this.#defaultPxPerChar;
    }

    isMeasured(index) {
        return !Number.isNaN(this.#measured[index]);
    }

    height(index) {
        return this.isMeasured(index) ? this.#measured[index] : this.#chars[index] * this.#appliedPxPerChar;
    }

    /** Remembers the real height of a chunk, which also feeds the average that sizes chunks never seen. */
    measure(index, height) {
        if (this.isMeasured(index)) {
            this.#measuredHeight -= this.#measured[index];
            this.#measuredChars -= this.#chars[index];
        }

        this.#measured[index] = height;
        this.#measuredHeight += height;
        this.#measuredChars += this.#chars[index];
    }

    /** Scales everything measured and the default, for a layout that makes the same text taller or shorter. */
    scaleMeasured(ratio) {
        for (let index = 0; index < this.#measured.length; index++) {
            if (this.isMeasured(index)) {
                this.#measured[index] *= ratio;
            }
        }

        this.#measuredHeight *= ratio;
        this.#defaultPxPerChar *= ratio;
    }

    /** True once the average differs enough from the one the placeholders were last sized with; they then adopt it. */
    adoptAverageIfMoved() {
        const average = this.pxPerChar;
        if (Math.abs(average - this.#appliedPxPerChar) < this.#appliedPxPerChar * REESTIMATE_RATIO) {
            return false;
        }

        this.#appliedPxPerChar = average;
        return true;
    }
}
