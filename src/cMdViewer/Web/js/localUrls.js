// Documents are served from https://drive-<letter>.local/ so relative and absolute local images both resolve.
const DRIVE_PATH = /^([A-Za-z]):[\\/]+(.*)$/;
const FILE_URL_DRIVE_PATH = /^\/([A-Za-z]):\/(.*)$/;

function driveUrl(letter, path) {
    const normalized = path.replace(/\\/g, '/');
    return `https://drive-${letter.toLowerCase()}.local/${normalized}`;
}

/** Maps file:// URLs and plain drive paths to the virtual host, or returns null when the value is not a local path. */
export function toVirtualHostUrl(value) {
    const plain = DRIVE_PATH.exec(value);
    if (plain) {
        return driveUrl(plain[1], plain[2]);
    }

    if (!value.toLowerCase().startsWith('file:')) {
        return null;
    }

    try {
        const url = new URL(value);
        const drive = FILE_URL_DRIVE_PATH.exec(url.pathname);
        return drive ? driveUrl(drive[1], drive[2]) : null;
    } catch {
        return null;
    }
}

export function rewriteLocalImages(root) {
    for (const image of root.querySelectorAll('img[src]')) {
        const mapped = toVirtualHostUrl(image.getAttribute('src'));
        if (mapped) {
            image.setAttribute('src', mapped);
        }
    }
}
