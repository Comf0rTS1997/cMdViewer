import { send, sendWithFiles } from './bridge.js';

const ZOOM_WHEEL_STEP = 50;

const SHORTCUTS = [
    { match: e => e.ctrlKey && !e.altKey && e.key.toLowerCase() === 'o', name: 'open' },
    { match: e => e.ctrlKey && !e.altKey && e.key.toLowerCase() === 'f', name: 'find' },
    { match: e => e.ctrlKey && !e.altKey && e.key.toLowerCase() === 'p', name: 'print' },
    { match: e => e.ctrlKey && !e.altKey && e.key.toLowerCase() === 'e', name: 'toggleEdit' },
    { match: e => e.ctrlKey && !e.altKey && e.key.toLowerCase() === 's', name: 'save' },
    { match: e => e.ctrlKey && !e.altKey && e.key.toLowerCase() === 'b', name: 'toggleOutline' },
    { match: e => e.ctrlKey && !e.altKey && e.key === ',', name: 'settings' },
    { match: e => e.ctrlKey && !e.altKey && (e.key === '=' || e.key === '+'), name: 'zoomIn' },
    { match: e => e.ctrlKey && !e.altKey && (e.key === '-' || e.key === '_'), name: 'zoomOut' },
    { match: e => e.ctrlKey && !e.altKey && e.key === '0', name: 'zoomReset' },
    { match: e => e.key === 'F5' || (e.ctrlKey && e.key.toLowerCase() === 'r'), name: 'reload' },
    { match: e => e.altKey && e.key === 'ArrowLeft', name: 'back' },
    { match: e => e.altKey && e.key === 'ArrowRight', name: 'forward' },
    { match: e => e.ctrlKey && !e.altKey && e.key.toLowerCase() === 'w', name: 'closeTab' },
    { match: e => e.ctrlKey && !e.altKey && !e.shiftKey && (e.key === 'Tab' || e.key === 'PageDown'), name: 'nextTab' },
    { match: e => e.ctrlKey && !e.altKey && ((e.shiftKey && e.key === 'Tab') || (!e.shiftKey && e.key === 'PageUp')), name: 'previousTab' },
    { match: e => e.key === 'Escape', name: 'escape' },
];

function installZoomWheel() {
    let accumulated = 0;
    addEventListener('wheel', event => {
        if (!event.ctrlKey) {
            return;
        }

        event.preventDefault();
        accumulated += event.deltaY;
        while (Math.abs(accumulated) >= ZOOM_WHEEL_STEP) {
            send({ type: 'zoom', direction: accumulated < 0 ? 1 : -1 });
            accumulated -= Math.sign(accumulated) * ZOOM_WHEEL_STEP;
        }
    }, { passive: false });
}

function installShortcuts() {
    addEventListener('keydown', event => {
        const shortcut = SHORTCUTS.find(candidate => candidate.match(event));
        if (!shortcut) {
            return;
        }

        event.preventDefault();
        send({ type: 'shortcut', name: shortcut.name });
    });
}

function installLinks(root, view) {
    root.addEventListener('click', event => {
        const link = event.target.closest('a[href]');
        if (!link) {
            return;
        }

        event.preventDefault();
        const href = link.getAttribute('href');
        if (href.startsWith('#')) {
            view.scrollToId(decodeURIComponent(href.slice(1)));
            return;
        }

        send({ type: 'link', href });
    });
}

function installDropTarget() {
    const overlay = document.getElementById('drop-overlay');
    let depth = 0;

    addEventListener('dragenter', event => {
        event.preventDefault();
        depth++;
        overlay.hidden = false;
    });
    addEventListener('dragleave', () => {
        depth = Math.max(0, depth - 1);
        overlay.hidden = depth > 0 ? overlay.hidden : true;
    });
    addEventListener('dragover', event => event.preventDefault());
    addEventListener('drop', event => {
        event.preventDefault();
        depth = 0;
        overlay.hidden = true;
        if (event.dataTransfer?.files.length) {
            sendWithFiles('drop', event.dataTransfer.files);
        }
    });
}

export function installInput(root, view) {
    installZoomWheel();
    installShortcuts();
    installLinks(root, view);
    installDropTarget();
    addEventListener('contextmenu', event => {
        if (!window.getSelection()?.toString()) {
            event.preventDefault();
        }
    });
}
