// Loads vendor scripts and styles on first use so a plain document pays for none of them.
const vendorRoot = new URL('../vendor/', import.meta.url);
const loaded = new Map();

export function vendorUrl(path) {
    return new URL(path, vendorRoot).href;
}

function loadOnce(path, create) {
    if (!loaded.has(path)) {
        const promise = new Promise((resolve, reject) => {
            const element = create(vendorUrl(path));
            element.onload = resolve;
            element.onerror = () => {
                loaded.delete(path);
                reject(new Error(`Failed to load ${path}`));
            };
            document.head.append(element);
        });
        loaded.set(path, promise);
    }

    return loaded.get(path);
}

export function loadScript(path) {
    return loadOnce(path, url => Object.assign(document.createElement('script'), { src: url }));
}

export function loadStyle(path) {
    return loadOnce(path, url => Object.assign(document.createElement('link'), { rel: 'stylesheet', href: url }));
}
