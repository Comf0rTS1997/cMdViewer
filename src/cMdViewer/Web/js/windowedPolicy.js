export const ChunkState = Object.freeze({ Pending: 0, Requested: 1, Loaded: 2 });

// Chunks on each side of the visible ones that are fetched ahead of the reader.
export const PREFETCH_CHUNKS = 2;

/** First and last chunk the reader sees; the focus stands in while the page has not reported any. */
function visibleRange(visible, focus) {
    return visible.length > 0 ? [visible[0], visible[visible.length - 1]] : [focus, focus];
}

function weightWhere(states, weights, matches) {
    let total = 0;
    for (let index = 0; index < states.length; index++) {
        if (matches(states[index], index)) {
            total += weights[index];
        }
    }

    return total;
}

/** Chunks to ask the host for, most important first: the visible ones, then a few either side that still fit the budget. */
export function planRequests({ states, chars, visible, focus, budget }) {
    const [first, last] = visibleRange(visible, focus);

    // Chunks outside the window around the reader are dropped as soon as new ones arrive, so they leave room for it.
    const inWindow = index => index >= first - PREFETCH_CHUNKS && index <= last + PREFETCH_CHUNKS;
    let used = weightWhere(states, chars, (state, index) => state !== ChunkState.Pending && inWindow(index));
    const wanted = [];
    const want = index => {
        wanted.push(index);
        used += chars[index];
    };

    // The reader waits for visible chunks, so they are asked for even when the budget is already spent.
    for (let index = first; index <= last; index++) {
        if (states[index] === ChunkState.Pending) {
            want(index);
        }
    }

    for (let step = 1; step <= PREFETCH_CHUNKS; step++) {
        for (const index of [last + step, first - step]) {
            const fits = used + (chars[index] ?? 0) <= budget;
            if (states[index] === ChunkState.Pending && fits) {
                want(index);
            }
        }
    }

    return wanted;
}

/** Loaded chunks to drop, farthest from the visible ones first, until the weight of what is loaded (characters or pixels) fits the budget again. */
export function pickVictims({ states, weights, visible, focus, budget }) {
    let loaded = weightWhere(states, weights, state => state === ChunkState.Loaded);
    if (loaded <= budget) {
        return [];
    }

    const [first, last] = visibleRange(visible, focus);
    const distance = index => (index < first ? first - index : index - last);
    const candidates = [];
    for (let index = 0; index < states.length; index++) {
        if (states[index] === ChunkState.Loaded && (index < first || index > last)) {
            candidates.push(index);
        }
    }

    candidates.sort((a, b) => distance(b) - distance(a) || b - a);
    const victims = [];
    for (const index of candidates) {
        if (loaded <= budget) {
            break;
        }

        victims.push(index);
        loaded -= weights[index];
    }

    return victims;
}
