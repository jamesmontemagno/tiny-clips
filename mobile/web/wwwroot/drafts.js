const database = 'tiny-clips-drafts';
const stores = ['drafts', 'images', 'previews'];
const markers = `${database}:`;
const versionKey = (id, version) => `${markers}${id}:${version}`;
const editKey = id => `${markers}${id}:edit`;
const blocked = new Set();
const requested = (id, version) => version && !blocked.has(id) && localStorage.getItem(editKey(id)) === version;
let channel;

// One revocable token per draft, not per serial. Only a user edit or explicit save can
// replace it, synchronously, even while an older write in another window is pending.
export function requestPreview(id, version) {
    const key = editKey(id);
    if (version) localStorage.setItem(key, version);
    else localStorage.removeItem(key);
    blocked.delete(id);
}

function revoke(id) {
    blocked.add(id);
    try { requestPreview(id, null); return true; }
    catch (error) {
        if (!(error instanceof DOMException)) throw error;
        console.warn('Cannot clear the browser draft preview marker.');
        return false;
    }
}

export async function retractPreview(id) {
    if (revoke(id)) return; // Removing a key still works at quota.
    try {
        if (!channel) throw new Error('Cannot notify open galleries');
        channel.postMessage({ id, hide: true });
    } finally {
        // Even if another window can't be reached, remove the stored preview regardless
        // of serial. Neither its document nor its source images belong to this cleanup.
        await transaction('readwrite', async (_, __, previews) => { previews.delete(id); });
    }
}

function published({ id, version }) {
    return localStorage.getItem(versionKey(id, version)) === 'preview' && requested(id, version);
}

export function watch(refresh) {
    if (typeof BroadcastChannel === 'function') {
        try { channel = new BroadcastChannel(database); }
        catch (error) {
            if (error.name !== 'SecurityError') throw error;
            console.warn('Browser draft channel unavailable.');
        }
    }
    if (channel) {
        channel.onmessage = ({ data: { id, hide = false } }) => {
            if (hide) revoke(id);
            refresh(id, hide);
        };
    } else window.addEventListener('focus', () => refresh(null, false));
    window.addEventListener('storage', ({ key, newValue }) => {
        if (key === null) refresh(null, false);
        else if (key.startsWith(markers)) {
            const [id] = key.slice(markers.length).split(':');
            if (key === editKey(id)) {
                blocked.delete(id);
                refresh(id, true);
            } else if (newValue !== null) refresh(id, false);
        }
    });
    document.addEventListener('visibilitychange', () => {
        if (!document.hidden) refresh(null, false);
    });
}

function connect() {
    return new Promise((resolve, reject) => {
        const request = indexedDB.open(database, 1);
        request.onupgradeneeded = () => {
            for (const name of stores) request.result.createObjectStore(name);
        };
        request.onsuccess = () => resolve(request.result);
        request.onerror = () => reject(request.error);
        request.onblocked = () => {
            request.onsuccess = () => request.result.close();
            reject(new Error('Draft storage blocked'));
        };
    });
}

function read(request) {
    return new Promise((resolve, reject) => {
        request.onsuccess = () => resolve(request.result);
        request.onerror = () => reject(request.error);
    });
}

// Await only IndexedDB requests inside the transaction. A successful put is not a commit.
async function transaction(mode, action) {
    const db = await connect();
    try {
        const tx = db.transaction(stores, mode);
        const committed = new Promise((resolve, reject) => {
            tx.oncomplete = resolve;
            tx.onabort = () => reject(tx.error ?? new Error('Draft transaction aborted'));
        });
        const work = action(tx.objectStore('drafts'), tx.objectStore('images'), tx.objectStore('previews'))
            .catch(error => {
                if (!tx.error) tx.abort();
                throw error;
            });
        const [result] = await Promise.all([work, committed]);
        return result;
    } finally {
        db.close();
    }
}

export async function list() {
    // WebKit starts delivering storage events only after a read, even in an empty gallery.
    const hasMarkers = localStorage.length > 0;
    const entries = await transaction('readonly', async (drafts, _, previews) => {
        const rows = await read(drafts.getAll());
        if (!hasMarkers) return rows;
        await Promise.all(rows.map(async row => {
            if (published(row)) row.preview = await read(previews.get(row.id));
        }));
        return rows;
    });
    for (const row of entries) {
        if (row.preview && !published(row)) delete row.preview;
    }
    return entries;
}

export const newImages = () => Object.create(null);
const imageRange = id => IDBKeyRange.bound([id], [id, []]);

function matches(previous, serial) {
    return previous ? previous.serial === serial : serial === 0;
}

export function isCurrent(id, serial) {
    return transaction('readonly', async drafts => matches(await read(drafts.get(id)), serial));
}

export function load(id, serial, keys) {
    return transaction('readonly', async (drafts, images) => {
        if (!matches(await read(drafts.get(id)), serial)) return null;
        const data = newImages();
        await Promise.all(keys.map(async key => { data[key] = await read(images.get([id, key])); }));
        return data;
    });
}

// Check inside the same write transaction, including when another tab has deleted the draft.
function change(id, serial, apply) {
    return transaction('readwrite', async (drafts, images, previews) => {
        const previous = await read(drafts.get(id));
        if (!matches(previous, serial)) return false;
        await apply(drafts, images, previews, previous);
        return true;
    });
}

export function hidePreview(id, serial) {
    return change(id, serial, (_, __, previews) => previews.delete(id));
}

export function save(id, serial, version, manifest, keys, added, preview, canPreview) {
    const candidate = versionKey(id, version);
    const eligible = () => canPreview() && requested(id, version);
    let reserved = false;
    return change(id, serial, async (drafts, images, previews, previous) => {
        if (previous) localStorage.removeItem(versionKey(id, previous.version));
        // Notify even if publication fails. Readers now serialize behind this write.
        localStorage.setItem(candidate, 'pending');
        reserved = true;
        const missing = new Set(keys);
        for (const key of await read(images.getAllKeys(imageRange(id)))) {
            if (!missing.delete(key[1])) images.delete(key);
        }
        for (const key of missing) {
            if (!added[key]) throw new Error('Missing draft image');
            images.add(added[key], [id, key]);
        }
        drafts.put({ id, serial: serial + 1, version, manifest }, id);
        if (preview && eligible()) {
            await read(previews.put(preview, id));
            // Retract pixels superseded while the write was pending, in the same transaction.
            if (eligible()) return;
        }
        previews.delete(id);
    }).catch(error => {
        if (reserved) localStorage.removeItem(candidate);
        throw error;
    });
}

export function publish(id, version, preview) {
    const key = versionKey(id, version);
    if (preview && requested(id, version)) {
        localStorage.setItem(key, 'preview');
        if (requested(id, version)) return;
    }
    // Cleanup only: a late receipt cannot restore the independent edit token.
    localStorage.removeItem(key);
}

// A notification must not grant preview permission or stop deletion at quota.
function notify(id) {
    if (channel) return channel.postMessage({ id });
    const key = markers + id;
    try {
        localStorage.setItem(key, 'changed');
        localStorage.removeItem(key);
    } catch (error) {
        if (error.name !== 'QuotaExceededError') throw error;
        console.warn('Browser draft notification skipped at quota. Other windows refresh on focus.');
    }
}

export function rename(id, serial, manifest) {
    return change(id, serial, (drafts, _, __, previous) => {
        drafts.put({ ...previous, serial: serial + 1, manifest }, id);
        notify(id);
    });
}

export function remove(id, serial) {
    return change(id, serial, (drafts, images, previews, previous) => {
        localStorage.removeItem(editKey(id));
        localStorage.removeItem(versionKey(id, previous.version));
        drafts.delete(id);
        previews.delete(id);
        images.delete(imageRange(id));
        notify(id);
    });
}
