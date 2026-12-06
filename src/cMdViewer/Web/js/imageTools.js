import { send } from './bridge.js';

const DIAGRAM_SELECTOR = '.diagram[data-rendered="true"]';
const TARGET_SELECTOR = `${DIAGRAM_SELECTOR}, img`;
const SVG_NS = 'http://www.w3.org/2000/svg';

// Badges and icons are images too, and a toolbar over them would only be in the way.
const MIN_TARGET_WIDTH = 96;
const MIN_TARGET_HEIGHT = 64;

const ZOOM_STEP = 1.25;
const MIN_ZOOM = 0.25;
const MAX_ZOOM = 8;
const ZOOM_PRECISION = 1000;
const HIDE_DELAY_MS = 250;
const EDGE_MARGIN = 6;
const PNG_SCALE = 2;
const PNG_MAX_SIDE = 8192;
const FALLBACK_BACKGROUND = '#ffffff';
const ZOOMED_ATTRIBUTE = 'data-zoomed';
const SCROLLING_CLASS = 'zoom-scroll';

const ICONS = {
    zoomOut: '<path d="M2.5 8h11"/>',
    zoomIn: '<path d="M2.5 8h11M8 2.5v11"/>',
    reset: '<path d="M3 8a5 5 0 1 0 1.6-3.7M3 2.5v3h3"/>',
    save: '<path d="M8 2v8.5M4.5 7.5 8 11l3.5-3.5M2.5 13.5h11"/>',
};

// What each zoomed picture looked like before it was zoomed.
const sizes = new WeakMap();

let toolbar = null;
let levelLabel = null;
let active = null;
let hideTimer = null;
let placeQueued = false;
let pinnedLeft = null;

function icon(path) {
    return `<svg viewBox="0 0 16 16" width="16" height="16" fill="none" stroke="currentColor" stroke-width="1.4" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">${path}</svg>`;
}

function button(action, label, path) {
    const element = document.createElement('button');
    element.type = 'button';
    element.dataset.action = action;
    element.title = label;
    element.setAttribute('aria-label', label);
    element.innerHTML = icon(path);
    return element;
}

function createToolbar() {
    const element = document.createElement('div');
    element.id = 'image-tools';
    element.setAttribute('role', 'toolbar');
    element.setAttribute('aria-label', 'Image tools');
    element.hidden = true;
    levelLabel = document.createElement('span');
    levelLabel.className = 'zoom-level';
    element.append(
        button('zoomOut', 'Zoom out', ICONS.zoomOut),
        levelLabel,
        button('zoomIn', 'Zoom in', ICONS.zoomIn),
        button('reset', 'Reset zoom', ICONS.reset),
        button('save', 'Save as', ICONS.save));
    document.body.append(element);
    return element;
}

export function zoomOf(target) {
    return Number(target.dataset.zoom ?? 1);
}

function contentOf(target) {
    return target.matches('.diagram') ? target.querySelector('svg') : target;
}

/** Sizes the picture to its zoom, measured from the size it had when the zoom began, which is what 100% means. */
function applyZoom(target) {
    const content = contentOf(target);
    if (!content) {
        return;
    }

    // A diagram carries a size of its own in its style, which is put back when the zoom ends.
    let before = sizes.get(content);
    if (!before) {
        before = { width: content.style.width, maxWidth: content.style.maxWidth, base: content.getBoundingClientRect().width };
        sizes.set(content, before);
    }

    const parent = target.parentElement;
    const zoom = zoomOf(target);
    if (zoom === 1) {
        content.style.width = before.width;
        content.style.maxWidth = before.maxWidth;
        sizes.delete(content);
        target.removeAttribute(ZOOMED_ATTRIBUTE);
        parent?.classList.remove(SCROLLING_CLASS);
        return;
    }

    content.style.maxWidth = 'none';
    content.style.width = `${before.base * zoom}px`;
    target.setAttribute(ZOOMED_ATTRIBUTE, '');

    // A diagram scrolls on its own; an image sits in a paragraph that has to.
    if (target.tagName === 'IMG') {
        parent?.classList.add(SCROLLING_CLASS);
    }
}

/** A diagram that was drawn again, as a theme switch does, gets its zoom back. */
export function reapplyZoom(target) {
    if (target.dataset.zoom) {
        applyZoom(target);
    }
}

function setZoom(target, zoom) {
    const clamped = Math.min(Math.max(zoom, MIN_ZOOM), MAX_ZOOM);
    target.dataset.zoom = String(Math.round(clamped * ZOOM_PRECISION) / ZOOM_PRECISION);
    applyZoom(target);
    updateToolbar();
}

function isLargeEnough(target) {
    const box = target.getBoundingClientRect();
    return box.width >= MIN_TARGET_WIDTH && box.height >= MIN_TARGET_HEIGHT;
}

function updateToolbar() {
    if (!active) {
        return;
    }

    const zoom = zoomOf(active);
    levelLabel.textContent = `${Math.round(zoom * 100)}%`;
    toolbar.querySelector('[data-action="zoomOut"]').disabled = zoom <= MIN_ZOOM;
    toolbar.querySelector('[data-action="zoomIn"]').disabled = zoom >= MAX_ZOOM;
    toolbar.querySelector('[data-action="reset"]').disabled = zoom === 1;
}

/** Where the toolbar goes: the bottom right of the part of the picture that is on screen, or null when too little of it is. */
function placement() {
    const box = active.getBoundingClientRect();
    const right = Math.min(box.right, innerWidth) - EDGE_MARGIN;
    const bottom = Math.min(box.bottom, innerHeight) - EDGE_MARGIN;
    const width = toolbar.offsetWidth;
    const height = toolbar.offsetHeight;
    if (right - width < box.left || bottom - height < box.top) {
        return null;
    }

    return { left: pinnedLeft ?? right - width, top: bottom - height };
}

function place() {
    placeQueued = false;
    if (!active || !active.isConnected) {
        hide();
        return;
    }

    const spot = placement();
    toolbar.style.visibility = spot ? 'visible' : 'hidden';
    if (spot) {
        toolbar.style.left = `${spot.left}px`;
        toolbar.style.top = `${spot.top}px`;
    }
}

/**
 * Runs a change that resizes the picture, then scrolls the page so the picture's bottom is where it was under the toolbar,
 * which leaves the toolbar under the pointer for the next click.
 */
function keepToolbarInPlace(change) {
    const was = toolbar.getBoundingClientRect();
    const wasCutOff = active.getBoundingClientRect().bottom - EDGE_MARGIN > innerHeight;
    pinnedLeft = was.left;
    change();

    let shift = active.getBoundingClientRect().bottom - (was.top + was.height + EDGE_MARGIN);

    // A picture that already reached below the window and still does keeps the toolbar at the window's edge by itself.
    if (wasCutOff && shift > 0) {
        shift = 0;
    }

    if (shift !== 0) {
        scrollBy({ top: shift, behavior: 'instant' });
    }

    place();
}

function queuePlace() {
    if (active && !placeQueued) {
        placeQueued = true;
        requestAnimationFrame(place);
    }
}

function show(target) {
    clearTimeout(hideTimer);

    // The pointer has come back to the picture, so the toolbar goes back to its corner.
    pinnedLeft = null;
    if (active !== target) {
        active = target;
        toolbar.hidden = false;
        updateToolbar();
    }

    place();
}

function hide() {
    clearTimeout(hideTimer);
    active = null;
    pinnedLeft = null;
    toolbar.hidden = true;
}

function scheduleHide() {
    clearTimeout(hideTimer);
    hideTimer = setTimeout(hide, HIDE_DELAY_MS);
}

function backgroundColor() {
    for (const element of [document.body, document.documentElement]) {
        const color = getComputedStyle(element).backgroundColor;
        if (color && color !== 'transparent' && color !== 'rgba(0, 0, 0, 0)') {
            return color;
        }
    }

    return FALLBACK_BACKGROUND;
}

/** A copy of the drawn diagram that stands on its own: with a size of its own, and without the page's layout styles. */
export function exportSvg(svg) {
    const copy = svg.cloneNode(true);
    const box = svg.viewBox?.baseVal;
    const fitted = svg.getBoundingClientRect();
    const width = box?.width > 0 ? box.width : fitted.width;
    const height = box?.height > 0 ? box.height : fitted.height;
    copy.setAttribute('xmlns', SVG_NS);
    copy.setAttribute('width', String(width));
    copy.setAttribute('height', String(height));
    copy.style.removeProperty('max-width');
    copy.style.removeProperty('width');
    copy.style.removeProperty('height');
    if (!copy.getAttribute('style')) {
        copy.removeAttribute('style');
    }

    return { text: new XMLSerializer().serializeToString(copy), width, height };
}

/** The diagram as a PNG, drawn on the page's background so a dark theme's light lines stay visible; null when the browser will not draw it. */
export async function rasterize({ text, width, height }) {
    try {
        const image = new Image();
        const loaded = new Promise((resolve, reject) => {
            image.onload = resolve;
            image.onerror = () => reject(new Error('The diagram could not be drawn.'));
        });
        image.src = `data:image/svg+xml;charset=utf-8,${encodeURIComponent(text)}`;
        await loaded;

        const scale = Math.min(PNG_SCALE, PNG_MAX_SIDE / Math.max(width, height, 1));
        const canvas = document.createElement('canvas');
        canvas.width = Math.max(1, Math.ceil(width * scale));
        canvas.height = Math.max(1, Math.ceil(height * scale));
        const context = canvas.getContext('2d');
        context.fillStyle = backgroundColor();
        context.fillRect(0, 0, canvas.width, canvas.height);
        context.drawImage(image, 0, 0, canvas.width, canvas.height);
        return canvas.toDataURL('image/png').split(',')[1];
    } catch {
        return null;
    }
}

function fileNameOf(url) {
    try {
        const name = decodeURIComponent(new URL(url).pathname.split('/').pop() ?? '');
        return name || 'image';
    } catch {
        return 'image';
    }
}

async function save(target) {
    if (target.matches('.diagram')) {
        const svg = target.querySelector('svg');
        if (!svg) {
            return;
        }

        const exported = exportSvg(svg);
        const png = await rasterize(exported);
        send({ type: 'saveImage', name: `${target.dataset.kind}-diagram`, svg: exported.text, png });
        return;
    }

    const url = target.currentSrc || target.src;
    send({ type: 'saveImage', name: fileNameOf(url), url });
}

function onToolbarClick(event) {
    const action = event.target.closest('button')?.dataset.action;
    if (!action || !active) {
        return;
    }

    const target = active;
    switch (action) {
        case 'zoomIn':
            keepToolbarInPlace(() => setZoom(target, zoomOf(target) * ZOOM_STEP));
            break;
        case 'zoomOut':
            keepToolbarInPlace(() => setZoom(target, zoomOf(target) / ZOOM_STEP));
            break;
        case 'reset':
            keepToolbarInPlace(() => setZoom(target, 1));
            break;
        case 'save':
            save(target);
            break;
    }

    queuePlace();
}

/** Floats a small toolbar over the diagram or image under the pointer, to zoom it and to save it. */
export function installImageTools(root) {
    toolbar = createToolbar();
    toolbar.addEventListener('click', onToolbarClick);
    toolbar.addEventListener('pointerenter', () => clearTimeout(hideTimer));
    toolbar.addEventListener('pointerleave', scheduleHide);
    root.addEventListener('pointerover', event => {
        const target = event.target.closest?.(TARGET_SELECTOR);
        if (target && isLargeEnough(target)) {
            show(target);
        }
    });
    root.addEventListener('pointerout', event => {
        const next = event.relatedTarget;
        if (active && !active.contains(next) && !toolbar.contains(next)) {
            scheduleHide();
        }
    });
    addEventListener('scroll', queuePlace, { passive: true });
    addEventListener('resize', queuePlace);
}
