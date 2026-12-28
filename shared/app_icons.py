"""Regenerates every TinyClips app icon (macOS + Windows) for a release channel.

Sizes above 32 px are cut from the 3D masters in shared/branding (rendered by
shared/branding/render-3d-icon.mjs). 32 px and below use the flat focus-bracket
mark, which stays legible where the 3D lighting would blur. The Windows tray
icon is always flat.

Run from the repo root (requires Pillow):
  python shared/app_icons.py                      # release icons, committed
  python shared/app_icons.py --channel insiders   # green icons, nightly CI only
"""
import argparse
import json
from pathlib import Path

from PIL import Image, ImageDraw, ImageFilter

BRANDING = Path("shared/branding")
MAC_ICONSET = Path("mac/TinyClips/Assets.xcassets/AppIcon.appiconset")
WIN_ASSETS = Path("windows/src/TinyClips.App/Assets")
DOCS_ICON = Path("docs/icon.png")
MASTERS = {"release": "app-icon-3d.png", "insiders": "app-icon-3d-insiders.png"}

FLAT_MAX = 32
ICO_SIZES = [16, 20, 24, 32, 40, 48, 64, 128, 256]
# macOS icon grid: the rounded square occupies 824/1024 of the canvas.
MAC_CONTENT_FRAC = 824 / 1024

# Flat mark: diagonal gradient with glyph proportions measured from the macOS icon.
GRADIENTS = {
    "release": ((62, 156, 254), (22, 110, 241)),  # #3E9CFE -> #166EF1
    "insiders": ((39, 182, 124), (49, 173, 132)),  # #27B67C -> #31AD84, the macOS nightly green
}
SPAN_FRAC = 0.56
STROKE_FRAC = 0.073
ARM_FRAC = 0.40
DOT_R_FRAC = 0.145
CORNER_FRAC = 0.225
WHITE = (255, 255, 255, 255)


def _gradient(s, top, bottom):
    # Diagonal top-left -> bottom-right blend.
    ramp = Image.new("L", (256, 256))
    ramp.putdata([(x + y) // 2 for y in range(256) for x in range(256)])
    ramp = ramp.resize((s, s), Image.BILINEAR)
    bands = [ramp.point(lambda v, a=a, b=b: round(a + (b - a) * v / 255)) for a, b in zip(top, bottom)]
    return Image.merge("RGBA", (*bands, Image.new("L", (s, s), 255)))


def _box(x0, y0, x1, y1):
    return [min(x0, x1), min(y0, y1), max(x0, x1), max(y0, y1)]


def flat_icon(size, channel="release"):
    ss = 4 if size <= 256 else 2
    s = size * ss
    img = Image.new("RGBA", (s, s), (0, 0, 0, 0))
    mask = Image.new("L", (s, s), 0)
    ImageDraw.Draw(mask).rounded_rectangle([0, 0, s - 1, s - 1], radius=s * CORNER_FRAC, fill=255)
    img.paste(_gradient(s, *GRADIENTS[channel]), (0, 0), mask)

    d = ImageDraw.Draw(img)
    span = s * SPAN_FRAC
    hs = span * STROKE_FRAC / 2.0
    arm = span * ARM_FRAC
    cc = s / 2.0
    g0, g1 = cc - span / 2.0, cc + span / 2.0
    for cx, cy, sx, sy in ((g0, g0, 1, 1), (g1, g0, -1, 1), (g0, g1, 1, -1), (g1, g1, -1, -1)):
        d.rounded_rectangle(_box(cx, cy - hs, cx + sx * arm, cy + hs), radius=hs, fill=WHITE)
        d.rounded_rectangle(_box(cx - hs, cy, cx + hs, cy + sy * arm), radius=hs, fill=WHITE)
        d.ellipse([cx - hs, cy - hs, cx + hs, cy + hs], fill=WHITE)
    rdot = span * DOT_R_FRAC
    d.ellipse([cc - rdot, cc - rdot, cc + rdot, cc + rdot], fill=WHITE)
    return img.resize((size, size), Image.LANCZOS)


class Icons:
    def __init__(self, channel):
        self.channel = channel
        self.master = Image.open(BRANDING / MASTERS[channel]).convert("RGBA")
        self._cache = {}

    def flat(self, size):
        return flat_icon(size, self.channel)

    def square(self, size):
        """Full-bleed rounded square: flat at small sizes, 3D above."""
        if size not in self._cache:
            self._cache[size] = self.flat(size) if size <= FLAT_MAX else self.master.resize((size, size), Image.LANCZOS)
        return self._cache[size]

    def mac(self, size):
        """macOS grid: inset rounded square, with a soft contact shadow for the 3D art."""
        canvas = Image.new("RGBA", (size, size), (0, 0, 0, 0))
        inner = max(1, round(size * MAC_CONTENT_FRAC))
        off = (size - inner) // 2
        if size <= FLAT_MAX:
            canvas.alpha_composite(self.flat(inner), (off, off))
            return canvas
        art = self.master.resize((inner, inner), Image.LANCZOS)
        shadow = Image.new("L", (size, size), 0)
        shadow.paste(art.getchannel("A"), (off, off + round(size * 0.012)))
        canvas.putalpha(shadow.filter(ImageFilter.GaussianBlur(size * 0.009)).point(lambda v: round(v * 0.3)))
        canvas.alpha_composite(art, (off, off))
        return canvas

    def wide(self, w, h):
        canvas = Image.new("RGBA", (w, h), (0, 0, 0, 0))
        canvas.alpha_composite(self.square(h), ((w - h) // 2, 0))
        return canvas


def save_ico(path, frames):
    frames[-1].save(path, format="ICO", sizes=[f.size for f in frames], append_images=frames[:-1])


def write_mac(icons):
    images = json.loads((MAC_ICONSET / "Contents.json").read_text())["images"]
    for entry in images:
        px = int(entry["size"].split("x")[0]) * int(entry["scale"].rstrip("x"))
        icons.mac(px).save(MAC_ICONSET / entry["filename"])
    print(f"Wrote {len(images)} {icons.channel} macOS icons")


def write_windows(icons):
    count = 0
    for path in sorted(WIN_ASSETS.iterdir()):
        suffix = path.suffix.lower()
        if suffix == ".ico":
            flat_only = path.name == "TrayIcon.ico"
            save_ico(path, [icons.flat(s) if flat_only else icons.square(s) for s in ICO_SIZES])
        elif suffix == ".png":
            with Image.open(path) as im:
                w, h = im.size
            (icons.square(w) if w == h else icons.wide(w, h)).save(path)
        else:
            continue
        count += 1
    print(f"Wrote {count} {icons.channel} Windows icons")


def generate(channel, platform="all"):
    icons = Icons(channel)
    if platform in ("mac", "all"):
        write_mac(icons)
    if platform in ("windows", "all"):
        write_windows(icons)
    if channel == "release" and platform == "all":
        icons.mac(1024).save(DOCS_ICON)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--channel", choices=sorted(MASTERS), default="release")
    parser.add_argument("--platform", choices=("mac", "windows", "all"), default="all")
    args = parser.parse_args()
    generate(args.channel, args.platform)
