import createDotnetRuntime from './_framework/dotnet.js';

const progress = document.querySelector('#loading progress');
const { runMain, setModuleImports } = await createDotnetRuntime({
    onDownloadResourceProgress(loaded, total) {
        progress.max = Math.max(progress.max, total);
        progress.value = loaded;
    },
    onConfigLoaded(config) {
        // The reported total starts with just the first batch of downloads.
        progress.max = config.resources.assembly.length + config.resources.coreAssembly.length;
        // Standalone WASM doesn't load satellite assemblies by default. Fetch only the editor's best match.
        const resources = config.resources.satelliteResources;
        for (const tag of navigator.languages) {
            const locale = new Intl.Locale(tag);
            const { language, script, region } = locale.maximize();
            if (language === 'en') break;
            const catalog = [locale.baseName, `${language}-${script}`, `${language}-${region}`, language]
                .find(key => resources[key]?.some(asset => asset.name.startsWith(`${config.mainAssemblyName}.resources.`)));
            if (!catalog) continue;
            config.resources.satelliteResources = { [catalog]: resources[catalog] };
            config.loadAllSatelliteResources = true;
            config.applicationCulture = catalog === language ? tag : catalog;
            document.documentElement.lang = catalog;
            break;
        }
    }
});

const modals = [];
setModuleImports('navigation', {
    cover(previous) {
        const owner = previous.closest('[role="dialog"]') ?? previous;
        modals.push({ owner, trigger: document.activeElement });
        owner.inert = true;
    },
    show(page, title) {
        const dialog = page.closest('[role="dialog"]') ?? page;
        dialog.setAttribute('role', 'dialog');
        dialog.setAttribute('aria-modal', 'true');
        dialog.setAttribute('aria-label', title);
        dialog.tabIndex = -1;
        if (!dialog.contains(document.activeElement)) dialog.focus({ preventScroll: true });
        dialog.addEventListener('keydown', event => {
            if (event.key !== 'Escape' || event.defaultPrevented || event.isComposing || event.repeat) return;
            const cancel = dialog.querySelector('[data-automation-id="Cancel"]');
            if (!cancel) return;
            event.preventDefault();
            cancel.click();
        });
    },
    restore() {
        const { owner, trigger } = modals.pop();
        owner.inert = false;
        if (owner.contains(trigger)) trigger.focus({ preventScroll: true });
        // Applying a paint can replace the focused control when the inspector rebuilds.
        requestAnimationFrame(() => {
            if (owner.inert || document.activeElement !== document.body) return;
            const id = trigger.dataset.automationId;
            const target = id && owner.querySelector(`[data-automation-id="${CSS.escape(id)}"]`);
            (target || owner).focus({ preventScroll: true });
        });
    },
    offerDesktop(heading, detail, action, newTab, dismiss) {
        const trigger = document.querySelector('[data-automation-id="Export"]');
        const invite = document.getElementById('desktop-template').content.firstElementChild;
        if (!invite.showPopover) return;
        invite.querySelector('h2').textContent = heading;
        invite.querySelector('p').textContent = detail;
        invite.querySelector('button').ariaLabel = dismiss;
        const link = invite.querySelector('a');
        link.querySelector('span').textContent = action;
        link.title = newTab;
        link.onclick = () => invite.hidePopover();
        invite.addEventListener('focusout', event => {
            if (event.relatedTarget && !invite.contains(event.relatedTarget) && invite.matches(':popover-open'))
                invite.hidePopover();
        });
        // Keep the nonmodal popover inside the editor's accessible dialog and tab order.
        trigger.after(invite);
        trigger.focus({ preventScroll: true });
        invite.showPopover();
    }
});

const imageTypes = ['image/png', 'image/jpeg', 'image/webp'];
let selected;
setModuleImports('images', {
    onPaste(open) {
        document.addEventListener('paste', event => {
            if (modals.length || event.defaultPrevented || !event.clipboardData || document.querySelector('dialog[open]')) return;
            const button = document.querySelector('[data-automation-id="PasteImage"]');
            if (!button || button.closest('[inert]')) return;
            const files = [...event.clipboardData.files];
            const file = files.find(f => imageTypes.includes(f.type)) ?? files.find(f => f.type.startsWith('image/'));
            if (!file) return;
            event.preventDefault();
            button.focus({ preventScroll: true });
            open(file);
        });
    },
    async choose(maximum, paste, file) {
        selected = null;
        if (!paste) {
            file = await new Promise(resolve => {
                const input = document.createElement('input');
                input.type = 'file';
                input.accept = imageTypes.join(',');
                input.oncancel = () => resolve(null);
                input.onchange = () => resolve(input.files[0]);
                input.click();
            });
            if (!file) return 'cancel';
        } else if (!file) {
            // Only the explicit button reads the system clipboard. A paste event supplies its own file.
            if (!navigator.clipboard?.read) return 'blocked';
            try {
                const items = await navigator.clipboard.read();
                for (const item of items) {
                    const type = imageTypes.find(type => item.types.includes(type));
                    if (!type) continue;
                    file = await item.getType(type);
                    break;
                }
                if (!file) return items.some(item => item.types.some(type => type.startsWith('image/'))) ? 'unsupported' : 'empty';
            } catch (error) {
                if (error.name === 'NotAllowedError' || error.name === 'SecurityError') return 'blocked';
                throw error;
            }
        }
        if (paste && !imageTypes.includes(file.type)) return 'unsupported';
        if (file.size > maximum) return 'limit';
        selected = new Uint8Array(await file.arrayBuffer());
        return 'image';
    },
    take() {
        const bytes = selected;
        selected = null;
        return bytes;
    },
    download(bytes, type) {
        const anchor = document.createElement('a');
        const uri = URL.createObjectURL(new Blob([bytes], { type: 'image/' + type }));
        anchor.href = uri;
        anchor.download = 'Tiny Clips.' + type;
        setTimeout(() => URL.revokeObjectURL(uri), 60_000);
        anchor.click();
    }
});
await document.fonts.load('24px Symbols');
const exitCode = await runMain();
if (exitCode !== 0) throw new Error(`Editor startup failed (${exitCode}).`);
const paste = document.querySelector('[data-automation-id="PasteImage"]');
paste.dataset.shortcut = /Mac|iPhone|iPad/.test(navigator.platform) ? '⌘V' : 'Ctrl+V';
paste.setAttribute('aria-keyshortcuts', 'Meta+V Control+V');
document.getElementById('loading').remove();
