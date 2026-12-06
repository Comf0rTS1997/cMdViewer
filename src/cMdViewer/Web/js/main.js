import { applyAppearance, applyBottomInset, THEME_CHANGED } from './appearance.js';
import { onMessage, send } from './bridge.js';
import { installCopyButtons } from './copyButton.js';
import { rerenderDiagrams } from './diagrams.js';
import { DocumentView } from './documentView.js';
import { installImageTools } from './imageTools.js';
import { installInput } from './input.js';
import { runAllPending } from './lazy.js';
import { WindowedView } from './windowedView.js';

const root = document.getElementById('doc');
const view = new DocumentView(root, document.getElementById('doc-base'));
const windowed = new WindowedView(root, view);

// A windowed document only holds part of itself, so a jump to an id that is not in the page is left to the host.
const navigation = {
    scrollToId: id => (windowed.active ? windowed.scrollToId(id) : view.scrollToId(id)),
};

// Acknowledgements echo the load generation so the host can ignore late replies from a superseded load.
let generation = 0;

const handlers = {
    appearance: message => applyAppearance(message),
    begin: message => {
        windowed.stop();
        generation = message.generation;
        view.begin(message.baseUrl, message.keepPosition, message.patch === true);
    },
    beginWindowed: message => {
        generation = message.generation;
        windowed.begin(message);
    },
    chunk: message => windowed.receiveChunk(message),
    scrollToChunkHeading: message => windowed.scrollToChunkHeading(message),
    findHighlight: message => windowed.highlightFind(message),
    findClear: message => windowed.clearFind(message),
    section: message => {
        view.appendSection(message.html);
        send({ type: 'sectionAck', generation });
    },
    end: () => {
        view.end();
        send({ type: 'rendered', generation });
    },
    scrollToId: message => navigation.scrollToId(message.id),
    scrollBetween: message => view.scrollBetween(message.fromId, message.toId, message.fraction),
    bottomInset: message => applyBottomInset(message.inset),

    // Not awaited: a slow diagram must not hold up the message queue, and the host stops waiting after a timeout anyway.
    preparePrint: () => {
        view.flush();
        runAllPending().then(() => send({ type: 'printReady' }));
    },
};

// Messages are handled strictly in order, even though the host streams sections ahead of acknowledgements.
let queue = Promise.resolve();
onMessage(message => {
    queue = queue
        .then(() => handlers[message.type]?.(message))
        .catch(error => send({ type: 'error', message: String(error?.stack ?? error) }));
});

installInput(root, navigation);
installImageTools(root);
installCopyButtons(root);
document.addEventListener(THEME_CHANGED, rerenderDiagrams);
send({ type: 'ready' });
