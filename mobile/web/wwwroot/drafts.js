const database = 'tiny-clips-drafts';
const stores = ['drafts', 'images', 'previews'];
let changes;

export function watch(refresh) {
    if ('BroadcastChannel' in globalThis) {
        changes = new BroadcastChannel(database);
        changes.onmessage = ({ data }) => refresh(data.id, data.previewOnly);
    }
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

export function list() {
    return transaction('readonly', async (drafts, _, previews) => {
        const entries = await read(drafts.getAll());
        return Promise.all(entries.map(async entry => ({ ...entry, preview: await read(previews.get(entry.id)) })));
    });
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
async function change(id, serial, apply, previewOnly = false) {
    const committed = await transaction('readwrite', async (drafts, images, previews) => {
        if (!await matches(drafts, id, serial)) return false;
        await apply(drafts, images, previews);
        return true;
    });
    if (committed) changes?.postMessage({ id, previewOnly });
    return committed;
}

export function hidePreview(id, serial) {
    return change(id, serial, (_, __, previews) => previews.delete(id), true);
}

export function save(id, serial, manifest, keys, added, preview, canPreview) {
    return change(id, serial, async (drafts, images, previews) => {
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
    });
}

export function rename(id, serial, manifest) {
    return change(id, serial, drafts => drafts.put({ id, serial: serial + 1, manifest }, id));
}

export function remove(id, serial) {
    return change(id, serial, (drafts, images, previews) => {
        drafts.delete(id);
        previews.delete(id);
        images.delete(imageRange(id));
    });
}
