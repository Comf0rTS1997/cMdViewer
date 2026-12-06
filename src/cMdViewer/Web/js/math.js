import { loadScript, loadStyle } from './loader.js';

const INLINE_DELIMITERS = /^\\\(([\s\S]*)\\\)$/;
const DISPLAY_DELIMITERS = /^\\\[([\s\S]*)\\\]$/;

let katexReady = null;

function loadKatex() {
    katexReady ??= Promise.all([loadStyle('katex/katex.min.css'), loadScript('katex/katex.min.js')]).then(() => window.katex);
    return katexReady;
}

function extractTex(source) {
    const text = source.trim();
    return (DISPLAY_DELIMITERS.exec(text) ?? INLINE_DELIMITERS.exec(text))?.[1].trim() ?? text;
}

export async function renderMath(element) {
    if (element.classList.contains('rendered')) {
        return;
    }

    const tex = extractTex(element.textContent);
    try {
        const katex = await loadKatex();
        katex.render(tex, element, {
            displayMode: element.tagName === 'DIV',
            throwOnError: false,
            strict: 'ignore',
            trust: false,
            output: 'htmlAndMathml',
        });
        element.classList.add('rendered');
    } catch (error) {
        console.warn('Math rendering failed', error);
    }
}
