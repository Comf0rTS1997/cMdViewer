// Thin wrapper over the WebView2 message channel so the rest of the code never touches window.chrome directly.
const host = window.chrome?.webview;

export function send(message) {
    host?.postMessage(message);
}

export function sendWithFiles(name, files) {
    host?.postMessageWithAdditionalObjects(name, files);
}

export function onMessage(handler) {
    host?.addEventListener('message', event => handler(event.data));
}
