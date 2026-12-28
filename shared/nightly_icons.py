"""Swap in the green Insiders app icons in a disposable nightly checkout before packaging."""

import argparse

from app_icons import generate


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("platform", choices=("mac", "windows"))
    generate("insiders", parser.parse_args().platform)
