"""Recolor the app icons in a disposable nightly checkout before packaging."""

import argparse
from pathlib import Path

from PIL import Image


def green(image):
    # Map the blue/violet backgrounds to Insiders green (~#24b47e).
    # Each row sums to one so the white glyph and neutral shadows stay intact.
    rgba = image.convert("RGBA")
    result = rgba.convert("RGB").convert("RGB", (
        0.65, 0.55, -0.20, 0,
        0.15, 0.20,  0.65, 0,
        0.50, 0.15,  0.35, 0,
    ))
    result.putalpha(rgba.getchannel("A"))
    return result


def recolor(path):
    with Image.open(path) as source:
        if source.format == "ICO":
            sizes = sorted(source.ico.sizes())
            frames = [green(source.ico.getimage(size)) for size in sizes]
            image = frames[-1]
            options = dict(sizes=sizes, append_images=frames[:-1])
        else:
            image = green(source)
            options = {}

    image.save(path, **options)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("platform", choices=("mac", "windows"))
    platform = parser.parse_args().platform
    if platform == "mac":
        assets = Path("mac/TinyClips/Assets.xcassets/AppIcon.appiconset")
        icons = list(assets.glob("icon_*.png"))
    else:
        assets = Path("windows/src/TinyClips.App/Assets")
        icons = [assets / "AppIcon.ico", assets / "TrayIcon.ico", assets / "AppIcon-512.png"]
        for pattern in ("*Logo*.png", "*Tile.*.png", "SplashScreen.*.png"):
            icons.extend(assets.glob(pattern))

    if not icons:
        raise FileNotFoundError(f"No app icons found in {assets}")
    for icon in icons:
        recolor(icon)
    print(f"Recolored {len(icons)} {platform} nightly icons")
