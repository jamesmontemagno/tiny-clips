import { dotnet } from './_framework/dotnet.js';

const { runMain, setModuleImports } = await dotnet.create();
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
