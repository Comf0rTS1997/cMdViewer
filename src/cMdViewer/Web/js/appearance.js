const BODY_FALLBACK = '"Segoe UI Variable Text", "Segoe UI", system-ui, sans-serif';
const CODE_FALLBACK = '"Cascadia Code", Consolas, monospace';

export const THEME_CHANGED = 'themechange';

function fontStack(name, fallback) {
    const safe = (name ?? '').replace(/["\\]/g, '').trim();
    return safe ? `"${safe}", ${fallback}` : fallback;
}

export function currentTheme() {
    return document.documentElement.dataset.theme;
}

/** Keeps the bottom of the document clear of the host's floating find box. */
export function applyBottomInset(inset) {
    document.documentElement.style.setProperty('--bottom-inset', `${inset}px`);
}

export function applyAppearance(settings) {
    const root = document.documentElement;
    const themeChanged = root.dataset.theme !== settings.theme;

    root.dataset.theme = settings.theme;
    root.style.setProperty('--font-body', fontStack(settings.bodyFont, BODY_FALLBACK));
    root.style.setProperty('--font-code', fontStack(settings.codeFont, CODE_FALLBACK));
    root.style.setProperty('--font-size', `${settings.fontSize}px`);
    if (settings.accent) {
        root.style.setProperty('--accent', settings.accent);
        root.style.setProperty('--link', settings.accent);
    }

    if (themeChanged) {
        document.dispatchEvent(new CustomEvent(THEME_CHANGED));
    }
}
