const database = 'tiny-clips-drafts';
const stores = ['drafts', 'images', 'previews'];
const markers = `${database}:`;
const versionKey = (id, version) => `${markers}${id}:${version}`;
const permit = key => `${key}:permit`;

// Each save has a fresh key. Publishing can never restore a permit revoked by another window.
function published({ id, version }) {
    const key = versionKey(id, version);
    return localStorage.getItem(key) === 'preview' && localStorage.getItem(permit(key)) !== null;
}

function revoke(key) {
    localStorage.removeItem(permit(key));
    localStorage.removeItem(key);
}

export function watch(refresh) {
    window.addEventListener('storage', ({ key, newValue }) => {
        if (key === null) refresh(null, false);
        else if (key.startsWith(markers)) {
            const [id] = key.slice(markers.length).split(':');
            // A new permit signals a write even if the writer can't publish a receipt after commit.
            if (newValue !== null) refresh(id, false);
            else if (key.endsWith(':permit')) refresh(id, true);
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

export function hidePreview(id, serial, version) {
    revoke(versionKey(id, version));
    return change(id, serial, (_, __, previews) => previews.delete(id));
}

export function save(id, serial, version, manifest, keys, added, preview, canPreview) {
    const candidate = versionKey(id, version);
    let reserved = false;
    return change(id, serial, async (drafts, images, previews, previous) => {
        if (previous) revoke(versionKey(id, previous.version));
        // Only this transaction issues the permit. Readers notified now serialize behind the write.
        localStorage.setItem(permit(candidate), '');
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
        if (preview && canPreview()) {
            await read(previews.put(preview, id));
            // A newer crop or mask may have arrived during the write. Retract the stale
            // preview in this transaction so no other tab can read it between saves.
            if (canPreview()) return;
        }
        previews.delete(id);
    }).catch(error => {
        if (reserved) revoke(candidate);
        throw error;
    });
}

export function publish(id, version, preview) {
    const key = versionKey(id, version);
    if (!preview) localStorage.removeItem(permit(key));
    localStorage.setItem(key, preview ? 'preview' : 'hidden');
    // Cleanup only. Even if revocation raced this write, the receipt alone cannot reveal pixels.
    if (localStorage.getItem(permit(key)) === null) localStorage.removeItem(key);
}

// Metadata changes notify other windows without ever granting a preview permit.
function notify(id) {
    const key = markers + id;
    localStorage.setItem(key, 'changed');
    localStorage.removeItem(key);
}

export function rename(id, serial, manifest) {
    return change(id, serial, (drafts, _, __, previous) => {
        drafts.put({ ...previous, serial: serial + 1, manifest }, id);
        notify(id);
    });
}

export function remove(id, serial) {
    return change(id, serial, (drafts, images, previews, previous) => {
        revoke(versionKey(id, previous.version));
        drafts.delete(id);
        previews.delete(id);
        images.delete(imageRange(id));
        notify(id);
    });
}
