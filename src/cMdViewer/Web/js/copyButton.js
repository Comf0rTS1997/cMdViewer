const FEEDBACK_MS = 1600;

async function writeToClipboard(text) {
    try {
        await navigator.clipboard.writeText(text);
    } catch {
        // Clipboard API can be refused without focus; fall back to a transient selection.
        const area = Object.assign(document.createElement('textarea'), { value: text });
        area.style.position = 'fixed';
        area.style.opacity = '0';
        document.body.append(area);
        area.select();
        document.execCommand('copy');
        area.remove();
    }
}

export function installCopyButtons(root) {
    root.addEventListener('click', async event => {
        const button = event.target.closest('.code-copy');
        if (!button) {
            return;
        }

        const code = button.closest('.code-block')?.querySelector('pre code');
        if (!code) {
            return;
        }

        await writeToClipboard(code.textContent);
        const label = button.querySelector('.code-copy-label');
        button.classList.add('copied');
        label.textContent = 'Copied';
        setTimeout(() => {
            button.classList.remove('copied');
            label.textContent = 'Copy';
        }, FEEDBACK_MS);
    });
}
