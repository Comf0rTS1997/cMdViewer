import { loadScript } from './loader.js';

const MAX_HIGHLIGHT_CHARS = 200_000;
const LANGUAGE_CLASS = /(?:^|\s)language-([\w+#.-]+)/;

// Languages commonly used in fences that highlight.js knows under another grammar.
const EXTRA_ALIASES = {
    xaml: 'xml', axaml: 'xml', csproj: 'xml', vbproj: 'xml', fsproj: 'xml', props: 'xml', targets: 'xml',
    config: 'xml', resx: 'xml', vue: 'xml', razor: 'xml', cshtml: 'xml', svg: 'xml',
    jsonc: 'json', json5: 'json', jsonl: 'json',
    pwsh: 'powershell', cmd: 'dos', bat: 'dos', batch: 'dos',
};

let highlighterReady = null;

function loadHighlighter() {
    highlighterReady ??= loadScript('highlight/highlight.min.js')
        .then(() => loadScript('highlight/language-map.js'))
        .then(() => window.hljs);
    return highlighterReady;
}

async function resolveLanguage(hljs, requested) {
    const name = EXTRA_ALIASES[requested] ?? requested;
    if (hljs.getLanguage(name)) {
        return name;
    }

    const file = self.hljsLanguageMap?.[name];
    if (!file) {
        return null;
    }

    await loadScript(`highlight/languages/${file}.min.js`);
    return hljs.getLanguage(name) ? name : null;
}

export async function highlightCode(code) {
    const requested = LANGUAGE_CLASS.exec(code.className)?.[1]?.toLowerCase();
    if (!requested || code.textContent.length > MAX_HIGHLIGHT_CHARS) {
        return;
    }

    try {
        const hljs = await loadHighlighter();
        const language = await resolveLanguage(hljs, requested);
        if (!language) {
            return;
        }

        code.innerHTML = hljs.highlight(code.textContent, { language, ignoreIllegals: true }).value;
        code.classList.add('hljs');
    } catch (error) {
        console.warn(`Syntax highlighting failed for "${requested}"`, error);
    }
}
