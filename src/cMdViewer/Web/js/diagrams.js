import { currentTheme } from './appearance.js';
import { reapplyZoom } from './imageTools.js';
import { loadScript, vendorUrl } from './loader.js';

const MERMAID_MODULE = 'mermaid/mermaid.esm.min.mjs';
const GRAPHVIZ_SCRIPT = 'viz/viz-global.js';
const GRAPHVIZ_FONT = 'Segoe UI';

let mermaidReady = null;
let mermaidTheme = null;
let vizReady = null;
let renderCounter = 0;
// Mermaid keeps global state while rendering, so diagrams are rendered strictly one at a time.
let renderQueue = Promise.resolve();

function wantedMermaidTheme() {
    return currentTheme() === 'dark' ? 'dark' : 'default';
}

async function loadMermaid() {
    mermaidReady ??= import(vendorUrl(MERMAID_MODULE)).then(module => module.default);
    const mermaid = await mermaidReady;
    const theme = wantedMermaidTheme();
    if (mermaidTheme !== theme) {
        mermaid.initialize({
            startOnLoad: false,
            securityLevel: 'strict',
            theme,
            fontFamily: getComputedStyle(document.documentElement).getPropertyValue('--font-body'),
        });
        mermaidTheme = theme;
    }

    return mermaid;
}

async function loadViz() {
    vizReady ??= loadScript(GRAPHVIZ_SCRIPT).then(() => window.Viz.instance());
    return vizReady;
}

async function drawMermaid(source) {
    const mermaid = await loadMermaid();
    const id = `mermaid-${++renderCounter}`;
    try {
        const { svg } = await mermaid.render(id, source);
        const holder = document.createElement('div');
        holder.innerHTML = svg;
        return holder.firstElementChild;
    } finally {
        // Mermaid leaves a scratch element behind when a diagram fails to parse.
        document.getElementById(`d${id}`)?.remove();
    }
}

async function drawGraphviz(source) {
    const viz = await loadViz();
    const font = { fontname: GRAPHVIZ_FONT };
    return viz.renderSVGElement(source, { graphAttributes: font, nodeAttributes: font, edgeAttributes: font });
}

function showError(element, error) {
    const box = document.createElement('div');
    box.className = 'diagram-error';
    const title = document.createElement('strong');
    title.textContent = 'Diagram could not be rendered';
    const detail = document.createElement('pre');
    detail.textContent = String(error?.message ?? error);
    box.append(title, detail);
    element.replaceChildren(box, sourceBlock(element.dataset.source));
}

function sourceBlock(source) {
    const pre = document.createElement('pre');
    pre.className = 'diagram-source';
    pre.textContent = source;
    return pre;
}

async function draw(element) {
    const source = element.dataset.source;
    try {
        const svg = element.dataset.kind === 'mermaid' ? await drawMermaid(source) : await drawGraphviz(source);
        element.replaceChildren(svg);
        element.dataset.rendered = 'true';
        reapplyZoom(element);

        // A theme switch during this render skipped the diagram, as it was not rendered yet, so it is drawn again.
        if (element.dataset.kind === 'mermaid' && mermaidTheme !== wantedMermaidTheme()) {
            renderDiagram(element);
        }
    } catch (error) {
        showError(element, error);
    }
}

export function renderDiagram(element) {
    element.dataset.source ??= element.querySelector('.diagram-source')?.textContent ?? '';
    renderQueue = renderQueue.then(() => draw(element));
    return renderQueue;
}

/** Mermaid bakes its theme into the SVG, so rendered diagrams are redrawn when the theme changes. */
export function rerenderDiagrams() {
    for (const element of document.querySelectorAll('.diagram[data-rendered="true"][data-kind="mermaid"]')) {
        renderDiagram(element);
    }
}
