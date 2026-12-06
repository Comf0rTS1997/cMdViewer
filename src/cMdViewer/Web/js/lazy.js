const PRELOAD_MARGIN = '1200px 0px';

// Elements still waiting to come near the viewport, and renders already started; both are needed before printing.
const pending = new Map();
const running = new Set();

const observer = new IntersectionObserver(entries => {
    for (const entry of entries) {
        if (entry.isIntersecting) {
            run(entry.target);
        }
    }
}, { rootMargin: PRELOAD_MARGIN });

function run(element) {
    const callback = pending.get(element);
    observer.unobserve(element);
    pending.delete(element);
    const work = Promise.resolve(callback?.(element)).finally(() => running.delete(work));
    running.add(work);
}

/** Runs the callback once, shortly before the element scrolls into view. */
export function whenNearViewport(element, callback) {
    pending.set(element, callback);
    observer.observe(element);
}

/** Forgets every element of the previous document, so the observer no longer holds detached nodes. */
export function resetLazy() {
    observer.disconnect();
    pending.clear();
}

/** Forgets the container and everything inside it, so the observer does not keep nodes that are about to leave the document. */
export function forgetWithin(container) {
    for (const element of [...pending.keys()]) {
        if (container.contains(element)) {
            observer.unobserve(element);
            pending.delete(element);
        }
    }
}

/** Runs every callback still waiting for its element and resolves once all of them, and any already running, have finished. */
export async function runAllPending() {
    // A callback may register further elements, such as a section's code blocks, so it repeats until none are left.
    while (pending.size > 0) {
        for (const element of [...pending.keys()]) {
            run(element);
        }
    }

    await Promise.allSettled([...running]);
}
