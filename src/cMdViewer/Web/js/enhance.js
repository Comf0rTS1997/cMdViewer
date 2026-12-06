import { highlightCode } from './codeHighlight.js';
import { renderDiagram } from './diagrams.js';
import { whenNearViewport } from './lazy.js';
import { renderMath } from './math.js';

const ENHANCERS = [
    { selector: '.code-block code[class*="language-"]', run: highlightCode },
    { selector: '.diagram', run: renderDiagram },
    { selector: '.math', run: renderMath },
];

const ANY_ENHANCER_SELECTOR = ENHANCERS.map(({ selector }) => selector).join(',');

/** Registers lazy rendering of code, diagrams, and math for a freshly inserted section. */
export function enhanceSection(section) {
    // One observer target per section instead of one per element, because the browser rechecks every target on every frame.
    if (section.querySelector(ANY_ENHANCER_SELECTOR)) {
        whenNearViewport(section, () => observeElements(section));
    }
}

/** Like enhanceSection, for one block of a section that was patched in place; the block may be a diagram or formula itself. */
export function enhanceBlock(block) {
    if (block.matches(ANY_ENHANCER_SELECTOR) || block.querySelector(ANY_ENHANCER_SELECTOR)) {
        whenNearViewport(block, () => observeElements(block));
    }
}

function observeElements(root) {
    for (const { selector, run } of ENHANCERS) {
        if (root.matches(selector)) {
            whenNearViewport(root, run);
        }

        for (const element of root.querySelectorAll(selector)) {
            whenNearViewport(element, run);
        }
    }
}
