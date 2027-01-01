import createDotnetRuntime from './_framework/dotnet.js';

const { runMain, setModuleImports } = await createDotnetRuntime({
    onConfigLoaded(config) {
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
    }
});

let selected;
setModuleImports('images', {
    choose(maximum) {
        selected = null;
        return new Promise((resolve, reject) => {
            const input = document.createElement('input');
            input.type = 'file';
            input.accept = 'image/png,image/jpeg,image/webp';
            input.oncancel = () => resolve(0);
            input.onchange = () => {
                const file = input.files[0];
                if (!file) return resolve(0);
                if (file.size > maximum) return resolve(-1);
                file.arrayBuffer().then(buffer => {
                    selected = new Uint8Array(buffer);
                    resolve(1);
                }, reject);
            };
            input.click();
        });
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
        anchor.click();
        setTimeout(() => URL.revokeObjectURL(uri), 60_000);
    }
});
await document.fonts.load('24px Symbols');
await runMain();
document.getElementById('loading')?.remove();
