const database = 'tiny-clips-drafts';
const stores = ['drafts', 'images', 'previews'];
const markers = `${database}:`;
const pending = serial => `pending:${serial}`;
const published = (id, serial) => localStorage.getItem(markers + id) === `preview:${serial}`;

export function watch(refresh) {
    // The version marker doubles as a notification to other windows, even without BroadcastChannel.
    window.addEventListener('storage', ({ key, newValue }) => {
        if (key === null) refresh(null, false);
        else if (key.startsWith(markers)) refresh(key.slice(markers.length), newValue?.startsWith('pending:') === true);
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
            if (published(row.id, row.serial)) row.preview = await read(previews.get(row.id));
        }));
        return rows;
    });
    for (const row of entries) {
        if (row.preview && !published(row.id, row.serial)) delete row.preview;
    }
    return entries;
}

export const newImages = () => Object.create(null);
const imageRange = id => IDBKeyRange.bound([id], [id, []]);

async function matches(drafts, id, serial) {
    const previous = await read(drafts.get(id));
    return previous ? previous.serial === serial : serial === 0;
}

export function isCurrent(id, serial) {
    return transaction('readonly', drafts => matches(drafts, id, serial));
}

export function load(id, serial, keys) {
    return transaction('readonly', async (drafts, images) => {
        if (!await matches(drafts, id, serial)) return null;
        const data = newImages();
        await Promise.all(keys.map(async key => { data[key] = await read(images.get([id, key])); }));
        return data;
    });
}

// Check inside the same write transaction, including when another tab has deleted the draft.
function change(id, serial, apply) {
    return transaction('readwrite', async (drafts, images, previews) => {
        if (!await matches(drafts, id, serial)) return false;
        await apply(drafts, images, previews);
        return true;
    });
}

function setMarker(id, value) {
    const key = markers + id;
    try {
        localStorage.setItem(key, value);
    } catch (error) {
        // Even at quota we can revoke the previous marker and notify readers.
        localStorage.removeItem(key);
        throw error;
    }
}

export function hidePreview(id, serial) {
    if (published(id, serial) || localStorage.getItem(markers + id) === pending(serial)) {
        setMarker(id, pending(serial + 1));
    }
    return change(id, serial, (_, __, previews) => previews.delete(id));
}

export function save(id, serial, manifest, keys, added, preview, canPreview) {
    let created = false;
    return change(id, serial, async (drafts, images, previews) => {
        // Reserve the marker before storing media so denied site storage aborts this write too.
        setMarker(id, pending(serial + 1));
        created = serial === 0;
        const missing = new Set(keys);
        for (const key of await read(images.getAllKeys(imageRange(id)))) {
            if (!missing.delete(key[1])) images.delete(key);
        }
        for (const key of missing) {
            if (!added[key]) throw new Error('Missing draft image');
            images.add(added[key], [id, key]);
        }
        drafts.put({ id, serial: serial + 1, manifest }, id);
        if (preview && canPreview()) {
            await read(previews.put(preview, id));
            // A newer crop or mask may have arrived during the write. Retract the stale
            // preview in this transaction so no other tab can read it between saves.
            if (canPreview()) return;
        }
        previews.delete(id);
    }).catch(error => {
        if (created) localStorage.removeItem(markers + id);
        throw error;
    });
}

// A later edit may have already revoked this version in another window.
export function publish(id, serial, preview) {
    if (localStorage.getItem(markers + id) === pending(serial)) {
        setMarker(id, `${preview ? 'preview' : 'hidden'}:${serial}`);
    }
}

export async function rename(id, serial, manifest) {
    let preview;
    const changed = await change(id, serial, drafts => {
        preview = published(id, serial);
        setMarker(id, pending(serial + 1));
        drafts.put({ id, serial: serial + 1, manifest }, id);
    });
    if (changed) publish(id, serial + 1, preview);
    return changed;
}

export async function remove(id, serial) {
    const changed = await change(id, serial, (drafts, images, previews) => {
        drafts.delete(id);
        previews.delete(id);
        images.delete(imageRange(id));
    });
    if (changed) {
        // Removing a missing key emits no event, e.g. if only local storage was cleared.
        if (localStorage.getItem(markers + id) === null) setMarker(id, pending(serial));
        localStorage.removeItem(markers + id);
    }
    return changed;
}
