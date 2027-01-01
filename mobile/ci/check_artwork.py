"""Check the upload sizes and color formats with macOS' built-in image tools."""

from pathlib import Path
import subprocess

mobile = Path(__file__).resolve().parents[1]
store = mobile / 'store'


def check(path, size, alpha=False):
    expected = {'pixelWidth': str(size[0]), 'pixelHeight': str(size[1]), 'space': 'RGB',
                'bitsPerSample': '8', 'hasAlpha': 'yes' if alpha else 'no',
                'format': 'png' if path.suffix == '.png' else 'jpeg'}
    fields = [arg for key in expected for arg in ('-g', key)]
    result = subprocess.check_output(['sips', *fields, path], text=True)
    actual = dict(line.strip().split(': ', 1) for line in result.splitlines()[1:])
    if actual != expected:
        raise SystemExit(f'{path}: expected {expected}, got {actual}')


check(mobile / 'src/TinyClips.Mobile/Resources/appicon.png', (1024, 1024))
icon = store / 'google/icon.png'
check(icon, (512, 512), alpha=True)
if icon.stat().st_size > 1024 * 1024:
    raise SystemExit('Play icon exceeds 1 MiB.')
check(store / 'google/feature.png', (1024, 500))
for folder, size in {
    'apple/iphone': (1206, 2622), 'apple/iphone-large': (1320, 2868), 'apple/ipad': (2752, 2064),
    'apple/iphone-duo-outer': (1398, 2034), 'apple/iphone-duo-inner': (2853, 2007),
    'google/phone': (1080, 1920), 'google/tablet-7': (1920, 1080), 'google/tablet-10': (2560, 1440),
}.items():
    shots = sorted((store / folder).glob('*.jpg'))
    if not 4 <= len(shots) <= (8 if folder.startswith('google/') else 10):
        raise SystemExit(f'Unexpected number of screenshots in {folder}: {len(shots)}')
    for shot in shots:
        check(shot, size)
        if folder.startswith('google/') and shot.stat().st_size > 8_000_000:
            raise SystemExit(f'{shot}: Play screenshots must not exceed 8 MB.')
    print(f'{folder}: {len(shots)} screenshots at {size[0]} x {size[1]}')
