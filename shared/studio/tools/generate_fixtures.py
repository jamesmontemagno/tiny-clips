#!/usr/bin/env python3
"""Generate Tiny Clips Studio shared golden fixtures.

This is a stdlib-only reference implementation of docs/studio-project-format.md
sections 5 to 8, including scene transitions (section 6.9) and speed in the time map (section 7),
of the scenes a new project gets from its recording (section 9.1), of the pointer Studio draws (section 6.11),
and of captions (section 15).
It intentionally does not import platform code.
"""

from __future__ import annotations

import argparse
import copy
import json
import math
import re
import shutil
import sys
from pathlib import Path


ROOT = Path(__file__).resolve().parents[3]
FIXTURES = ROOT / "shared" / "studio" / "fixtures"
CANVAS_DIR = FIXTURES / "canvas"
LAYOUT_DIR = FIXTURES / "layout"
TIMEMAP_DIR = FIXTURES / "timemap"
AUTOZOOM_DIR = FIXTURES / "autozoom"
RECORDING_DIR = FIXTURES / "recording"
CAPTIONS_DIR = FIXTURES / "captions"
CAPTION_FILES_DIR = FIXTURES / "captionfiles"
CAPTION_QUALITY_DIR = FIXTURES / "captionquality"
CAPTION_IMPORT_DIR = FIXTURES / "captionimport"
CURSOR_DIR = FIXTURES / "cursor"
FIXTURE_DIRS = [CANVAS_DIR, LAYOUT_DIR, TIMEMAP_DIR, AUTOZOOM_DIR, RECORDING_DIR, CAPTIONS_DIR, CAPTION_FILES_DIR, CAPTION_QUALITY_DIR, CAPTION_IMPORT_DIR, CURSOR_DIR]
STAMP = "2026-10-02T22:41:00Z"
EPS = 1e-9
CLAIMS = {}

VALID_ASPECTS = {"auto", "square", "landscape4x3", "landscape16x9", "portrait3x4", "portrait9x16"}
VALID_LAYOUTS = {"screen", "bubble", "sideBySide", "camera"}
VALID_SHAPES = {"circle", "roundedRectangle", "squircle", "rectangle"}
VALID_ANCHORS = {"topLeft", "topRight", "bottomLeft", "bottomRight"}
VALID_CAMERA_SIDES = {"leading", "trailing"}
VALID_FOCUS_MODES = {"point", "cursor"}
VALID_ZOOM_ORIGINS = {"manual", "auto"}
VALID_TRANSITIONS = {"cut", "morph"}

# Section 8: zoom suggestions.
SUGGEST_SCALE = 2
SUGGEST_LEAD = 0.6
SUGGEST_HOLD = 1.5
SUGGEST_JOIN = 4
SUGGEST_INSET = 0.15
SUGGEST_SHORTEST = 0.3
SUGGEST_EASE = 0.5

# Section 7: speed.
SPEED_SLOWEST = 0.25
SPEED_FASTEST = 8

# Section 9.1: scenes from the recording.
RECORDED_SCENE_SHORTEST = 0.3
RECORDED_MOVE = {"kind": "morph", "duration": 0.35}

# Section 15 of the format.
CAPTION_SHORTEST_PART = 0.1
CAPTION_SHORTEST = 0.7
CAPTION_LONGEST_LINE = 42
CAPTION_MOST_LINES = 2
CAPTION_FASTEST = 20
CAPTION_MOST_MOVED = 0.5
CAPTION_ROOM = 0.001
CAPTION_TIMING = re.compile(
    r"^\s*(?:([0-9]+):)?([0-9]{1,2}):([0-9]{2})[.,]([0-9]{1,3})\s*-->\s*(?:([0-9]+):)?([0-9]{1,2}):([0-9]{2})[.,]([0-9]{1,3})"
)
CAPTION_SRT_MARKUP = re.compile(r"</?(?:[bBiIuUsS]|[fF][oO][nN][tT])(?:\s[^<>]*)?>|\{\\[^{}]*\}")
CAPTION_VTT_MARKUP = re.compile(r"</?[A-Za-z][^<>]*>|<[0-9][0-9:.]*>")


class BoundaryLog:
    def __init__(self):
        self.exact = set()

    def compare(self, left, op, right, label):
        diff = left - right
        if diff == 0:
            self.exact.add(label)
        elif abs(diff) < EPS:
            raise AssertionError(f"near decision boundary in {label}: {left!r} {op} {right!r}")
        if op == ">":
            return left > right
        if op == ">=":
            return left >= right
        if op == "<":
            return left < right
        if op == "<=":
            return left <= right
        raise ValueError(op)


BOUNDARIES = BoundaryLog()


def gt(left, right, label):
    return BOUNDARIES.compare(left, ">", right, label)


def ge(left, right, label):
    return BOUNDARIES.compare(left, ">=", right, label)


def lt(left, right, label):
    return BOUNDARIES.compare(left, "<", right, label)


def le(left, right, label):
    return BOUNDARIES.compare(left, "<=", right, label)


def clamp(v, lo, hi):
    if v < lo:
        return lo
    if v > hi:
        return hi
    return v


def round_half_away_from_zero(v):
    if v >= 0:
        return math.floor(v + 0.5)
    return math.ceil(v - 0.5)


def even(v, label="even"):
    half = v / 2
    if half == math.floor(half) + 0.5:
        BOUNDARIES.exact.add(f"{label}: exact rounding midpoint {v}")
    return max(2, int(2 * round_half_away_from_zero(half)))


def rect(x, y, width, height):
    return {"x": x, "y": y, "width": width, "height": height}


def size(width, height):
    return {"width": width, "height": height}


def shadow(intensity, m):
    s = clamp(intensity, 0, 1)
    return {"blur": s * 0.04 * m, "offsetY": s * 0.012 * m, "opacity": s * 0.5}


DEFAULT_BACKGROUND = {
    "style": "gradient",
    "preset": "ocean",
    "primary": "#2687E8",
    "secondary": "#2EE0BF",
    "image": None,
}
DEFAULT_CANVAS = {"aspect": "auto", "padding": 0.06, "background": DEFAULT_BACKGROUND}
DEFAULT_SCREEN = {"cornerRadius": 0.02, "shadow": 0.5, "crop": None}
DEFAULT_CAMERA = {
    "shape": "circle",
    "cornerRadius": 0.12,
    "mirror": True,
    "borderWidth": 0,
    "borderColor": "#FFFFFF",
    "shadow": 0.35,
    "crop": None,
    "cutout": "none",
}
DEFAULT_BUBBLE = {"anchor": "bottomRight", "size": 0.24, "offsetX": 0, "offsetY": 0}
DEFAULT_SPLIT = {"cameraSide": "trailing", "cameraFraction": 0.3}
DEFAULT_TRANSITION = {"kind": "cut", "duration": 0.35}
DEFAULT_SCENE = {
    "start": 0,
    "layout": "bubble",
    "bubble": DEFAULT_BUBBLE,
    "split": DEFAULT_SPLIT,
    "transition": DEFAULT_TRANSITION,
}
DEFAULT_EDITS = {"trimStart": 0, "trimEnd": None, "cuts": [], "speed": []}
DEFAULT_ZOOM_FOCUS = {"mode": "point", "x": 0.5, "y": 0.5}
DEFAULT_ZOOM = {
    "start": 0,
    "end": 0,
    "scale": 2,
    "focus": DEFAULT_ZOOM_FOCUS,
    "easeIn": 0.5,
    "easeOut": 0.5,
    "origin": "manual",
}
DEFAULT_AUDIO = {"muted": False, "systemVolume": 1, "microphoneVolume": 1}
DEFAULT_OVERLAYS = {
    "clicks": {
        "enabled": True,
        "color": "#0A84FF",
        "size": 40,
        "strokeWidth": 3,
        "opacity": 0.85,
        "duration": 0.45,
    },
    "branding": False,
}

# Section 6.11: the pointer drawn by Studio.
DEFAULT_CURSOR_OVERLAY = {
    "enabled": True,
    "size": 1,
    "smoothing": 0.5,
    "hideWhenIdle": False,
    "idleDelay": 2,
}
CURSOR_MOST_SMOOTHING = 0.3
CURSOR_FADE = 0.25
CURSOR_SMALLEST = 0.25
CURSOR_LARGEST = 10
CURSOR_IDLE_LEAST = 0.5
CURSOR_IDLE_MOST = 10


ASPECTS = {
    "auto": None,
    "square": 1,
    "landscape4x3": 4 / 3,
    "landscape16x9": 16 / 9,
    "portrait3x4": 3 / 4,
    "portrait9x16": 9 / 16,
}


def enum(value, valid, default):
    return value if isinstance(value, str) and value in valid else default


def deep_merge(defaults, value):
    if value is None:
        return copy.deepcopy(defaults)
    if not isinstance(defaults, dict) or not isinstance(value, dict):
        return copy.deepcopy(value)
    merged = copy.deepcopy(defaults)
    for key, item in value.items():
        if key in merged:
            merged[key] = deep_merge(merged[key], item)
        else:
            merged[key] = copy.deepcopy(item)
    return merged


def normalize_canvas(value):
    canvas = deep_merge(DEFAULT_CANVAS, value)
    canvas["aspect"] = enum(canvas.get("aspect"), VALID_ASPECTS, "auto")
    return canvas


def normalize_screen(value):
    return deep_merge(DEFAULT_SCREEN, value)


def normalize_camera_style(value):
    camera = deep_merge(DEFAULT_CAMERA, value)
    camera["shape"] = enum(camera.get("shape"), VALID_SHAPES, "circle")
    return camera


def normalize_bubble(value):
    bubble = deep_merge(DEFAULT_BUBBLE, value)
    bubble["anchor"] = enum(bubble.get("anchor"), VALID_ANCHORS, "bottomRight")
    return bubble


def normalize_split(value):
    split = deep_merge(DEFAULT_SPLIT, value)
    split["cameraSide"] = enum(split.get("cameraSide"), VALID_CAMERA_SIDES, "trailing")
    return split


def normalize_scene(value):
    scene = deep_merge(DEFAULT_SCENE, value)
    scene["layout"] = enum(scene.get("layout"), VALID_LAYOUTS, "bubble")
    scene["bubble"] = normalize_bubble(scene.get("bubble"))
    scene["split"] = normalize_split(scene.get("split"))
    scene["transition"]["kind"] = enum(scene["transition"].get("kind"), VALID_TRANSITIONS, "cut")
    return scene


def normalize_edits(value):
    return deep_merge(DEFAULT_EDITS, value)


def normalize_zoom(value):
    z = deep_merge(DEFAULT_ZOOM, value)
    z["focus"]["mode"] = enum(z["focus"].get("mode"), VALID_FOCUS_MODES, "point")
    z["origin"] = enum(z.get("origin"), VALID_ZOOM_ORIGINS, "manual")
    return z


def zoom(start, end, **overrides):
    z = copy.deepcopy(DEFAULT_ZOOM)
    z["start"] = start
    z["end"] = end
    for key, value in overrides.items():
        if isinstance(value, dict) and isinstance(z.get(key), dict):
            z[key] = deep_merge(z[key], value)
        else:
            z[key] = value
    return z


def scene(**overrides):
    base = copy.deepcopy(DEFAULT_SCENE)
    for key, value in overrides.items():
        if isinstance(value, dict) and isinstance(base.get(key), dict):
            base[key] = deep_merge(base[key], value)
        else:
            base[key] = value
    return base


def project(
    pid,
    *,
    name,
    screen_size=(1920, 1080),
    screen_duration=20,
    camera_size=(1280, 720),
    camera_duration=20,
    camera_start=0,
    has_camera=True,
    canvas=None,
    screen_style=None,
    camera_style=None,
    scenes=None,
    zooms=None,
    edits=None,
    app_platform="windows",
    omit=None,
):
    omit = set(omit or [])
    p = {
        "schemaVersion": 1,
        "id": pid,
        "name": name,
        "createdAt": STAMP,
        "modifiedAt": STAMP,
        "lastOpenedAt": STAMP,
        "app": {"platform": app_platform, "version": "1.9.0"},
        "keepSources": False,
        "sources": {
            "screen": {
                "file": "screen.mp4",
                "width": screen_size[0],
                "height": screen_size[1],
                "frameRate": 30,
                "duration": screen_duration,
                "external": False,
            },
            "camera": None,
            "events": "events.json",
        },
        "canvas": deep_merge(DEFAULT_CANVAS, canvas or {}),
        "screen": deep_merge(DEFAULT_SCREEN, screen_style or {}),
        "camera": deep_merge(DEFAULT_CAMERA, camera_style or {}),
        "scenes": scenes if scenes is not None else [scene(layout="bubble" if has_camera else "screen")],
        "zooms": zooms if zooms is not None else [],
        "edits": deep_merge(DEFAULT_EDITS, edits or {}),
        "audio": copy.deepcopy(DEFAULT_AUDIO),
        "overlays": copy.deepcopy(DEFAULT_OVERLAYS),
        "exports": [],
    }
    if has_camera:
        p["sources"]["camera"] = {
            "file": "camera.mp4",
            "width": camera_size[0],
            "height": camera_size[1],
            "duration": camera_duration,
            "startOffset": camera_start,
        }
    for key in omit:
        if "." in key:
            target = p
            parts = key.split(".")
            for part in parts[:-1]:
                target = target[part]
            target.pop(parts[-1], None)
        else:
            p.pop(key, None)
    return p


def minimal_project(pid, *, screen_size=(1920, 1080), camera_size=(1280, 720), has_camera=True):
    sources = {"screen": {"width": screen_size[0], "height": screen_size[1], "duration": 20}}
    if has_camera:
        sources["camera"] = {"width": camera_size[0], "height": camera_size[1], "duration": 20}
    return {"id": pid, "sources": sources}


def get_sources_camera(p):
    return p.get("sources", {}).get("camera")


def get_canvas(p):
    return normalize_canvas(p.get("canvas"))


def get_screen_style(p):
    return normalize_screen(p.get("screen"))


def get_camera_style(p):
    return normalize_camera_style(p.get("camera"))


def get_edits(p):
    return normalize_edits(p.get("edits"))


def crop_upper_valid(sum_value, label):
    upper = 1 + EPS
    diff = sum_value - upper
    if diff == 0:
        BOUNDARIES.exact.add(f"{label}: exact crop slack boundary")
    elif abs(diff) < EPS:
        raise AssertionError(f"near crop slack boundary in {label}: {sum_value!r}")
    return sum_value <= upper


def valid_crop(crop, label="crop"):
    if crop is None:
        return False
    x = crop.get("x", 0)
    y = crop.get("y", 0)
    width = crop.get("width", 0)
    height = crop.get("height", 0)
    return (
        ge(x, 0, f"{label}.x>=0")
        and ge(y, 0, f"{label}.y>=0")
        and ge(width, 0.05, f"{label}.width>=0.05")
        and ge(height, 0.05, f"{label}.height>=0.05")
        and crop_upper_valid(x + width, f"{label}.x+width<=1+slack")
        and crop_upper_valid(y + height, f"{label}.y+height<=1+slack")
    )


def fit(aspect, r, label="fit"):
    rw = r["width"]
    rh = r["height"]
    if gt(rw / rh, aspect, f"{label}: rect aspect > content aspect"):
        h = rh
        w = h * aspect
    else:
        w = rw
        h = w / aspect
    return rect(r["x"] + (rw - w) / 2, r["y"] + (rh - h) / 2, w, h)


def screen_content_size(p):
    screen = p["sources"]["screen"]
    style = get_screen_style(p)
    crop = style.get("crop") if valid_crop(style.get("crop"), "screen crop") else None
    return (
        screen["width"] * (crop["width"] if crop else 1),
        screen["height"] * (crop["height"] if crop else 1),
    )


def natural_canvas(p):
    sw, sh = screen_content_size(p)
    aspect_name = get_canvas(p).get("aspect", "auto")
    a = ASPECTS[aspect_name]
    if a is None:
        w, h = sw, sh
    elif ge(sw / sh, a, f"natural {aspect_name}: source aspect >= target aspect"):
        w, h = sw, sw / a
    else:
        w, h = sh * a, sh
    return size(even(w, f"natural width {p.get('id', '')}"), even(h, f"natural height {p.get('id', '')}"))


def export_size_for_natural(natural, long_side_limit, label):
    w, h = natural["width"], natural["height"]
    scale = 1 if long_side_limit <= 0 else min(1, long_side_limit / max(w, h))
    return size(even(w * scale, f"{label} export width"), even(h * scale, f"{label} export height"))


def normalize_scenes(p):
    raw = p.get("scenes")
    if not raw:
        raw = [copy.deepcopy(DEFAULT_SCENE)]
    prepared = []
    for order, item in enumerate(raw):
        s = normalize_scene(item)
        start = s.get("start", 0)
        s["start"] = max(0, 0 if start is None else start)
        prepared.append((order, s))
    prepared.sort(key=lambda pair: pair[1]["start"])
    kept = []
    for _, s in prepared:
        if kept and s["start"] == kept[-1]["start"]:
            BOUNDARIES.exact.add("scene normalization: exact duplicate start")
            kept[-1] = s
        else:
            kept.append(s)
    kept[0]["start"] = 0
    return kept


def active_scene(p, t):
    scenes = normalize_scenes(p)
    index = 0
    if t >= 0:
        for i, s in enumerate(scenes):
            if s["start"] == t:
                BOUNDARIES.exact.add("scene selection: exact scene start")
            if s["start"] <= t:
                index = i
            else:
                break
    return index, scenes[index]


def camera_content_size_and_aspect(p):
    camera = get_sources_camera(p)
    style = get_camera_style(p)
    crop = style.get("crop") if valid_crop(style.get("crop"), "camera crop") else None
    cw = camera["width"] * (crop["width"] if crop else 1)
    ch = camera["height"] * (crop["height"] if crop else 1)
    return cw, ch, cw / ch


def camera_source_rect(p, camera_rect, label="camera source"):
    style = get_camera_style(p)
    c = style.get("crop") if valid_crop(style.get("crop"), "camera crop") else rect(0, 0, 1, 1)
    _, _, ac = camera_content_size_and_aspect(p)
    ad = camera_rect["width"] / camera_rect["height"]
    if gt(ac, ad, f"{label}: camera aspect > destination aspect"):
        k = ad / ac
        return rect(c["x"] + c["width"] * (1 - k) / 2, c["y"], c["width"] * k, c["height"])
    k = ac / ad
    return rect(c["x"], c["y"] + c["height"] * (1 - k) / 2, c["width"], c["height"] * k)


def screen_base_rect(p):
    style = get_screen_style(p)
    return style.get("crop") if valid_crop(style.get("crop"), "screen crop") else rect(0, 0, 1, 1)


def normalize_zooms(raw):
    prepared = []
    for item in raw or []:
        if item is None:
            continue
        z = normalize_zoom(item)
        z["start"] = max(0, z["start"])
        if le(z["end"], z["start"], "zoom normalization: end <= start"):
            continue
        prepared.append(z)
    prepared.sort(key=lambda z: z["start"])
    kept = []
    for z in prepared:
        if kept and z["start"] == kept[-1]["start"]:
            BOUNDARIES.exact.add("zoom normalization: exact duplicate start")
            kept[-1] = z
        else:
            kept.append(z)
    for index in range(len(kept) - 1):
        if lt(kept[index + 1]["start"], kept[index]["end"], "zoom normalization: next starts before previous ends"):
            kept[index]["end"] = kept[index + 1]["start"]
    return kept


def cursor_samples(events):
    raw = [s for s in ((events or {}).get("cursor") or []) if s is not None]
    raw.sort(key=lambda s: s.get("t", 0))
    return [(s.get("t", 0), clamp(s.get("x", 0), 0, 1), clamp(s.get("y", 0), 0, 1)) for s in raw]


def cursor_focus(samples, t):
    a = t - 0.5
    b = t + 0.5
    fx = 0.0
    fy = 0.0
    count = len(samples)
    for index, (sample_t, x, y) in enumerate(samples):
        start = -math.inf if index == 0 else sample_t
        until = math.inf if index == count - 1 else samples[index + 1][0]
        length = max(0.0, min(b, until) - max(a, start))
        fx += x * length
        fy += y * length
    return fx, fy


def zoom_focus(z, samples, t):
    focus = z["focus"]
    if focus["mode"] == "cursor" and samples:
        return cursor_focus(samples, t)
    return clamp(focus["x"], 0, 1), clamp(focus["y"], 0, 1)


def held_window(base, scale, fx, fy):
    s = clamp(scale, 1, 5)
    w = base["width"] / s
    h = base["height"] / s
    x = max(base["x"], min(fx - w / 2, base["x"] + base["width"] - w))
    y = max(base["y"], min(fy - h / 2, base["y"] + base["height"] - h))
    return rect(x, y, w, h)


def lerp_rect(a, b, k):
    return rect(*(a[key] + (b[key] - a[key]) * k for key in ("x", "y", "width", "height")))


def ease(u):
    return u * u * (3 - 2 * u)


def zoom_window(p, events, t):
    base = screen_base_rect(p)
    zooms = normalize_zooms(p.get("zooms"))
    active = None
    for index, z in enumerate(zooms):
        if ge(t, z["start"], "zoom selection: t >= start") and lt(t, z["end"], "zoom selection: t < end"):
            active = index
            break
    if active is None:
        return base

    z = zooms[active]
    samples = cursor_samples(events)
    chained_to_previous = active > 0 and zooms[active - 1]["end"] == z["start"]
    next_is_chained = active + 1 < len(zooms) and zooms[active + 1]["start"] == z["end"]
    if chained_to_previous or next_is_chained:
        BOUNDARIES.exact.add("zoom chaining: start equals previous end")
    ease_in = clamp(z["easeIn"], 0, 3)
    ease_out = 0 if next_is_chained else clamp(z["easeOut"], 0, 3)
    duration = z["end"] - z["start"]
    if gt(ease_in + ease_out, duration, "zoom easing: in + out > duration"):
        factor = duration / (ease_in + ease_out)
        ease_in *= factor
        ease_out *= factor

    held = held_window(base, z["scale"], *zoom_focus(z, samples, t))
    if t < z["start"] + ease_in:
        if chained_to_previous:
            previous = zooms[active - 1]
            origin = held_window(base, previous["scale"], *zoom_focus(previous, samples, t))
        else:
            origin = base
        return lerp_rect(origin, held, ease((t - z["start"]) / ease_in))
    if t > z["end"] - ease_out:
        return lerp_rect(base, held, ease((z["end"] - t) / ease_out))
    return held


def suggest_zooms(p, events):
    base = screen_base_rect(p)
    duration = p["sources"]["screen"]["duration"]
    raw = [c for c in ((events or {}).get("clicks") or []) if c is not None]
    raw.sort(key=lambda c: c.get("t", 0))
    clicks = []
    for c in raw:
        t, x, y = c.get("t", 0), c.get("x", 0), c.get("y", 0)
        if not (ge(t, 0, "suggest: click t >= 0") and le(t, duration, "suggest: click t <= duration")):
            continue
        inside_base = (
            ge(x, base["x"], "suggest: click x >= base left")
            and le(x, base["x"] + base["width"], "suggest: click x <= base right")
            and ge(y, base["y"], "suggest: click y >= base top")
            and le(y, base["y"] + base["height"], "suggest: click y <= base bottom")
        )
        if inside_base:
            clicks.append((t, x, y))

    groups = []
    for t, x, y in clicks:
        g = groups[-1] if groups else None
        if g is not None and le(t - g["last"], SUGGEST_JOIN, "suggest: click within join of the group"):
            w = held_window(base, SUGGEST_SCALE, g["x"], g["y"])
            inner = rect(
                w["x"] + SUGGEST_INSET * w["width"],
                w["y"] + SUGGEST_INSET * w["height"],
                (1 - 2 * SUGGEST_INSET) * w["width"],
                (1 - 2 * SUGGEST_INSET) * w["height"],
            )
            same_place = (
                ge(x, inner["x"], "suggest: click x >= inner left")
                and le(x, inner["x"] + inner["width"], "suggest: click x <= inner right")
                and ge(y, inner["y"], "suggest: click y >= inner top")
                and le(y, inner["y"] + inner["height"], "suggest: click y <= inner bottom")
            )
            if same_place:
                g["last"] = t
            else:
                g["end"] = max(t - SUGGEST_LEAD, (g["last"] + t) / 2)
                groups.append({"start": g["end"], "x": x, "y": y, "last": t, "end": None})
        else:
            groups.append({"start": max(0, t - SUGGEST_LEAD), "x": x, "y": y, "last": t, "end": None})

    suggestions = []
    for g in groups:
        end = g["end"] if g["end"] is not None else min(duration, g["last"] + SUGGEST_HOLD)
        if ge(end - g["start"], SUGGEST_SHORTEST, "suggest: group is long enough"):
            suggestions.append(
                {
                    "start": g["start"],
                    "end": end,
                    "scale": SUGGEST_SCALE,
                    "focus": {"mode": "point", "x": g["x"], "y": g["y"]},
                    "easeIn": SUGGEST_EASE,
                    "easeOut": SUGGEST_EASE,
                    "origin": "auto",
                }
            )

    manual = normalize_zooms(
        [
            z
            for z in (p.get("zooms") or [])
            if z is not None and enum(z.get("origin"), VALID_ZOOM_ORIGINS, "manual") != "auto"
        ]
    )
    return [
        s
        for s in suggestions
        if not any(
            lt(s["start"], m["end"], "suggest: suggestion starts before manual ends")
            and lt(m["start"], s["end"], "suggest: manual starts before suggestion ends")
            for m in manual
        )
    ]


def scene_frame(p, sc, t, canvas_size, events=None):
    """Sections 6.2 to 6.5: the layout of one scene at rest, at time t."""
    w, h = canvas_size["width"], canvas_size["height"]
    m = min(w, h)
    canvas = get_canvas(p)
    screen_style = get_screen_style(p)
    has_camera = get_sources_camera(p) is not None
    layout = sc.get("layout", "bubble") if has_camera else "screen"
    padding = clamp(canvas.get("padding", 0.06), 0, 0.4) * m
    content = rect(padding, padding, w - 2 * padding, h - 2 * padding)
    sw, sh = screen_content_size(p)
    screen_aspect = sw / sh
    rs = clamp(screen_style.get("cornerRadius", 0.02), 0, 0.2) * m
    screen_rect = None
    camera_rect = None

    if layout == "screen":
        screen_rect = fit(screen_aspect, content, "screen layout fit")
    elif layout == "bubble":
        screen_rect = fit(screen_aspect, content, "bubble screen fit")
        camera_style = get_camera_style(p)
        _, _, camera_aspect = camera_content_size_and_aspect(p)
        bubble = normalize_bubble(sc.get("bubble"))
        d = clamp(bubble.get("size", 0.24), 0.08, 0.6) * m
        shape = enum(camera_style.get("shape"), VALID_SHAPES, "circle")
        if shape in ("circle", "squircle"):
            bw = d
            bh = d
        else:
            bh = d
            bw = d * clamp(camera_aspect, 0.5, 2)
        if gt(bw, 0.9 * w, "bubble width > 0.9 * canvas width"):
            scale = 0.9 * w / bw
            bh *= scale
            bw = 0.9 * w
        gap = 0.03 * m
        anchor = bubble.get("anchor", "bottomRight")
        x = gap if anchor.endswith("Left") else w - gap - bw
        y = gap if anchor.startswith("top") else h - gap - bh
        x += bubble.get("offsetX", 0) * w
        y += bubble.get("offsetY", 0) * h
        camera_rect = rect(clamp(x, 0, w - bw), clamp(y, 0, h - bh), bw, bh)
    elif layout == "sideBySide":
        split = normalize_split(sc.get("split"))
        gap = 0.02 * m
        f = clamp(split.get("cameraFraction", 0.3), 0.15, 0.6)
        if ge(w, h, "sideBySide canvas width >= height"):
            cam_w = f * (content["width"] - gap)
            s = fit(screen_aspect, rect(0, 0, content["width"] - gap - cam_w, content["height"]), "side horizontal screen fit")
            x0 = content["x"] + (content["width"] - (s["width"] + gap + cam_w)) / 2
            y0 = content["y"] + (content["height"] - s["height"]) / 2
            if split.get("cameraSide", "trailing") == "trailing":
                screen_rect = rect(x0, y0, s["width"], s["height"])
                camera_rect = rect(x0 + s["width"] + gap, y0, cam_w, s["height"])
            else:
                camera_rect = rect(x0, y0, cam_w, s["height"])
                screen_rect = rect(x0 + cam_w + gap, y0, s["width"], s["height"])
        else:
            cam_h = f * (content["height"] - gap)
            s = fit(screen_aspect, rect(0, 0, content["width"], content["height"] - gap - cam_h), "side vertical screen fit")
            x0 = content["x"] + (content["width"] - s["width"]) / 2
            y0 = content["y"] + (content["height"] - (s["height"] + gap + cam_h)) / 2
            if split.get("cameraSide", "trailing") == "trailing":
                screen_rect = rect(x0, y0, s["width"], s["height"])
                camera_rect = rect(x0, y0 + s["height"] + gap, s["width"], cam_h)
            else:
                camera_rect = rect(x0, y0, s["width"], cam_h)
                screen_rect = rect(x0, y0 + cam_h + gap, s["width"], s["height"])
    elif layout == "camera":
        camera_rect = content

    screen_out = None
    if screen_rect is not None:
        screen_out = {
            "rect": screen_rect,
            "source": zoom_window(p, events, t),
            "cornerRadius": min(rs, min(screen_rect["width"], screen_rect["height"]) / 2),
            "shadow": shadow(screen_style.get("shadow", 0.5), m),
        }

    camera_out = None
    if camera_rect is not None:
        camera_style = get_camera_style(p)
        if layout == "bubble":
            shape = enum(camera_style.get("shape"), VALID_SHAPES, "circle")
            if shape in ("circle", "squircle"):
                corner_radius = min(camera_rect["width"], camera_rect["height"]) / 2
            elif shape == "roundedRectangle":
                corner_radius = clamp(camera_style.get("cornerRadius", 0.12), 0, 0.5) * min(
                    camera_rect["width"], camera_rect["height"]
                )
            else:
                corner_radius = 0
        else:
            corner_radius = min(rs, min(camera_rect["width"], camera_rect["height"]) / 2)
            shape = "roundedRectangle" if corner_radius > 0 else "rectangle"
        source = get_sources_camera(p)
        start_offset = source.get("startOffset", 0)
        tc = t - (0 if start_offset is None else start_offset)
        if tc == 0:
            BOUNDARIES.exact.add("camera timing: exact start")
        if tc == source["duration"]:
            BOUNDARIES.exact.add("camera timing: exact end")
        camera_out = {
            "rect": camera_rect,
            "source": camera_source_rect(p, camera_rect),
            "shape": shape,
            "cornerRadius": corner_radius,
            "mirror": camera_style.get("mirror", True),
            "borderWidth": clamp(camera_style.get("borderWidth", 0), 0, 0.02) * m,
            "shadow": shadow(camera_style.get("shadow", 0.35), m),
            "sourceTime": clamp(tc, 0, source["duration"]),
            "visible": 0 <= tc <= source["duration"],
        }

    if screen_out is not None:
        screen_out["opacity"] = 1
    if camera_out is not None:
        camera_out["opacity"] = 1
    return layout, screen_out, camera_out


def transition_length(scenes, index):
    """Section 6.9: how long the layers take to move into scene `index`. 0 for a cut and for the first scene."""
    if index < 1:
        return 0
    transition = scenes[index]["transition"]
    if transition["kind"] != "morph":
        return 0
    d = clamp(transition["duration"], 0, 2)
    if index + 1 < len(scenes):
        d = min(d, scenes[index + 1]["start"] - scenes[index]["start"])
    return d


def lerp(a, b, k):
    return a + (b - a) * k


def morph_radius(camera):
    """Section 6.9: the corner radius a camera has as one end of a move between two shapes."""
    if camera["shape"] == "squircle":
        return 0.22 * min(camera["rect"]["width"], camera["rect"]["height"])
    return camera["cornerRadius"]


def move_layer(origin, target, k):
    """Section 6.9: one layer on its way from the scene before (origin) to this scene (target)."""
    if origin is None and target is None:
        return None
    if origin is None:
        return {**target, "opacity": k}
    if target is None:
        return {**origin, "opacity": 1 - k}
    moved = dict(target)
    moved["rect"] = lerp_rect(origin["rect"], target["rect"], k)
    moved["cornerRadius"] = lerp(origin["cornerRadius"], target["cornerRadius"], k)
    moved["opacity"] = 1
    return moved


def resolve_layout(p, t, canvas_size, events=None):
    scenes = normalize_scenes(p)
    scene_index, sc = active_scene(p, t)
    layout, screen_out, camera_out = scene_frame(p, sc, t, canvas_size, events)

    d = transition_length(scenes, scene_index)
    if d > 0 and t >= 0 and lt(t, sc["start"] + d, "scene transition: t < start + duration"):
        if t == sc["start"]:
            BOUNDARIES.exact.add("scene transition: exact start")
        k = ease((t - sc["start"]) / d)
        _, origin_screen, origin_camera = scene_frame(p, scenes[scene_index - 1], t, canvas_size, events)
        both_cameras = origin_camera is not None and camera_out is not None
        screen_out = move_layer(origin_screen, screen_out, k)
        moved_camera = move_layer(origin_camera, camera_out, k)
        if both_cameras:
            moved_camera["source"] = camera_source_rect(p, moved_camera["rect"], "moving camera source")
            if origin_camera["shape"] != camera_out["shape"]:
                moved_camera["shape"] = "roundedRectangle"
                moved_camera["cornerRadius"] = lerp(morph_radius(origin_camera), morph_radius(camera_out), k)
        camera_out = moved_camera

    return {"sceneIndex": scene_index, "layout": layout, "screen": screen_out, "camera": camera_out}


def normalize_cursor_overlay(value):
    return deep_merge(DEFAULT_CURSOR_OVERLAY, value if isinstance(value, dict) else None)


def cursor_track(events):
    raw = [s for s in ((events or {}).get("cursor") or []) if s is not None]
    raw.sort(key=lambda s: s.get("t", 0))
    return [
        (
            s.get("t", 0),
            s.get("x", 0),
            s.get("y", 0),
            s.get("shape") if isinstance(s.get("shape"), str) else None,
            s.get("hidden") is True,
        )
        for s in raw
    ]


def sorted_clicks(events):
    raw = [c for c in ((events or {}).get("clicks") or []) if c is not None]
    raw.sort(key=lambda c: c.get("t", 0))
    return [(c.get("t", 0), c.get("x", 0), c.get("y", 0)) for c in raw]


def triangle_cdf(u):
    if u <= -1:
        return 0.0
    if u <= 0:
        return (u + 1) * (u + 1) / 2
    if u < 1:
        return 1 - (1 - u) * (1 - u) / 2
    return 1.0


def step_index(track, t):
    index = 0
    for i, sample in enumerate(track):
        if sample[0] <= t:
            index = i
        else:
            break
    return index


def smoothed_cursor(track, t, h):
    if h <= 0:
        sample = track[step_index(track, t)]
        return sample[1], sample[2]
    x = 0.0
    y = 0.0
    count = len(track)
    for index, sample in enumerate(track):
        start = -math.inf if index == 0 else sample[0]
        until = math.inf if index == count - 1 else track[index + 1][0]
        lo = triangle_cdf((start - t) / h) if start != -math.inf else 0.0
        hi = triangle_cdf((until - t) / h) if until != math.inf else 1.0
        weight = hi - lo
        x += sample[1] * weight
        y += sample[2] * weight
    return x, y


def pinned_cursor(track, clicks, t, h):
    x, y = smoothed_cursor(track, t, h)
    if h <= 0:
        return x, y
    for index, (tc, cx, cy) in enumerate(clicks):
        r = h
        if index > 0:
            r = min(r, (tc - clicks[index - 1][0]) / 2)
        if index + 1 < len(clicks):
            r = min(r, (clicks[index + 1][0] - tc) / 2)
        if r <= 0:
            continue
        d = abs(t - tc)
        if not lt(d, r, "cursor pin: |t - click| < radius"):
            continue
        sx, sy = smoothed_cursor(track, tc, h)
        w = ease(1 - d / r)
        x += w * (cx - sx)
        y += w * (cy - sy)
    return x, y


def cursor_idle_opacity(track, clicks, t, h, overlay):
    if overlay.get("hideWhenIdle") is not True:
        return 1.0
    idle = clamp(overlay["idleDelay"], CURSOR_IDLE_LEAST, CURSOR_IDLE_MOST)
    activity = [sample[0] for sample in track] + [c[0] for c in clicks]
    distance = math.inf
    for a in activity:
        lo = a - h
        hi = a + h + idle
        if t < lo:
            gap = lo - t
        elif t > hi:
            gap = t - hi
        else:
            gap = 0.0
        distance = min(distance, gap)
    return 1 - clamp(distance / CURSOR_FADE, 0, 1)


def cursor_state(p, events, t):
    """Section 6.11: the drawn pointer at source time t, or None."""
    if not events or ((events.get("capture") or {}).get("cursorInVideo")) is not False:
        return None
    overlay = normalize_cursor_overlay((p.get("overlays") or {}).get("cursor"))
    if overlay.get("enabled") is False:
        return None
    track = cursor_track(events)
    if not track:
        return None
    current = track[step_index(track, t)]
    shapes = {s.get("id"): s for s in (events.get("cursorShapes") or []) if isinstance(s, dict)}
    if current[4] or current[3] is None or current[3] not in shapes:
        return None
    h = CURSOR_MOST_SMOOTHING * clamp(overlay["smoothing"], 0, 1)
    clicks = sorted_clicks(events)
    x, y = pinned_cursor(track, clicks, t, h)
    opacity = cursor_idle_opacity(track, clicks, t, h, overlay)
    if opacity <= 0:
        return None
    return {"x": x, "y": y, "shape": current[3], "opacity": opacity}


def cursor_bounce(p, events, t):
    overlay = normalize_cursor_overlay((p.get("overlays") or {}).get("cursor"))
    if overlay.get("clickBounce") is not True:
        return 1.0

    amount = overlay.get("clickBounceAmount", 0.35)
    if not isinstance(amount, (int, float)) or isinstance(amount, bool) or not math.isfinite(amount):
        amount = 0.35
    amount = clamp(amount, 0.1, 0.8)
    style = overlay.get("clickBounceStyle", "pop")
    if style not in ("pop", "press", "spring"):
        style = "pop"

    clicks = sorted_clicks(events)
    if style in ("pop", "press"):
        pulses = []
        for click_time, _, _ in clicks:
            d = t - click_time
            if 0 <= d < 0.3:
                pulses.append(d / 0.1 if d < 0.1 else (0.3 - d) / 0.2)
        if not pulses:
            return 1.0
        pulse = ease(max(pulses))
        return 1 + amount * pulse if style == "pop" else 1 - amount * pulse

    active = []
    for click_time, _, _ in clicks:
        d = t - click_time
        if 0 <= d < 0.6:
            value = ease(d / 0.08) if d < 0.08 else math.exp(-7 * (d - 0.08)) * math.cos(2 * math.pi * 2.5 * (d - 0.08))
            active.append(value)
    if not active:
        return 1.0
    return 1 + amount * max(active, key=abs)


def cursor_draw(p, events, t, canvas_size):
    state = cursor_state(p, events, t)
    if state is None:
        return None
    frame = resolve_layout(p, t, canvas_size, events)
    screen = frame["screen"]
    if screen is None or screen["opacity"] <= 0:
        return None
    shape = next(s for s in events["cursorShapes"] if isinstance(s, dict) and s.get("id") == state["shape"])
    capture = events.get("capture") or {}
    source_width = p["sources"]["screen"]["width"]
    capture_width = capture.get("width") or 0
    ratio = source_width / capture_width if capture_width else 1
    source = screen["source"]
    r = screen["rect"]
    k = capture.get("scale", 1) * ratio * (r["width"] / (source["width"] * source_width))
    s = k * clamp(normalize_cursor_overlay(p["overlays"].get("cursor"))["size"], CURSOR_SMALLEST, CURSOR_LARGEST)
    s *= cursor_bounce(p, events, t)
    cx = r["x"] + (state["x"] - source["x"]) / source["width"] * r["width"]
    cy = r["y"] + (state["y"] - source["y"]) / source["height"] * r["height"]
    state["rect"] = rect(cx - shape["hotX"] * s, cy - shape["hotY"] * s, shape["width"] * s, shape["height"] * s)
    return state


def time_map(duration, edits):
    edits = normalize_edits(edits)
    start = clamp(edits.get("trimStart", 0), 0, duration)
    trim_end = duration if edits.get("trimEnd") is None else edits.get("trimEnd")
    end = clamp(trim_end, start, duration)
    cuts = []
    for cut in edits.get("cuts", []):
        s = clamp(cut["start"], start, end)
        e = clamp(cut["end"], start, end)
        if e > s:
            cuts.append([s, e])
    cuts.sort(key=lambda item: item[0])
    merged = []
    for s, e in cuts:
        if merged and s <= merged[-1][1]:
            if s == merged[-1][1]:
                BOUNDARIES.exact.add("time map: touching cuts merge")
            merged[-1][1] = max(merged[-1][1], e)
        else:
            merged.append([s, e])
    kept = []
    cursor = start
    for s, e in merged:
        if s > cursor:
            kept.append([cursor, s])
        cursor = max(cursor, e)
    if cursor < end:
        kept.append([cursor, end])
    pieces = time_pieces(kept, normalize_speed(edits))
    output_duration = 0
    for piece in pieces:
        output_duration = output_duration + at_rate(piece["end"] - piece["start"], piece["rate"])
    return start, [{"start": s, "end": e} for s, e in kept], pieces, output_duration


def at_rate(source_seconds, rate):
    """How long a stretch of the source lasts in the output. Dividing by 1 changes no number, and
    is left out so that a whole number stays written as one."""
    return source_seconds if rate == 1 else source_seconds / rate


def from_rate(output_seconds, rate):
    """How much of the source a stretch of output covers."""
    return output_seconds if rate == 1 else output_seconds * rate


def normalize_speed(edits):
    """The speed entries that count, in order and clear of each other, as [start, end, rate].

    The trim and the cuts play no part here, so the rate at a source time is the same wherever they are.
    """
    entries = []
    for entry in edits.get("speed", []):
        rate = entry.get("rate", 1)
        if isinstance(rate, bool) or not isinstance(rate, (int, float)) or not math.isfinite(rate) or rate <= 0:
            continue
        if rate < SPEED_SLOWEST or rate > SPEED_FASTEST:
            BOUNDARIES.exact.add("time map: a rate outside 0.25 to 8 is clamped")
        rate = clamp(rate, SPEED_SLOWEST, SPEED_FASTEST)
        s = entry.get("start", 0)
        e = entry.get("end", 0)
        if e > s and rate != 1:
            entries.append([s, e, rate])
    # sorted() is stable, so the file's order decides between entries with the same start and end.
    entries = sorted(entries, key=lambda item: (item[0], item[1]))
    result = []
    for s, e, rate in entries:
        if result and s < result[-1][1]:
            BOUNDARIES.exact.add("time map: a speed entry that overlaps the one before starts where that ends")
            s = result[-1][1]
        if e > s:
            result.append([s, e, rate])
    return result


def time_pieces(kept, speed):
    """The kept segments divided where the rate changes inside them."""
    pieces = []
    for s, e in kept:
        points = {s, e}
        for a, b, _ in speed:
            for point in (a, b):
                if s < point < e:
                    points.add(point)
        points = sorted(points)
        first = len(pieces)
        for a, b in zip(points, points[1:]):
            rate = 1
            for x, y, r in speed:
                if x <= a < y:
                    rate = r
                    break
            if len(pieces) > first and pieces[-1]["rate"] == rate:
                BOUNDARIES.exact.add("time map: neighbouring parts with the same rate are one piece")
                pieces[-1]["end"] = b
            else:
                pieces.append({"start": a, "end": b, "rate": rate})
    return pieces


def source_to_output(t, pieces, output_duration):
    if not pieces:
        return 0
    cumulative = 0
    for i, piece in enumerate(pieces):
        s, e, rate = piece["start"], piece["end"], piece["rate"]
        if t == s:
            BOUNDARIES.exact.add("time map: source query at segment start")
        if t == e:
            BOUNDARIES.exact.add("time map: source query at segment end")
        if t < s:
            return cumulative
        if s <= t < e:
            return cumulative + at_rate(t - s, rate)
        cumulative = cumulative + at_rate(e - s, rate)
        if i + 1 < len(pieces) and e <= t < pieces[i + 1]["start"]:
            return cumulative
    return output_duration


def output_to_source(u, start, pieces, output_duration):
    if not pieces:
        return start
    u = clamp(u, 0, output_duration)
    if u == output_duration:
        BOUNDARIES.exact.add("time map: output query at outputDuration")
    cumulative = 0
    for piece in pieces:
        s, e, rate = piece["start"], piece["end"], piece["rate"]
        length = at_rate(e - s, rate)
        if u == cumulative:
            BOUNDARIES.exact.add("time map: output query at segment start")
        if cumulative <= u < cumulative + length:
            return s + from_rate(u - cumulative, rate)
        cumulative = cumulative + length
    return pieces[-1]["end"]


def same_picture(a, b):
    """The same layout, and the bubble in the same place. Nothing else is changed by a recording."""
    return (
        a["layout"] == b["layout"]
        and a["bubble"]["anchor"] == b["bubble"]["anchor"]
        and a["bubble"]["offsetX"] == b["bubble"]["offsetX"]
        and a["bubble"]["offsetY"] == b["bubble"]["offsetY"]
    )


def scenes_from_recording(first, corners, markers, duration):
    """Section 9.1: the scenes a new project gets from what was changed while recording."""
    changes = []
    for index, entry in enumerate(corners):
        if math.isfinite(entry["t"]):
            changes.append((entry["t"], 0, index, "corner", entry["corner"]))
    for index, entry in enumerate(markers):
        if math.isfinite(entry["t"]):
            changes.append((entry["t"], 1, index, "layout", entry["layout"]))
    changes.sort(key=lambda change: change[:3])

    start = normalize_scene(first)
    start["start"] = 0
    scenes = [start]
    for t, _, _, kind, value in changes:
        last = scenes[-1]
        changed = copy.deepcopy(last)
        if kind == "layout":
            changed["layout"] = value
        elif last["bubble"]["anchor"] != value:
            # The offsets are from the corner the bubble was in, so they do not go with it.
            changed["bubble"]["anchor"] = value
            changed["bubble"]["offsetX"] = 0
            changed["bubble"]["offsetY"] = 0
        if same_picture(changed, last):
            continue
        if kind == "corner" and last["layout"] != "bubble":
            scenes[-1] = changed
            continue
        if lt(t, last["start"] + RECORDED_SCENE_SHORTEST, "recorded change soon after the last scene started"):
            scenes[-1] = changed
            if len(scenes) > 1 and same_picture(scenes[-1], scenes[-2]):
                scenes.pop()
            continue
        if gt(t, duration - RECORDED_SCENE_SHORTEST, "recorded change near the end of the recording"):
            continue
        changed["start"] = t
        changed["transition"] = copy.deepcopy(RECORDED_MOVE)
        scenes.append(changed)
    return scenes


def recording_fixture(description, duration, first, corners, markers):
    return {
        "description": description,
        "duration": duration,
        "first": normalize_scene(first),
        "cameraCorners": corners,
        "markers": markers,
        "expected": scenes_from_recording(first, corners, markers, duration),
    }


def corner(t, anchor):
    return {"t": t, "corner": anchor}


def marker(t, layout):
    return {"t": t, "layout": layout}


def layout_fixture(description, p, cases, events=None):
    natural = natural_canvas(p)
    fixture = {"description": description, "project": p}
    if events is not None:
        fixture["events"] = events
    fixture["naturalCanvas"] = natural
    fixture["cases"] = [
        {"time": t, "canvas": canvas, "expected": resolve_layout(p, t, canvas, events)} for t, canvas in cases
    ]
    return fixture


def autozoom_fixture(description, p, events):
    return {
        "description": description,
        "project": p,
        "events": events,
        "expected": {"zooms": suggest_zooms(p, events)},
    }


def events_file(*, clicks=None, cursor=None, kind="display", capture_size=(1920, 1080)):
    return {
        "schemaVersion": 1,
        "capture": {"width": capture_size[0], "height": capture_size[1], "scale": 1.0, "kind": kind},
        "clicks": clicks or [],
        "cursor": cursor or [],
        "cameraCorners": [],
        "markers": [],
    }


def click(t, x, y, button="left"):
    return {"t": t, "x": x, "y": y, "button": button}


def cursor_sample(t, x, y):
    return {"t": t, "x": x, "y": y}


def add_fixture(fixtures, filename, fixture, *, folder="layout", null=None, omitted=None, unknown=None):
    fixtures[filename] = fixture
    if null or omitted or unknown:
        CLAIMS[Path(folder) / filename] = {
            "null": null or [],
            "omitted": omitted or [],
            "unknown": unknown or {},
        }


def timemap_fixture(description, duration, edits, source_queries, output_queries):
    start, segments, pieces, output_duration = time_map(duration, edits)
    return {
        "description": description,
        "sourceDuration": duration,
        "edits": edits,
        "expected": {
            "outputDuration": output_duration,
            "segments": segments,
            "pieces": pieces,
            "sourceToOutput": [
                {"source": t, "output": source_to_output(t, pieces, output_duration)} for t in source_queries
            ],
            "outputToSource": [
                {"output": u, "source": output_to_source(u, start, pieces, output_duration)}
                for u in output_queries
            ],
        },
    }


def canvas_fixture(description, cases):
    return {
        "description": description,
        "cases": [
            {"natural": natural, "limit": limit, "expected": export_size_for_natural(natural, limit, description)}
            for natural, limit in cases
        ],
    }


def assert_equal(actual, expected, label):
    if actual != expected:
        raise AssertionError(f"{label}: expected {expected!r}, got {actual!r}")


def assert_close(actual, expected, label):
    if abs(actual - expected) > 1e-9:
        raise AssertionError(f"{label}: expected {expected!r}, got {actual!r}")


def generate_layouts():
    fixtures = {}

    p = project("00000000-0000-4000-8000-000000000001", name="Default 1080p screen", has_camera=False, scenes=[scene(layout="screen")])
    f = layout_fixture("Default look screen layout on a 1920x1080 source with explicit project properties.", p, [(0, size(1920, 1080))])
    assert_close(f["cases"][0]["expected"]["screen"]["rect"]["width"], 1689.6, "default screen fit width")
    fixtures["screen-default-1080p.json"] = f

    p = project(
        "00000000-0000-4000-8000-000000000002",
        name="Classic screen look",
        has_camera=False,
        canvas={"padding": 0, "background": {"style": "none", "preset": None, "primary": "#000000", "secondary": None}},
        screen_style={"cornerRadius": 0, "shadow": 0},
        scenes=[scene(layout="screen")],
    )
    f = layout_fixture("Classic flattened-recording look: no background, padding, radius, or shadow.", p, [(0, size(1920, 1080))])
    assert_equal(f["cases"][0]["expected"]["screen"]["cornerRadius"], 0, "classic radius")
    fixtures["screen-classic-look.json"] = f

    p = project(
        "00000000-0000-4000-8000-000000000003",
        name="Bubble anchors and shapes",
        scenes=[
            scene(start=0, layout="bubble", bubble={"anchor": "topLeft", "size": 0.24}),
            scene(start=2, layout="bubble", bubble={"anchor": "topRight", "size": 0.24}),
            scene(start=4, layout="bubble", bubble={"anchor": "bottomLeft", "size": 0.24}),
            scene(start=6, layout="bubble", bubble={"anchor": "bottomRight", "size": 0.24}),
        ],
    )
    f = layout_fixture(
        "Circle bubble with a 16:9 camera at all four anchors.",
        p,
        [(0, size(1920, 1080)), (2, size(1920, 1080)), (4, size(1920, 1080)), (6, size(1920, 1080))],
    )
    assert_equal([case["expected"]["camera"]["shape"] for case in f["cases"]], ["circle"] * 4, "circle anchors")
    fixtures["bubble-16x9-anchors-circle.json"] = f

    for idx, shape_name in enumerate(["roundedRectangle", "squircle", "rectangle"], start=4):
        p = project(
            f"00000000-0000-4000-8000-0000000000{idx:02d}",
            name=f"Bubble {shape_name}",
            camera_style={"shape": shape_name, "cornerRadius": 0.25, "borderWidth": 0.01},
            scenes=[scene(layout="bubble", bubble={"anchor": "bottomRight", "size": 0.24})],
        )
        f = layout_fixture(f"Bubble layout using the {shape_name} camera shape with a 16:9 camera.", p, [(0, size(1920, 1080))])
        assert_equal(f["cases"][0]["expected"]["camera"]["shape"], shape_name, f"{shape_name} branch")
        fixtures[f"bubble-16x9-shape-{shape_name}.json"] = f

    p = project(
        "00000000-0000-4000-8000-000000000007",
        name="Bubble camera aspects",
        camera_size=(1024, 768),
        camera_style={"shape": "roundedRectangle"},
        scenes=[scene(start=0, layout="bubble", bubble={"anchor": "bottomRight", "size": 0.25})],
    )
    f = layout_fixture("Rounded-rectangle bubble with a 4:3 camera, exercising aspect-based bubble width and source fill.", p, [(0, size(1920, 1080))])
    assert_close(f["cases"][0]["expected"]["camera"]["rect"]["width"], 360, "4:3 rounded width")
    fixtures["bubble-4x3-rounded-camera.json"] = f

    p = project(
        "00000000-0000-4000-8000-000000000008",
        name="Bubble portrait camera",
        camera_size=(600, 1600),
        camera_style={"shape": "roundedRectangle"},
        scenes=[scene(layout="bubble", bubble={"anchor": "bottomRight", "size": 0.3})],
    )
    f = layout_fixture("Rounded-rectangle bubble with a portrait camera, exercising the 0.5 minimum camera aspect clamp.", p, [(0, size(1920, 1080))])
    assert_close(f["cases"][0]["expected"]["camera"]["rect"]["width"], 162, "portrait 0.5 aspect clamp")
    fixtures["bubble-portrait-camera.json"] = f

    p = project(
        "00000000-0000-4000-8000-000000000009",
        name="Bubble clamp and size limits",
        camera_style={"shape": "roundedRectangle"},
        scenes=[
            scene(start=0, layout="bubble", bubble={"anchor": "bottomRight", "size": 0.01, "offsetX": 1, "offsetY": 1}),
            scene(start=3, layout="bubble", bubble={"anchor": "topLeft", "size": 1.2, "offsetX": -1, "offsetY": -1}),
        ],
    )
    f = layout_fixture("Bubble offsets clamp to canvas, size clamps below 0.08 and above 0.6.", p, [(0, size(1920, 1080)), (3, size(1920, 1080))])
    assert_close(f["cases"][0]["expected"]["camera"]["rect"]["height"], 86.4, "bubble min size clamp")
    assert_close(f["cases"][1]["expected"]["camera"]["rect"]["height"], 648, "bubble max size clamp")
    fixtures["bubble-clamps-and-size-limits.json"] = f

    p = project(
        "00000000-0000-4000-8000-000000000010",
        name="Bubble width limit",
        camera_size=(3840, 720),
        camera_style={"shape": "roundedRectangle"},
        scenes=[scene(layout="bubble", bubble={"anchor": "bottomRight", "size": 0.6})],
    )
    f = layout_fixture(
        "Wide rounded-rectangle camera has one case clearly under and one case clearly over the 0.9 * canvas width limit.",
        p,
        [(0, size(800, 480)), (0, size(600, 480))],
    )
    assert_close(f["cases"][0]["expected"]["camera"]["rect"]["width"], 576, "bubble width under limit")
    assert_close(f["cases"][1]["expected"]["camera"]["rect"]["width"], 540, "bubble width limit branch")
    assert_close(f["cases"][1]["expected"]["camera"]["rect"]["height"], 270, "bubble width limit scaled height")
    fixtures["bubble-width-limit.json"] = f

    p = project(
        "00000000-0000-4000-8000-000000000011",
        name="Bubble 4x3 circle mirror false",
        camera_size=(1024, 768),
        camera_style={"shape": "circle", "mirror": False},
        scenes=[scene(layout="bubble", bubble={"size": 0.25})],
    )
    f = layout_fixture("Circle bubble with a 4:3 camera and mirror false.", p, [(0, size(1920, 1080))])
    assert_equal(f["cases"][0]["expected"]["camera"]["mirror"], False, "mirror false")
    fixtures["bubble-4x3-circle-mirror-false.json"] = f

    p = project(
        "00000000-0000-4000-8000-000000000012",
        name="Bubble 4x3 rectangle",
        camera_size=(1024, 768),
        camera_style={"shape": "rectangle"},
        scenes=[scene(layout="bubble", bubble={"size": 0.25})],
    )
    f = layout_fixture("Rectangle bubble with a 4:3 camera.", p, [(0, size(1920, 1080))])
    assert_equal(f["cases"][0]["expected"]["camera"]["shape"], "rectangle", "4:3 rectangle")
    fixtures["bubble-4x3-rectangle.json"] = f

    for name, screen_size, aspect in [
        ("1080p", (1920, 1080), "auto"),
        ("ultrawide", (3440, 1440), "auto"),
        ("portrait-in-landscape", (1080, 1920), "landscape16x9"),
    ]:
        p = project(
            f"00000000-0000-4000-8000-0000000001{len(fixtures) % 10}",
            name=f"Side by side {name}",
            screen_size=screen_size,
            canvas={"aspect": aspect},
            scenes=[
                scene(start=0, layout="sideBySide", split={"cameraSide": "trailing", "cameraFraction": 0.3}),
                scene(start=2, layout="sideBySide", split={"cameraSide": "leading", "cameraFraction": 0.3}),
            ],
        )
        n = natural_canvas(p)
        f = layout_fixture(f"Horizontal side-by-side trailing and leading on {name} screen content.", p, [(0, n), (2, n)])
        assert_equal([case["expected"]["layout"] for case in f["cases"]], ["sideBySide", "sideBySide"], f"side {name}")
        fixtures[f"side-by-side-horizontal-{name}.json"] = f

    p = project(
        "00000000-0000-4000-8000-000000000014",
        name="Side by side vertical",
        canvas={"aspect": "portrait9x16"},
        scenes=[
            scene(start=0, layout="sideBySide", split={"cameraSide": "trailing", "cameraFraction": 0.3}),
            scene(start=2, layout="sideBySide", split={"cameraSide": "leading", "cameraFraction": 0.3}),
        ],
    )
    f = layout_fixture("Vertical side-by-side trailing and leading on a portrait9x16 canvas.", p, [(0, natural_canvas(p)), (2, natural_canvas(p))])
    assert_equal(f["cases"][0]["expected"]["screen"]["rect"]["y"] < f["cases"][0]["expected"]["camera"]["rect"]["y"], True, "vertical trailing")
    fixtures["side-by-side-vertical-portrait.json"] = f

    p = project(
        "00000000-0000-4000-8000-000000000015",
        name="Side by side square fractions",
        scenes=[
            scene(start=0, layout="sideBySide", split={"cameraSide": "trailing", "cameraFraction": 0.15}),
            scene(start=1, layout="sideBySide", split={"cameraSide": "trailing", "cameraFraction": 0.45}),
            scene(start=2, layout="sideBySide", split={"cameraSide": "trailing", "cameraFraction": 0.6}),
        ],
    )
    f = layout_fixture("Square canvas takes horizontal sideBySide branch with cameraFraction 0.15, 0.45, and 0.6.", p, [(0, size(1000, 1000)), (1, size(1000, 1000)), (2, size(1000, 1000))])
    assert_equal(all(case["expected"]["screen"]["rect"]["x"] < case["expected"]["camera"]["rect"]["x"] for case in f["cases"]), True, "square horizontal branch")
    fixtures["side-by-side-square-fractions.json"] = f

    for aspect in ["square", "landscape4x3", "landscape16x9", "portrait3x4", "portrait9x16"]:
        p = project(f"00000000-0000-4000-8000-0000000002{len(fixtures) % 10}", name=f"Aspect wider {aspect}", screen_size=(3000, 1000), has_camera=False, canvas={"aspect": aspect}, scenes=[scene(layout="screen")])
        fixtures[f"canvas-aspect-wider-{aspect}.json"] = layout_fixture(f"Natural canvas for {aspect} with source wider than the target aspect.", p, [(0, natural_canvas(p))])
    for aspect in ["square", "landscape4x3", "landscape16x9", "portrait3x4", "portrait9x16"]:
        p = project(f"00000000-0000-4000-8000-0000000003{len(fixtures) % 10}", name=f"Aspect narrower {aspect}", screen_size=(1000, 3000), has_camera=False, canvas={"aspect": aspect}, scenes=[scene(layout="screen")])
        fixtures[f"canvas-aspect-narrower-{aspect}.json"] = layout_fixture(f"Natural canvas for {aspect} with source narrower than the target aspect.", p, [(0, natural_canvas(p))])

    p = project("00000000-0000-4000-8000-000000000026", name="Valid crop with fractional midpoint", screen_size=(1001, 1001), camera_size=(1001, 751), canvas={"aspect": "landscape16x9"}, screen_style={"crop": rect(0.25, 0.25, 0.5, 0.5)}, camera_style={"crop": rect(0.2, 0.1, 0.6, 0.8), "shape": "roundedRectangle"}, scenes=[scene(layout="bubble", bubble={"size": 0.3})])
    f = layout_fixture("Valid screen and camera crops affect natural size, screen source, camera aspect, and camera source.", p, [(0, natural_canvas(p))])
    assert_equal(f["cases"][0]["expected"]["screen"]["source"], rect(0.25, 0.25, 0.5, 0.5), "valid crop source")
    fixtures["valid-crops-fractional-midpoints.json"] = f

    for pid, dims in [("027", (1001, 1081)), ("028", (1441, 1001))]:
        p = project(f"00000000-0000-4000-8000-000000000{pid}", name=f"Half away natural {dims[0]}x{dims[1]}", screen_size=dims, has_camera=False, scenes=[scene(layout="screen")])
        f = layout_fixture("Aspect auto with odd integer natural dimensions exercises exact half-away-from-zero even() rounding.", p, [(0, natural_canvas(p))])
        assert_equal(f["naturalCanvas"], size(even(dims[0], "assert odd width"), even(dims[1], "assert odd height")), "odd auto natural")
        fixtures[f"natural-even-half-away-auto-{dims[0]}x{dims[1]}.json"] = f

    p = project("00000000-0000-4000-8000-000000000029", name="No camera fallback with omitted defaults", has_camera=False, scenes=[scene(start=0, layout="bubble"), scene(start=2, layout="sideBySide"), scene(start=4, layout="camera")], omit=["canvas", "screen"])
    f = layout_fixture("A project with no camera resolves bubble, sideBySide, and camera scene requests as screen with camera null; deliberately omits optional canvas and screen properties to exercise defaults.", p, [(0, size(1920, 1080)), (2, size(1920, 1080)), (4, size(1920, 1080))])
    assert_equal([case["expected"]["layout"] for case in f["cases"]], ["screen", "screen", "screen"], "no camera fallback")
    add_fixture(fixtures, "no-camera-layouts-fallback-to-screen.json", f, omitted=["project.canvas", "project.screen"])

    for offset, label in [(1.5, "positive"), (-1.5, "negative")]:
        p = project(f"00000000-0000-4000-8000-00000000003{0 if offset > 0 else 1}", name=f"Camera timing {label}", camera_duration=5, camera_start=offset, scenes=[scene(layout="camera" if offset > 0 else "bubble")])
        times = [offset - 0.1, offset, offset + 2.5, offset + 5, offset + 5.1]
        f = layout_fixture(f"Camera visibility and sourceTime with a {label} startOffset before, at, inside, at end, and after range.", p, [(t, size(1920, 1080)) for t in times])
        assert_equal([case["expected"]["camera"]["visible"] for case in f["cases"]], [False, True, True, True, False], f"camera timing {label}")
        fixtures[f"camera-timing-{label}-start-offset.json"] = f

    p = project("00000000-0000-4000-8000-000000000032", name="Scene normalization", scenes=[scene(start=5, layout="camera"), scene(start=-2, layout="screen"), scene(start=3, layout="bubble", bubble={"anchor": "topLeft"}), scene(start=3, layout="sideBySide", split={"cameraSide": "leading"}), scene(start=10, layout="bubble", bubble={"anchor": "bottomLeft"})])
    f = layout_fixture("Unsorted scenes, duplicate starts, negative start normalization, t < 0, and exact boundaries.", p, [(-1, size(1920, 1080)), (0, size(1920, 1080)), (3, size(1920, 1080)), (5, size(1920, 1080)), (10, size(1920, 1080))])
    assert_equal([case["expected"]["sceneIndex"] for case in f["cases"]], [0, 0, 1, 2, 3], "scene normalization indexes")
    fixtures["scene-normalization-unsorted-duplicates.json"] = f

    p = project("00000000-0000-4000-8000-000000000033", name="Styling clamps", canvas={"padding": 0.9}, screen_style={"cornerRadius": 9, "shadow": 2, "crop": rect(0.96, 0, 0.05, 1)}, camera_style={"cornerRadius": 9, "borderWidth": 1, "shadow": -1, "shape": "roundedRectangle", "crop": rect(-0.1, 0, 0.5, 0.5)}, scenes=[scene(layout="sideBySide", split={"cameraFraction": 1.5})])
    f = layout_fixture("Out-of-range padding, radii, shadows, border width, cameraFraction, and invalid screen/camera crops clamp or are ignored at use.", p, [(0, size(1920, 1080))])
    assert_close(f["cases"][0]["expected"]["camera"]["borderWidth"], 21.6, "border clamp")
    fixtures["style-and-field-clamps.json"] = f

    p = project("00000000-0000-4000-8000-000000000034", name="Scale invariance and arbitrary canvas", scenes=[scene(layout="bubble", bubble={"anchor": "bottomRight", "size": 0.24})])
    n = natural_canvas(p)
    f = layout_fixture("Same project resolved at natural, half, double, square, and portrait canvases.", p, [(0, n), (0, size(n["width"] / 2, n["height"] / 2)), (0, size(n["width"] * 2, n["height"] * 2)), (0, size(1000, 1000)), (0, size(720, 1280))])
    assert_close(f["cases"][1]["expected"]["camera"]["rect"]["width"] * 2, f["cases"][0]["expected"]["camera"]["rect"]["width"], "scale half")
    fixtures["scale-invariance-multiple-canvases.json"] = f

    p = minimal_project("00000000-0000-4000-8000-000000000035")
    f = layout_fixture("Minimal project with only required screen and camera properties; every optional value defaults.", p, [(0, size(1920, 1080))])
    assert_equal(f["cases"][0]["expected"]["layout"], "bubble", "minimal default bubble")
    add_fixture(
        fixtures,
        "minimal-project-all-defaults.json",
        f,
        omitted=[
            "project.schemaVersion",
            "project.canvas",
            "project.screen",
            "project.camera",
            "project.scenes",
            "project.zooms",
            "project.edits",
            "project.audio",
            "project.overlays",
            "project.exports",
        ],
    )

    p = minimal_project("00000000-0000-4000-8000-000000000036", has_camera=False)
    f = layout_fixture("Minimal project with sources.camera omitted entirely resolves default no-camera screen layout.", p, [(0, size(1920, 1080))])
    assert_equal(f["cases"][0]["expected"]["camera"], None, "minimal no camera")
    add_fixture(fixtures, "minimal-project-no-camera.json", f, omitted=["project.sources.camera"])

    p = project("00000000-0000-4000-8000-000000000037", name="Empty scenes", scenes=[])
    f = layout_fixture("An empty scenes array normalizes to one default bubble scene at bottomRight with size 0.24.", p, [(0, size(1920, 1080))])
    assert_equal(f["cases"][0]["expected"]["layout"], "bubble", "empty scenes default layout")
    fixtures["scenes-empty.json"] = f

    p = project("00000000-0000-4000-8000-000000000038", name="Tolerant enums", canvas={"aspect": "cinemascope"}, camera_style={"shape": "hexagon"}, scenes=[scene(start=0, layout="nonsense", bubble={"anchor": "middle"}), scene(start=2, layout="sideBySide", split={"cameraSide": "center"}), scene(start=4, layout="bubble", bubble={"anchor": "topLeft"})])
    f = layout_fixture("Unrecognized enum strings read as defaults for canvas.aspect, camera.shape, scene.layout, bubble.anchor, and split.cameraSide.", p, [(0, size(1920, 1080)), (2, size(1920, 1080)), (4, size(1920, 1080))])
    assert_equal(f["naturalCanvas"], size(1920, 1080), "unknown aspect default auto")
    assert_equal(f["cases"][0]["expected"]["layout"], "bubble", "unknown layout default")
    assert_equal(f["cases"][0]["expected"]["camera"]["shape"], "circle", "unknown shape default")
    assert_equal(f["cases"][1]["expected"]["camera"]["rect"]["x"] > f["cases"][1]["expected"]["screen"]["rect"]["x"], True, "unknown cameraSide trailing")
    add_fixture(
        fixtures,
        "tolerant-enums.json",
        f,
        unknown={
            "project.canvas.aspect": "cinemascope",
            "project.camera.shape": "hexagon",
            "project.scenes[0].layout": "nonsense",
            "project.scenes[0].bubble.anchor": "middle",
            "project.scenes[1].split.cameraSide": "center",
        },
    )

    p = project("00000000-0000-4000-8000-000000000039", name="Null as missing", scenes=[{"start": None, "layout": None, "bubble": None}])
    p["camera"] = None
    p["canvas"]["aspect"] = None
    p["canvas"]["padding"] = None
    p["canvas"]["background"] = None
    p["screen"]["cornerRadius"] = None
    p["sources"]["camera"]["startOffset"] = None
    p["zooms"] = None
    p["edits"] = None
    p["audio"] = None
    p["overlays"] = None
    p["exports"] = None
    f = layout_fixture("Explicit null for root camera, nested numbers, nested objects, enums, array values, sources.camera.startOffset, and safe root arrays/objects counts as missing and defaults.", p, [(0, size(1920, 1080))])
    assert_equal(f["cases"][0]["expected"]["camera"]["shape"], "circle", "null camera defaults")
    assert_close(f["cases"][0]["expected"]["screen"]["cornerRadius"], 21.6, "null corner radius default")
    add_fixture(
        fixtures,
        "null-as-missing.json",
        f,
        null=[
            "project.camera",
            "project.canvas.aspect",
            "project.canvas.padding",
            "project.canvas.background",
            "project.screen.cornerRadius",
            "project.sources.camera.startOffset",
            "project.scenes[0].start",
            "project.scenes[0].layout",
            "project.scenes[0].bubble",
            "project.zooms",
            "project.edits",
            "project.audio",
            "project.overlays",
            "project.exports",
        ],
    )

    p = project("00000000-0000-4000-8000-000000000047", name="Null camera members", camera_style={"shape": "rectangle"}, scenes=[scene(start=0, layout="bubble"), scene(start=2, layout="sideBySide")])
    p["camera"]["shape"] = None
    p["camera"]["mirror"] = None
    p["scenes"][1]["split"] = None
    f = layout_fixture("Explicit null camera bool/enum members and a null scene split object count as missing and default.", p, [(0, size(1920, 1080)), (2, size(1920, 1080))])
    assert_equal(f["cases"][0]["expected"]["camera"]["shape"], "circle", "null camera shape default")
    assert_equal(f["cases"][0]["expected"]["camera"]["mirror"], True, "null mirror default")
    assert_equal(f["cases"][1]["expected"]["camera"]["rect"]["x"] > f["cases"][1]["expected"]["screen"]["rect"]["x"], True, "null split defaults trailing")
    add_fixture(
        fixtures,
        "null-camera-members-and-split.json",
        f,
        null=["project.camera.shape", "project.camera.mirror", "project.scenes[1].split"],
    )

    crop_cases = [
        ("crop-boundary-min-size.json", "Screen and camera crops at exactly the 0.05 minimum size are valid.", rect(0.1, 0.1, 0.05, 0.05), rect(0.2, 0.2, 0.05, 0.05), True),
        ("crop-boundary-edge-slack.json", "Screen and camera crops at x=0.95,width=0.05 and y=0.95,height=0.05 are valid at the exact edge.", rect(0.95, 0.95, 0.05, 0.05), rect(0.95, 0.95, 0.05, 0.05), True),
        ("crop-invalid-under-min.json", "Screen and camera crops just under the 0.05 minimum size are invalid and ignored.", rect(0.1, 0.1, 0.049, 0.05), rect(0.2, 0.2, 0.05, 0.049), False),
        ("crop-invalid-past-slack.json", "Screen and camera crops past the 1e-9 upper-bound slack are invalid and ignored.", rect(0.95001, 0, 0.05, 1), rect(0, 0.95001, 1, 0.05), False),
        ("crop-invalid-negative-origin.json", "Screen and camera crops with negative origins are invalid and ignored.", rect(-0.001, 0, 0.5, 0.5), rect(0, -0.001, 0.5, 0.5), False),
    ]
    for i, (filename, description, screen_crop, camera_crop, should_be_valid) in enumerate(crop_cases, start=40):
        p = project(f"00000000-0000-4000-8000-0000000000{i}", name=filename, screen_style={"crop": screen_crop}, camera_style={"crop": camera_crop, "shape": "roundedRectangle"}, scenes=[scene(layout="bubble")])
        f = layout_fixture(description, p, [(0, size(1920, 1080))])
        expected_screen_source = screen_crop if should_be_valid else rect(0, 0, 1, 1)
        assert_equal(f["cases"][0]["expected"]["screen"]["source"], expected_screen_source, filename)
        fixtures[filename] = f

    p = project("00000000-0000-4000-8000-000000000045", name="Non-integer canvases", scenes=[scene(start=0, layout="bubble"), scene(start=2, layout="sideBySide")])
    f = layout_fixture("Resolver accepts non-integer canvas widths and heights.", p, [(0, size(1000.5, 562.75)), (2, size(999.25, 1000.5))])
    assert_equal(isinstance(f["cases"][0]["canvas"]["width"], float), True, "non-integer canvas")
    fixtures["non-integer-canvas-sizes.json"] = f

    p = project("00000000-0000-4000-8000-000000000046", name="Camera layout source branches", camera_size=(1600, 900), scenes=[scene(layout="camera")])
    f = layout_fixture("Camera layout covers both camera source fill branches with destination wider and narrower than the camera.", p, [(0, size(2000, 900)), (0, size(720, 1280))])
    assert_equal(f["cases"][0]["expected"]["camera"]["source"]["x"], 0, "camera source vertical crop branch")
    assert_equal(f["cases"][1]["expected"]["camera"]["source"]["y"], 0, "camera source horizontal crop branch")
    fixtures["camera-layout-source-fill-branches.json"] = f

    return fixtures


def assert_rect_close(actual, expected, label):
    for key, value in zip(("x", "y", "width", "height"), expected):
        assert_close(actual[key], value, f"{label}.{key}")


def zoom_source(fixture, case_index):
    return fixture["cases"][case_index]["expected"]["screen"]["source"]


def assert_suggestions(fixture, expected, label):
    zooms = fixture["expected"]["zooms"]
    assert_equal(len(zooms), len(expected), f"{label}: suggestion count")
    for index, (start, end, x, y) in enumerate(expected):
        assert_close(zooms[index]["start"], start, f"{label}[{index}].start")
        assert_close(zooms[index]["end"], end, f"{label}[{index}].end")
        assert_close(zooms[index]["focus"]["x"], x, f"{label}[{index}].focus.x")
        assert_close(zooms[index]["focus"]["y"], y, f"{label}[{index}].focus.y")
        assert_equal(zooms[index]["origin"], "auto", f"{label}[{index}].origin")


def generate_zoom_layouts():
    fixtures = {}
    full = size(1920, 1080)

    def screen_project(number, name, zooms, **kwargs):
        return project(
            f"00000000-0000-4000-8000-{number:012d}",
            name=name,
            has_camera=False,
            scenes=[scene(layout="screen")],
            zooms=zooms,
            **kwargs,
        )

    p = screen_project(48, "Zoom on the center", [zoom(2, 8)])
    f = layout_fixture(
        "One zoom on the center at scale 2: before it, the ease in, the held window, the ease out, the instant it ends, and after it.",
        p,
        [(t, full) for t in (0, 2, 2.25, 2.5, 5, 7.5, 7.75, 8, 12)],
    )
    assert_rect_close(zoom_source(f, 0), (0, 0, 1, 1), "zoom center before")
    assert_rect_close(zoom_source(f, 1), (0, 0, 1, 1), "zoom center at start")
    assert_rect_close(zoom_source(f, 2), (0.125, 0.125, 0.75, 0.75), "zoom center half way in")
    assert_rect_close(zoom_source(f, 3), (0.25, 0.25, 0.5, 0.5), "zoom center held from start + in")
    assert_rect_close(zoom_source(f, 5), (0.25, 0.25, 0.5, 0.5), "zoom center held until end - out")
    assert_rect_close(zoom_source(f, 6), (0.125, 0.125, 0.75, 0.75), "zoom center half way out")
    assert_rect_close(zoom_source(f, 7), (0, 0, 1, 1), "zoom center at end")
    assert_equal(f["cases"][4]["expected"]["screen"]["rect"], f["cases"][0]["expected"]["screen"]["rect"], "zoom leaves the card alone")
    fixtures["zoom-point-center.json"] = f

    p = screen_project(
        49,
        "Zoom pushed back inside",
        [
            zoom(1, 4, scale=3, focus={"x": 0.05, "y": 0.9}, easeIn=0, easeOut=0),
            zoom(6, 9, focus={"x": -0.2, "y": 1.4}, easeIn=0, easeOut=0),
            zoom(11, 14, scale=4, focus={"x": 1, "y": 0}, easeIn=0, easeOut=0),
        ],
    )
    f = layout_fixture(
        "Windows that would stick out are pushed back inside the frame, a focus outside 0 to 1 is clamped, and a zoom without eases cuts in and out.",
        p,
        [(t, full) for t in (1, 2, 4, 7, 12, 13.5)],
    )
    assert_rect_close(zoom_source(f, 0), (0, 2 / 3, 1 / 3, 1 / 3), "zoom cut in at start")
    assert_rect_close(zoom_source(f, 2), (0, 0, 1, 1), "zoom cut out at end")
    assert_rect_close(zoom_source(f, 3), (0, 0.5, 0.5, 0.5), "zoom focus clamped")
    assert_rect_close(zoom_source(f, 4), (0.75, 0, 0.25, 0.25), "zoom corner focus")
    fixtures["zoom-point-pushed-back-inside.json"] = f

    p = screen_project(
        50,
        "Zoom inside a crop",
        [zoom(1, 5, focus={"x": 0.4, "y": 0.45}), zoom(7, 11, focus={"x": 0.95, "y": 0.05})],
        screen_size=(2000, 1000),
        screen_style={"crop": rect(0.1, 0.2, 0.6, 0.5)},
    )
    f = layout_fixture(
        "A zoom works inside the screen crop: scale 2 shows half of the cropped view, a focus outside the crop is pushed to its edge, and the natural canvas is the crop's.",
        p,
        [(t, size(1200, 500)) for t in (0, 1.25, 3, 6, 9)],
    )
    assert_equal(f["naturalCanvas"], size(1200, 500), "zoom crop natural canvas")
    assert_rect_close(zoom_source(f, 0), (0.1, 0.2, 0.6, 0.5), "zoom crop base")
    assert_rect_close(zoom_source(f, 2), (0.25, 0.325, 0.3, 0.25), "zoom crop held")
    assert_rect_close(zoom_source(f, 1), (0.175, 0.2625, 0.45, 0.375), "zoom crop half way in")
    assert_rect_close(zoom_source(f, 4), (0.4, 0.2, 0.3, 0.25), "zoom crop focus outside")
    fixtures["zoom-inside-screen-crop.json"] = f

    p = screen_project(
        51,
        "Zoom clamps",
        [
            zoom(1, 4, scale=0.5),
            zoom(5, 9, scale=9, easeIn=-1),
            zoom(10, 18, easeIn=10, easeOut=0.25),
        ],
    )
    f = layout_fixture(
        "Scale clamps to 1 through 5 and the eases to 0 through 3 when they are used: a scale under 1 shows no zoom, a negative ease in is a cut, and an ease in of 10 takes 3 seconds.",
        p,
        [(t, full) for t in (2, 5, 7, 11.5, 13, 17.75, 17.875)],
    )
    assert_rect_close(zoom_source(f, 0), (0, 0, 1, 1), "zoom scale under 1")
    assert_rect_close(zoom_source(f, 1), (0.4, 0.4, 0.2, 0.2), "zoom scale over 5 cut in")
    assert_rect_close(zoom_source(f, 3), (0.125, 0.125, 0.75, 0.75), "zoom ease in clamped to 3")
    assert_rect_close(zoom_source(f, 4), (0.25, 0.25, 0.5, 0.5), "zoom held after 3 seconds")
    assert_rect_close(zoom_source(f, 5), (0.25, 0.25, 0.5, 0.5), "zoom held until end - out")
    assert_rect_close(zoom_source(f, 6), (0.125, 0.125, 0.75, 0.75), "zoom short ease out")
    assert_equal(p["zooms"][1]["scale"], 9, "zoom scale is stored unclamped")
    fixtures["zoom-scale-and-ease-clamps.json"] = f

    p = screen_project(
        52,
        "Zoom shorter than its eases",
        [zoom(2, 2.75), zoom(5, 6, easeIn=3, easeOut=1), zoom(8, 9)],
    )
    f = layout_fixture(
        "Eases that add up to more than the zoom are shortened in proportion, and eases that add up to exactly the zoom are left alone.",
        p,
        [(t, full) for t in (2.1875, 2.375, 2.5625, 5.375, 5.75, 5.875, 8.25, 8.5, 8.75)],
    )
    for index in (0, 2, 3, 5, 6, 8):
        assert_rect_close(zoom_source(f, index), (0.125, 0.125, 0.75, 0.75), f"zoom short ease case {index}")
    for index in (1, 4, 7):
        assert_rect_close(zoom_source(f, index), (0.25, 0.25, 0.5, 0.5), f"zoom short held case {index}")
    fixtures["zoom-eases-longer-than-zoom.json"] = f

    p = screen_project(
        53,
        "Zoom normalization",
        [
            zoom(12, 16, scale=3),
            zoom(4, 9, focus={"x": 0.25, "y": 0.25}),
            None,
            zoom(7, 6),
            zoom(-2, 3, scale=4, easeIn=0, easeOut=0),
            zoom(8, 13, focus={"x": 0.75, "y": 0.75}),
            zoom(12, 15, scale=5),
        ],
    )
    f = layout_fixture(
        "Zooms out of order, one that ends before it starts, a negative start, a null entry, two sharing a start, and overlaps: the later zoom takes over where it starts, which chains it to the one before.",
        p,
        [(t, full) for t in (1, 3.5, 6, 7.9, 8, 8.25, 10, 12, 12.25, 14, 14.75, 15.5)],
    )
    assert_rect_close(zoom_source(f, 0), (0.375, 0.375, 0.25, 0.25), "zoom negative start becomes 0")
    assert_rect_close(zoom_source(f, 1), (0, 0, 1, 1), "zoom gap")
    assert_rect_close(zoom_source(f, 3), (0, 0, 0.5, 0.5), "zoom cut short has no ease out")
    assert_rect_close(zoom_source(f, 4), (0, 0, 0.5, 0.5), "zoom chained starts from the one before")
    assert_rect_close(zoom_source(f, 5), (0.25, 0.25, 0.5, 0.5), "zoom chained half way")
    assert_rect_close(zoom_source(f, 6), (0.5, 0.5, 0.5, 0.5), "zoom second held")
    assert_rect_close(zoom_source(f, 8), (0.45, 0.45, 0.35, 0.35), "zoom last of a shared start wins")
    assert_rect_close(zoom_source(f, 10), (0.2, 0.2, 0.6, 0.6), "zoom last eases out")
    add_fixture(fixtures, "zoom-normalization.json", f, null=["project.zooms[2]"])

    p = screen_project(
        54,
        "Chained zooms",
        [
            zoom(2, 5, focus={"x": 0.25, "y": 0.25}),
            zoom(5, 9, scale=3, focus={"x": 0.75, "y": 0.7}),
            zoom(9.5, 12),
        ],
    )
    f = layout_fixture(
        "A zoom that starts exactly where the one before ends is chained to it: the first has no ease out and the window moves straight to the second. A zoom after a gap starts from the full view.",
        p,
        [(t, full) for t in (4.75, 5, 5.25, 5.5, 7, 8.75, 9.25, 9.75)],
    )
    held_second = (0.75 - 1 / 6, 0.7 - 1 / 6, 1 / 3, 1 / 3)
    assert_rect_close(zoom_source(f, 0), (0, 0, 0.5, 0.5), "zoom chain first stays held")
    assert_rect_close(zoom_source(f, 1), (0, 0, 0.5, 0.5), "zoom chain second starts on the first")
    assert_rect_close(zoom_source(f, 2), tuple((a + b) / 2 for a, b in zip((0, 0, 0.5, 0.5), held_second)), "zoom chain half way")
    assert_rect_close(zoom_source(f, 3), held_second, "zoom chain second held")
    assert_rect_close(zoom_source(f, 5), tuple((a + b) / 2 for a, b in zip((0, 0, 1, 1), held_second)), "zoom chain second eases out")
    assert_rect_close(zoom_source(f, 6), (0, 0, 1, 1), "zoom chain gap")
    assert_rect_close(zoom_source(f, 7), (0.125, 0.125, 0.75, 0.75), "zoom after a gap eases in from the full view")
    fixtures["zoom-chained.json"] = f

    follow = events_file(
        cursor=[
            cursor_sample(2.0, 0.2, 0.2),
            cursor_sample(3.0, 0.8, 0.2),
            cursor_sample(6.0, 0.8, 0.9),
            cursor_sample(9.0, 1.6, -0.3),
        ]
    )
    p = screen_project(55, "Zoom that follows the pointer", [zoom(1, 12, focus={"mode": "cursor"})])
    f = layout_fixture(
        "A zoom in cursor mode centers on the pointer's mean position over the second around each time: before the first sample, across a move, at rest, and with a sample outside the frame.",
        p,
        [(t, full) for t in (1.25, 1.75, 3, 3.25, 4, 6.25, 10, 11.5)],
        events=follow,
    )
    assert_rect_close(zoom_source(f, 0), (0, 0, 0.75, 0.75), "zoom cursor easing in")
    assert_rect_close(zoom_source(f, 1), (0, 0, 0.5, 0.5), "zoom cursor before the first sample")
    assert_rect_close(zoom_source(f, 2), (0.25, 0, 0.5, 0.5), "zoom cursor half way through a move")
    assert_rect_close(zoom_source(f, 3), (0.4, 0, 0.5, 0.5), "zoom cursor three quarters through a move")
    assert_rect_close(zoom_source(f, 4), (0.5, 0, 0.5, 0.5), "zoom cursor at rest")
    assert_rect_close(zoom_source(f, 5), (0.5, 0.475, 0.5, 0.5), "zoom cursor vertical move")
    assert_rect_close(zoom_source(f, 6), (0.5, 0, 0.5, 0.5), "zoom cursor sample outside the frame")
    assert_rect_close(zoom_source(f, 7), (0.5, 0, 0.5, 0.5), "zoom cursor after the last sample")
    fixtures["zoom-follows-cursor.json"] = f

    shuffled = events_file(
        cursor=[
            cursor_sample(6.0, 0.8, 0.9),
            cursor_sample(2.0, 0.2, 0.2),
            None,
            cursor_sample(9.0, 1.6, -0.3),
            cursor_sample(3.0, 0.8, 0.2),
        ]
    )
    p = screen_project(56, "Zoom with unsorted cursor samples", [zoom(1, 12, focus={"mode": "cursor"})])
    g = layout_fixture(
        "Cursor samples out of order, with a null entry among them, give the same windows as the sorted list.",
        p,
        [(t, full) for t in (1.75, 3.25, 6.25, 10)],
        events=shuffled,
    )
    for index, same in enumerate((1, 3, 5, 6)):
        assert_equal(zoom_source(g, index), zoom_source(f, same), f"zoom unsorted cursor case {index}")
    add_fixture(fixtures, "zoom-cursor-samples-unsorted.json", g, null=["events.cursor[2]"])

    p = screen_project(57, "Cursor zoom without samples", [zoom(1, 6, focus={"mode": "cursor", "x": 0.3, "y": 0.6}, easeIn=0, easeOut=0)])
    f = layout_fixture(
        "A zoom in cursor mode on a recording with no cursor samples looks at its own focus point.",
        p,
        [(3, full)],
        events=events_file(kind="window"),
    )
    assert_rect_close(zoom_source(f, 0), (0.05, 0.35, 0.5, 0.5), "zoom cursor without samples")
    fixtures["zoom-cursor-without-samples.json"] = f

    p = screen_project(58, "Cursor zoom without events", [zoom(1, 6, focus={"mode": "cursor", "x": 0.3, "y": 0.6}, easeIn=0, easeOut=0)])
    p["sources"]["events"] = None
    f = layout_fixture(
        "A zoom in cursor mode on a project with no events file looks at its own focus point.",
        p,
        [(3, full)],
    )
    assert_rect_close(zoom_source(f, 0), (0.05, 0.35, 0.5, 0.5), "zoom cursor without events")
    add_fixture(fixtures, "zoom-cursor-without-events.json", f, null=["project.sources.events"], omitted=["events"])

    p = project(
        "00000000-0000-4000-8000-000000000059",
        name="Zoom in every layout",
        scenes=[
            scene(start=0, layout="bubble"),
            scene(start=5, layout="sideBySide"),
            scene(start=10, layout="camera"),
            scene(start=15, layout="screen"),
        ],
        zooms=[zoom(1, 19, easeIn=0, easeOut=0)],
    )
    f = layout_fixture(
        "A zoom changes only the screen's source rectangle: the screen card and the camera are where they are without it, and the camera layout has no screen to zoom.",
        p,
        [(t, full) for t in (0.5, 2, 7, 12, 17)],
    )
    assert_rect_close(zoom_source(f, 1), (0.25, 0.25, 0.5, 0.5), "zoom in bubble layout")
    assert_rect_close(zoom_source(f, 2), (0.25, 0.25, 0.5, 0.5), "zoom in side by side layout")
    assert_equal(f["cases"][3]["expected"]["screen"], None, "zoom in camera layout has no screen")
    assert_rect_close(zoom_source(f, 4), (0.25, 0.25, 0.5, 0.5), "zoom in screen layout")
    assert_equal(f["cases"][1]["expected"]["screen"]["rect"], f["cases"][0]["expected"]["screen"]["rect"], "zoom keeps the bubble layout's card")
    assert_equal(f["cases"][1]["expected"]["camera"]["rect"], f["cases"][0]["expected"]["camera"]["rect"], "zoom keeps the camera")
    assert_equal(f["cases"][1]["expected"]["camera"]["source"], f["cases"][0]["expected"]["camera"]["source"], "zoom keeps the camera source")
    fixtures["zoom-in-every-layout.json"] = f

    p = screen_project(
        60,
        "Zoom defaults",
        [
            {"start": 1, "end": 5},
            {"start": 6, "end": 9, "scale": None, "focus": None, "easeIn": None, "origin": "robot"},
            {"start": 10, "end": 13, "focus": {"mode": "magnet", "x": 0.9}, "futureField": 7},
            {"start": 14},
        ],
    )
    f = layout_fixture(
        "Zooms with members missing or null take the defaults (scale 2, the center, half-second eases), an unknown focus mode reads as point, an unknown member is kept, and a zoom without an end is dropped.",
        p,
        [(t, full) for t in (1.25, 3, 6.25, 7.5, 11.5, 14.5)],
    )
    assert_rect_close(zoom_source(f, 0), (0.125, 0.125, 0.75, 0.75), "zoom default ease in")
    assert_rect_close(zoom_source(f, 1), (0.25, 0.25, 0.5, 0.5), "zoom default scale and focus")
    assert_rect_close(zoom_source(f, 2), (0.125, 0.125, 0.75, 0.75), "zoom null ease in is the default")
    assert_rect_close(zoom_source(f, 3), (0.25, 0.25, 0.5, 0.5), "zoom null scale and focus are the defaults")
    assert_rect_close(zoom_source(f, 4), (0.5, 0.25, 0.5, 0.5), "zoom unknown focus mode is point")
    assert_rect_close(zoom_source(f, 5), (0, 0, 1, 1), "zoom without an end is dropped")
    add_fixture(
        fixtures,
        "zoom-defaults-and-tolerant-reading.json",
        f,
        null=["project.zooms[1].scale", "project.zooms[1].focus", "project.zooms[1].easeIn"],
        omitted=[
            "project.zooms[0].scale",
            "project.zooms[0].focus",
            "project.zooms[0].easeIn",
            "project.zooms[0].origin",
            "project.zooms[2].focus.y",
            "project.zooms[3].end",
        ],
        unknown={"project.zooms[2].futureField": 7},
    )

    return fixtures


def generate_scene_layouts():
    """Section 6.9: scenes entered with a morph. Canvas 1920x1080 unless a case says otherwise."""
    fixtures = {}
    full = size(1920, 1080)

    # Where the layers are at rest on that canvas with the default look, worked out by hand.
    screen_card = (115.2, 64.8, 1689.6, 950.4)
    bubble_bottom_right = (1628.4, 788.4, 259.2, 259.2)
    bubble_top_left = (32.4, 32.4, 259.2, 259.2)
    split_screen = (64.8, 191.7675, 1238.16, 696.465)
    split_camera = (1324.56, 191.7675, 530.64, 696.465)
    camera_card = (64.8, 64.8, 1790.4, 950.4)

    def scene_project(number, name, scenes, **kwargs):
        return project(f"00000000-0000-4000-8000-{number:012d}", name=name, scenes=scenes, **kwargs)

    def morph(duration=1):
        return {"kind": "morph", "duration": duration}

    def expected(fixture, index):
        return fixture["cases"][index]["expected"]

    def halfway(a, b):
        return tuple((x + y) / 2 for x, y in zip(a, b))

    def at_rest(frame):
        # A frame without the one value that follows the clock while a scene is at rest.
        still = copy.deepcopy(frame)
        if still["camera"] is not None:
            still["camera"].pop("sourceTime")
        return still

    p = scene_project(
        101,
        "Bubble to side by side",
        [scene(start=0, layout="bubble"), scene(start=4, layout="sideBySide", transition=morph())],
    )
    f = layout_fixture(
        "A round bubble becomes a side-by-side card over one second: just before, the instant the scene starts, a quarter, half and three quarters of the way, the instant it ends, and after.",
        p,
        [(t, full) for t in (3.9, 4, 4.25, 4.5, 4.75, 5, 6)],
    )
    assert_equal((expected(f, 0)["sceneIndex"], expected(f, 0)["layout"], expected(f, 0)["camera"]["shape"]), (0, "bubble", "circle"), "morph before")
    assert_equal((expected(f, 1)["sceneIndex"], expected(f, 1)["layout"]), (1, "sideBySide"), "morph at start names the new scene")
    assert_rect_close(expected(f, 1)["screen"]["rect"], screen_card, "morph at start screen")
    assert_rect_close(expected(f, 1)["camera"]["rect"], bubble_bottom_right, "morph at start camera")
    assert_equal(expected(f, 1)["camera"]["shape"], "roundedRectangle", "morph at start camera shape")
    assert_close(expected(f, 1)["camera"]["cornerRadius"], 129.6, "morph at start camera radius")
    assert_close(expected(f, 2)["camera"]["cornerRadius"], 112.725, "morph a quarter of the way camera radius")
    assert_rect_close(expected(f, 3)["screen"]["rect"], (90, 128.28375, 1463.88, 823.4325), "morph halfway screen")
    assert_rect_close(expected(f, 3)["camera"]["rect"], (1476.48, 490.08375, 394.92, 477.8325), "morph halfway camera")
    assert_close(expected(f, 3)["camera"]["cornerRadius"], 75.6, "morph halfway camera radius")
    assert_close(expected(f, 3)["screen"]["cornerRadius"], 21.6, "morph halfway screen radius")
    assert_close(expected(f, 3)["camera"]["source"]["width"], (394.92 / 477.8325) / (16 / 9), "morph halfway camera source fills its card")
    assert_equal((expected(f, 3)["screen"]["opacity"], expected(f, 3)["camera"]["opacity"]), (1, 1), "morph halfway opacity")
    assert_rect_close(expected(f, 5)["camera"]["rect"], split_camera, "morph at end camera")
    assert_rect_close(expected(f, 5)["screen"]["rect"], split_screen, "morph at end screen")
    assert_close(expected(f, 5)["camera"]["cornerRadius"], 21.6, "morph at end camera radius")
    assert_equal(at_rest(expected(f, 5)), at_rest(expected(f, 6)), "morph at end is the scene at rest")
    fixtures["scene-morph-bubble-to-side-by-side.json"] = f

    p = scene_project(
        102,
        "Bubble to camera",
        [scene(start=0, layout="bubble"), scene(start=4, layout="camera", transition=morph())],
    )
    f = layout_fixture(
        "Entering the camera layout: the bubble grows into the card while the screen, which the new scene does not have, fades out where it was.",
        p,
        [(t, full) for t in (4, 4.25, 4.5, 5)],
    )
    assert_equal(expected(f, 0)["layout"], "camera", "bubble to camera layout")
    assert_close(expected(f, 0)["screen"]["opacity"], 1, "bubble to camera screen at start")
    assert_close(expected(f, 1)["screen"]["opacity"], 0.84375, "bubble to camera screen a quarter of the way")
    assert_close(expected(f, 2)["screen"]["opacity"], 0.5, "bubble to camera screen halfway")
    assert_rect_close(expected(f, 2)["screen"]["rect"], screen_card, "bubble to camera screen stays")
    assert_rect_close(expected(f, 2)["camera"]["rect"], (846.6, 426.6, 1024.8, 604.8), "bubble to camera camera halfway")
    assert_close(expected(f, 2)["camera"]["cornerRadius"], 75.6, "bubble to camera radius halfway")
    assert_equal(expected(f, 2)["camera"]["opacity"], 1, "bubble to camera camera opacity")
    assert_equal(expected(f, 3)["screen"], None, "bubble to camera screen gone at the end")
    assert_rect_close(expected(f, 3)["camera"]["rect"], camera_card, "bubble to camera at rest")
    fixtures["scene-morph-bubble-to-camera.json"] = f

    p = scene_project(
        103,
        "Screen to bubble",
        [scene(start=0, layout="screen"), scene(start=2, layout="bubble", transition=morph(0.5))],
    )
    f = layout_fixture(
        "A camera the scene before did not have fades in where the new scene puts it, and the screen, which both have in the same place, stays.",
        p,
        [(t, full) for t in (1.5, 2, 2.125, 2.25, 2.5)],
    )
    assert_equal(expected(f, 0)["camera"], None, "screen to bubble before")
    assert_close(expected(f, 1)["camera"]["opacity"], 0, "screen to bubble camera at start")
    assert_close(expected(f, 2)["camera"]["opacity"], 0.15625, "screen to bubble camera a quarter of the way")
    assert_close(expected(f, 3)["camera"]["opacity"], 0.5, "screen to bubble camera halfway")
    assert_rect_close(expected(f, 3)["camera"]["rect"], bubble_bottom_right, "screen to bubble camera place")
    assert_equal(expected(f, 3)["camera"]["shape"], "circle", "screen to bubble camera shape")
    assert_equal(expected(f, 3)["screen"]["opacity"], 1, "screen to bubble screen opacity")
    assert_rect_close(expected(f, 3)["screen"]["rect"], screen_card, "screen to bubble screen stays")
    assert_equal(expected(f, 4)["camera"]["opacity"], 1, "screen to bubble at rest")
    fixtures["scene-morph-screen-to-bubble.json"] = f

    p = scene_project(
        104,
        "Camera to screen",
        [scene(start=0, layout="camera"), scene(start=3, layout="screen", transition=morph())],
    )
    f = layout_fixture(
        "Two scenes with no layer in common: the camera card fades out while the screen fades in.",
        p,
        [(t, full) for t in (3, 3.25, 3.5, 4)],
    )
    assert_close(expected(f, 1)["screen"]["opacity"], 0.15625, "camera to screen screen a quarter of the way")
    assert_close(expected(f, 1)["camera"]["opacity"], 0.84375, "camera to screen camera a quarter of the way")
    assert_close(expected(f, 2)["screen"]["opacity"], 0.5, "camera to screen screen halfway")
    assert_close(expected(f, 2)["camera"]["opacity"], 0.5, "camera to screen camera halfway")
    assert_rect_close(expected(f, 2)["camera"]["rect"], camera_card, "camera to screen camera stays")
    assert_rect_close(expected(f, 2)["screen"]["rect"], screen_card, "camera to screen screen place")
    assert_equal(expected(f, 2)["layout"], "screen", "camera to screen layout")
    assert_equal(expected(f, 3)["camera"], None, "camera to screen camera gone at the end")
    fixtures["scene-morph-camera-to-screen.json"] = f

    p = scene_project(
        105,
        "Bubble moves to another corner",
        [
            scene(start=0, layout="bubble", bubble={"anchor": "topLeft"}),
            scene(start=2, layout="bubble", bubble={"anchor": "bottomRight"}, transition=morph()),
        ],
    )
    f = layout_fixture(
        "A round bubble moves from the top left corner to the bottom right in a straight line and stays a circle.",
        p,
        [(t, full) for t in (2, 2.5, 3)],
    )
    assert_rect_close(expected(f, 0)["camera"]["rect"], bubble_top_left, "bubble moves at start")
    assert_rect_close(expected(f, 1)["camera"]["rect"], (830.4, 410.4, 259.2, 259.2), "bubble moves halfway")
    assert_equal(expected(f, 1)["camera"]["shape"], "circle", "bubble moves shape")
    assert_close(expected(f, 1)["camera"]["cornerRadius"], 129.6, "bubble moves radius")
    assert_equal(expected(f, 1)["camera"]["source"], expected(f, 0)["camera"]["source"], "bubble moves source")
    assert_rect_close(expected(f, 2)["camera"]["rect"], bubble_bottom_right, "bubble moves at rest")
    fixtures["scene-morph-bubble-moves-corner.json"] = f

    p = scene_project(
        106,
        "Squircle bubble grows",
        [
            scene(start=0, layout="bubble", bubble={"anchor": "topLeft", "size": 0.24}),
            scene(start=2, layout="bubble", bubble={"anchor": "bottomRight", "size": 0.4}, transition=morph()),
        ],
        camera_style={"shape": "squircle"},
    )
    f = layout_fixture(
        "A squircle bubble moves and grows from 0.24 to 0.4 of the short side, and stays a squircle.",
        p,
        [(t, full) for t in (2.5, 3)],
    )
    assert_rect_close(expected(f, 0)["camera"]["rect"], (744, 324, 345.6, 345.6), "squircle grows halfway")
    assert_equal(expected(f, 0)["camera"]["shape"], "squircle", "squircle grows shape")
    assert_close(expected(f, 0)["camera"]["cornerRadius"], 172.8, "squircle grows radius")
    assert_rect_close(expected(f, 1)["camera"]["rect"], (1455.6, 615.6, 432, 432), "squircle grows at rest")
    fixtures["scene-morph-squircle-bubble-grows.json"] = f

    p = scene_project(
        107,
        "Rectangle bubble to side by side",
        [scene(start=0, layout="bubble"), scene(start=2, layout="sideBySide", transition=morph())],
        camera_style={"shape": "rectangle", "borderWidth": 0.01},
    )
    f = layout_fixture(
        "A rectangle bubble becomes a card with round corners: the two shapes differ, so it moves as a rounded rectangle whose radius grows from nothing. The border keeps its width.",
        p,
        [(t, full) for t in (1, 2, 2.5, 3)],
    )
    assert_rect_close(expected(f, 0)["camera"]["rect"], (1426.8, 788.4, 460.8, 259.2), "rectangle bubble at rest")
    assert_equal((expected(f, 0)["camera"]["shape"], expected(f, 0)["camera"]["cornerRadius"]), ("rectangle", 0), "rectangle bubble shape")
    assert_equal((expected(f, 1)["camera"]["shape"], expected(f, 1)["camera"]["cornerRadius"]), ("roundedRectangle", 0), "rectangle bubble as it starts to move")
    assert_close(expected(f, 2)["camera"]["cornerRadius"], 10.8, "rectangle bubble radius halfway")
    assert_close(expected(f, 2)["camera"]["borderWidth"], 10.8, "rectangle bubble border halfway")
    assert_equal(expected(f, 3)["camera"]["shape"], "roundedRectangle", "rectangle bubble as a card")
    fixtures["scene-morph-rectangle-bubble-to-card.json"] = f

    p = scene_project(
        108,
        "Rounded bubble to side by side",
        [scene(start=0, layout="bubble"), scene(start=2, layout="sideBySide", transition=morph())],
        camera_style={"shape": "roundedRectangle", "cornerRadius": 0.25},
    )
    f = layout_fixture(
        "A rounded rectangle bubble becomes a card: both are rounded rectangles, and the radius goes from a quarter of the bubble's short side to the card's.",
        p,
        [(t, full) for t in (2, 2.5, 3)],
    )
    assert_close(expected(f, 0)["camera"]["cornerRadius"], 64.8, "rounded bubble radius at start")
    assert_close(expected(f, 1)["camera"]["cornerRadius"], 43.2, "rounded bubble radius halfway")
    assert_equal(expected(f, 1)["camera"]["shape"], "roundedRectangle", "rounded bubble shape")
    fixtures["scene-morph-rounded-bubble-to-card.json"] = f

    p = scene_project(
        109,
        "Rectangle bubble to square cards",
        [scene(start=0, layout="bubble"), scene(start=2, layout="sideBySide", transition=morph())],
        camera_style={"shape": "rectangle"},
        screen_style={"cornerRadius": 0},
    )
    f = layout_fixture(
        "With a card radius of 0 the side-by-side camera is a rectangle too, so a rectangle bubble stays a rectangle all the way.",
        p,
        [(t, full) for t in (2, 2.5, 3)],
    )
    assert_equal([expected(f, index)["camera"]["shape"] for index in range(3)], ["rectangle"] * 3, "rectangle all the way")
    assert_equal([expected(f, index)["camera"]["cornerRadius"] for index in range(3)], [0, 0, 0], "no radius all the way")
    fixtures["scene-morph-rectangle-stays-rectangle.json"] = f

    p = scene_project(
        110,
        "Moves limited by their scenes",
        [
            scene(start=0, layout="bubble"),
            scene(start=2, layout="sideBySide", transition=morph(2)),
            scene(start=2.5, layout="camera", transition=morph(5)),
        ],
    )
    f = layout_fixture(
        "A move is never longer than its scene: one that asks for 2 seconds in a scene half a second long takes half a second, so the next move starts from a scene at rest. The last scene's move is limited only by the 2 second clamp.",
        p,
        [(t, full) for t in (2.25, 2.5, 3.5, 4.5, 5)],
    )
    assert_rect_close(expected(f, 0)["camera"]["rect"], halfway(bubble_bottom_right, split_camera), "short scene halfway")
    assert_rect_close(expected(f, 1)["camera"]["rect"], split_camera, "next move starts from the scene at rest: camera")
    assert_rect_close(expected(f, 1)["screen"]["rect"], split_screen, "next move starts from the scene at rest: screen")
    assert_close(expected(f, 1)["screen"]["opacity"], 1, "next move starts with the screen still there")
    assert_equal(expected(f, 1)["sceneIndex"], 2, "next move scene index")
    assert_rect_close(expected(f, 2)["camera"]["rect"], (694.68, 128.28375, 1160.52, 823.4325), "last move halfway after 1 of 2 seconds")
    assert_close(expected(f, 2)["screen"]["opacity"], 0.5, "last move screen halfway")
    assert_equal((expected(f, 2)["camera"]["shape"], expected(f, 2)["camera"]["cornerRadius"]), ("roundedRectangle", 21.6), "card to card keeps its shape and radius")
    assert_equal(expected(f, 3)["screen"], None, "last move over after 2 seconds")
    assert_equal(at_rest(expected(f, 3)), at_rest(expected(f, 4)), "last move at rest")
    fixtures["scene-morph-limited-by-its-scene.json"] = f

    p = scene_project(
        111,
        "Cuts and ignored transitions",
        [
            scene(start=0, layout="bubble", transition=morph()),
            scene(start=2, layout="sideBySide"),
            scene(start=4, layout="bubble", transition=morph(0)),
            scene(start=6, layout="camera", transition={"kind": "dissolve", "duration": 1}),
            scene(start=8, layout="bubble", transition=morph(-1)),
            scene(start=10, layout="sideBySide", transition=morph()),
        ],
    )
    p["scenes"][5]["transition"]["duration"] = None
    f = layout_fixture(
        "Scenes that are entered at once: the first scene whatever it says, a cut, a morph of no length, a kind this version does not know, and a negative length. A null length is the default 0.35 seconds.",
        p,
        [(t, full) for t in (0, 0.5, 2, 4, 6, 8, 10, 10.175, 10.5)],
    )
    assert_equal(at_rest(expected(f, 0)), at_rest(expected(f, 1)), "first scene is entered at once")
    assert_equal(expected(f, 1)["camera"]["shape"], "circle", "first scene at rest")
    assert_rect_close(expected(f, 2)["camera"]["rect"], split_camera, "a cut")
    assert_rect_close(expected(f, 3)["camera"]["rect"], bubble_bottom_right, "a morph of no length")
    assert_equal(expected(f, 3)["camera"]["shape"], "circle", "a morph of no length leaves the shape")
    assert_equal(expected(f, 4)["screen"], None, "an unknown kind is a cut")
    assert_rect_close(expected(f, 5)["camera"]["rect"], bubble_bottom_right, "a negative length")
    assert_equal(expected(f, 5)["screen"]["opacity"], 1, "a negative length leaves the screen opaque")
    assert_rect_close(expected(f, 6)["camera"]["rect"], bubble_bottom_right, "a null length starts moving")
    assert_equal(expected(f, 6)["camera"]["shape"], "roundedRectangle", "a null length is a morph")
    assert_rect_close(expected(f, 7)["camera"]["rect"], halfway(bubble_bottom_right, split_camera), "a null length halfway after 0.175 seconds")
    assert_rect_close(expected(f, 8)["camera"]["rect"], split_camera, "a null length at rest")
    add_fixture(
        fixtures,
        "scene-morph-entered-at-once.json",
        f,
        null=["project.scenes[5].transition.duration"],
    )

    p = scene_project(
        112,
        "A move during a zoom",
        [scene(start=0, layout="bubble"), scene(start=4, layout="sideBySide", transition=morph())],
        zooms=[zoom(3, 7, focus={"x": 0.3, "y": 0.4})],
    )
    f = layout_fixture(
        "The screen's card moves while a zoom is held: the card is on its way, and what it shows is the zoom window, as in both scenes.",
        p,
        [(t, full) for t in (4.5, 5)],
    )
    assert_rect_close(expected(f, 0)["screen"]["rect"], halfway(screen_card, split_screen), "move during zoom card")
    assert_rect_close(expected(f, 0)["screen"]["source"], (0.05, 0.15, 0.5, 0.5), "move during zoom window")
    assert_rect_close(expected(f, 1)["screen"]["source"], (0.05, 0.15, 0.5, 0.5), "after the move, still zoomed")
    fixtures["scene-morph-during-a-zoom.json"] = f

    p = scene_project(
        113,
        "No camera",
        [scene(start=0, layout="bubble"), scene(start=2, layout="camera", transition=morph())],
        has_camera=False,
    )
    f = layout_fixture(
        "Without a camera source every scene is the screen layout, so a morph between two of them moves nothing.",
        p,
        [(t, full) for t in (1, 2, 2.5, 3)],
    )
    for index in range(4):
        assert_rect_close(expected(f, index)["screen"]["rect"], screen_card, f"no camera case {index}")
        assert_equal((expected(f, index)["layout"], expected(f, index)["camera"], expected(f, index)["screen"]["opacity"]), ("screen", None, 1), f"no camera case {index} frame")
    assert_equal([expected(f, index)["sceneIndex"] for index in range(4)], [0, 1, 1, 1], "no camera scene index")
    fixtures["scene-morph-without-a-camera.json"] = f

    p = scene_project(
        114,
        "Portrait canvas",
        [scene(start=0, layout="bubble"), scene(start=2, layout="sideBySide", transition=morph())],
        canvas={"aspect": "portrait9x16"},
    )
    tall = size(1080, 1920)
    f = layout_fixture(
        "On a portrait canvas the side-by-side cards are stacked. Halfway through the move each layer is halfway between its two places.",
        p,
        [(t, tall) for t in (1, 2.5, 3)],
    )
    for layer in ("screen", "camera"):
        before = tuple(expected(f, 0)[layer]["rect"][key] for key in ("x", "y", "width", "height"))
        after = tuple(expected(f, 2)[layer]["rect"][key] for key in ("x", "y", "width", "height"))
        assert_rect_close(expected(f, 1)[layer]["rect"], halfway(before, after), f"portrait {layer} halfway")
    assert_close(expected(f, 2)["camera"]["rect"]["x"], expected(f, 2)["screen"]["rect"]["x"], "portrait cards are stacked")
    fixtures["scene-morph-portrait-stacked.json"] = f

    p = scene_project(
        115,
        "Cropped camera",
        [scene(start=0, layout="bubble"), scene(start=2, layout="sideBySide", transition=morph())],
        camera_style={"crop": rect(0.1, 0.1, 0.8, 0.6)},
    )
    f = layout_fixture(
        "A cropped camera on the move: its source is worked out again for the card it has at each instant, inside the crop and with the card's shape.",
        p,
        [(t, full) for t in (2, 2.25, 2.5, 2.75, 3)],
    )
    for index in range(5):
        camera = expected(f, index)["camera"]
        source = camera["source"]
        assert_close(
            (source["width"] * 1280) / (source["height"] * 720),
            camera["rect"]["width"] / camera["rect"]["height"],
            f"cropped camera case {index}: the source has the card's shape",
        )
        if source["x"] < 0.1 - EPS or source["y"] < 0.1 - EPS or source["x"] + source["width"] > 0.9 + EPS or source["y"] + source["height"] > 0.7 + EPS:
            raise AssertionError(f"cropped camera case {index}: the source leaves the crop")
    fixtures["scene-morph-cropped-camera.json"] = f

    p = scene_project(
        116,
        "Scenes out of order",
        [
            scene(start=4, layout="sideBySide", transition=morph(1)),
            scene(start=0, layout="bubble"),
            scene(start=4, layout="camera", transition=morph(2)),
            scene(start=-3, layout="screen"),
        ],
    )
    f = layout_fixture(
        "Transitions are worked out on the normalized scenes: the last scene stored for a start wins, with its own transition, and it comes from the scene that survives before it.",
        p,
        [(t, full) for t in (1, 5, 6)],
    )
    assert_equal((expected(f, 0)["sceneIndex"], expected(f, 0)["layout"], expected(f, 0)["camera"]), (0, "screen", None), "out of order first scene")
    assert_close(expected(f, 1)["screen"]["opacity"], 0.5, "out of order screen halfway through 2 seconds")
    assert_close(expected(f, 1)["camera"]["opacity"], 0.5, "out of order camera halfway through 2 seconds")
    assert_rect_close(expected(f, 1)["camera"]["rect"], camera_card, "out of order camera place")
    assert_equal((expected(f, 2)["sceneIndex"], expected(f, 2)["layout"], expected(f, 2)["screen"]), (1, "camera", None), "out of order at rest")
    fixtures["scene-morph-scenes-out-of-order.json"] = f

    p = scene_project(
        117,
        "Other canvas sizes",
        [scene(start=0, layout="bubble"), scene(start=4, layout="sideBySide", transition=morph())],
    )
    f = layout_fixture(
        "A move resolved at other sizes than the natural canvas: twice as large, half as large, and a preview of another shape.",
        p,
        [(4.5, size(3840, 2160)), (4.5, size(960, 540)), (4.5, size(800, 600))],
    )
    assert_rect_close(expected(f, 0)["screen"]["rect"], (180, 256.5675, 2927.76, 1646.865), "twice as large screen")
    assert_rect_close(expected(f, 1)["camera"]["rect"], (738.24, 245.041875, 197.46, 238.91625), "half as large camera")
    assert_close(expected(f, 0)["camera"]["cornerRadius"], 151.2, "twice as large radius")
    fixtures["scene-morph-other-canvas-sizes.json"] = f

    p = scene_project(
        118,
        "Camera starts later",
        [scene(start=0, layout="bubble"), scene(start=2, layout="sideBySide", transition=morph())],
        camera_start=5,
    )
    f = layout_fixture(
        "A camera that is not showing yet still has its place worked out, and that place moves with the scene.",
        p,
        [(t, full) for t in (2.5, 6)],
    )
    assert_equal((expected(f, 0)["camera"]["visible"], expected(f, 0)["camera"]["sourceTime"]), (False, 0), "camera not showing yet")
    assert_rect_close(expected(f, 0)["camera"]["rect"], halfway(bubble_bottom_right, split_camera), "camera not showing yet, halfway")
    assert_equal(expected(f, 1)["camera"]["visible"], True, "camera showing later")
    fixtures["scene-morph-before-the-camera-starts.json"] = f

    p = scene_project(
        119,
        "Cards change sides",
        [
            scene(start=0, layout="sideBySide", split={"cameraSide": "trailing"}),
            scene(start=2, layout="sideBySide", split={"cameraSide": "leading"}, transition=morph()),
        ],
    )
    f = layout_fixture(
        "The camera goes from the right of the screen to its left: the two cards cross, each in a straight line.",
        p,
        [(t, full) for t in (2, 2.5, 3)],
    )
    assert_rect_close(expected(f, 1)["screen"]["rect"], (340.92, 191.7675, 1238.16, 696.465), "cards cross: screen halfway")
    assert_rect_close(expected(f, 1)["camera"]["rect"], (694.68, 191.7675, 530.64, 696.465), "cards cross: camera halfway")
    assert_rect_close(expected(f, 2)["screen"]["rect"], (617.04, 191.7675, 1238.16, 696.465), "cards cross: screen at rest")
    assert_rect_close(expected(f, 2)["camera"]["rect"], (64.8, 191.7675, 530.64, 696.465), "cards cross: camera at rest")
    assert_equal(expected(f, 1)["camera"]["shape"], "roundedRectangle", "cards cross: shape")
    fixtures["scene-morph-cards-change-sides.json"] = f

    p = scene_project(
        120,
        "Side by side to a round bubble",
        [scene(start=0, layout="sideBySide"), scene(start=2, layout="bubble", transition=morph())],
    )
    f = layout_fixture(
        "A card becomes a round bubble: the two shapes differ, so it moves as a rounded rectangle whose radius grows to half its side, and is a circle from the instant the move ends.",
        p,
        [(t, full) for t in (1, 2, 2.5, 3)],
    )
    assert_equal((expected(f, 0)["camera"]["shape"], expected(f, 0)["camera"]["cornerRadius"]), ("roundedRectangle", 21.6), "card at rest")
    assert_rect_close(expected(f, 1)["camera"]["rect"], split_camera, "card to round bubble at start")
    assert_equal(expected(f, 1)["camera"]["shape"], "roundedRectangle", "card to round bubble shape at start")
    assert_rect_close(expected(f, 2)["camera"]["rect"], halfway(split_camera, bubble_bottom_right), "card to round bubble halfway")
    assert_equal(expected(f, 2)["camera"]["shape"], "roundedRectangle", "card to round bubble shape halfway")
    assert_close(expected(f, 2)["camera"]["cornerRadius"], 75.6, "card to round bubble radius halfway")
    assert_rect_close(expected(f, 2)["screen"]["rect"], halfway(split_screen, screen_card), "card to round bubble screen halfway")
    assert_equal((expected(f, 3)["camera"]["shape"], expected(f, 3)["camera"]["cornerRadius"]), ("circle", 129.6), "round bubble at rest")
    fixtures["scene-morph-card-to-round-bubble.json"] = f

    p = scene_project(
        121,
        "Camera to a squircle bubble",
        [scene(start=0, layout="camera"), scene(start=2, layout="bubble", transition=morph())],
        camera_style={"shape": "squircle"},
    )
    f = layout_fixture(
        "Leaving the camera layout: the card shrinks into the bubble as a rounded rectangle whose radius goes to 0.22 of the bubble's side, which is what a squircle looks like, and is a squircle once it is there. The screen fades in behind it where the new scene has it.",
        p,
        [(t, full) for t in (2, 2.25, 2.5, 2.75, 3)],
    )
    assert_equal(expected(f, 0)["layout"], "bubble", "camera to squircle layout")
    assert_rect_close(expected(f, 0)["camera"]["rect"], camera_card, "camera to squircle at start")
    assert_equal((expected(f, 0)["camera"]["shape"], expected(f, 0)["camera"]["cornerRadius"]), ("roundedRectangle", 21.6), "camera to squircle shape at start")
    assert_close(expected(f, 0)["screen"]["opacity"], 0, "camera to squircle screen at start")
    assert_close(expected(f, 1)["screen"]["opacity"], 0.15625, "camera to squircle screen a quarter of the way")
    assert_rect_close(expected(f, 2)["camera"]["rect"], (846.6, 426.6, 1024.8, 604.8), "camera to squircle halfway")
    assert_equal(expected(f, 2)["camera"]["shape"], "roundedRectangle", "camera to squircle shape halfway")
    assert_close(expected(f, 2)["camera"]["cornerRadius"], 39.312, "camera to squircle radius halfway: between 21.6 and 0.22 * 259.2")
    assert_close(expected(f, 3)["camera"]["cornerRadius"], 51.489, "camera to squircle radius three quarters of the way")
    assert_close(expected(f, 2)["screen"]["opacity"], 0.5, "camera to squircle screen halfway")
    assert_rect_close(expected(f, 2)["screen"]["rect"], screen_card, "camera to squircle screen place")
    assert_equal((expected(f, 4)["camera"]["shape"], expected(f, 4)["camera"]["cornerRadius"]), ("squircle", 129.6), "squircle bubble at rest")
    assert_equal(expected(f, 4)["screen"]["opacity"], 1, "camera to squircle screen at rest")
    fixtures["scene-morph-camera-to-squircle-bubble.json"] = f

    p = scene_project(
        122,
        "Squircle bubble to side by side",
        [
            scene(start=0, layout="bubble", bubble={"size": 0.36}),
            scene(start=2, layout="sideBySide", transition=morph()),
        ],
        camera_style={"shape": "squircle"},
    )
    f = layout_fixture(
        "A squircle bubble becomes a card. From the instant it starts to move it is a rounded rectangle, and its radius starts at 0.22 of its side, not at the half a squircle has on paper, so its outline does not jump.",
        p,
        [(t, full) for t in (1, 2, 2.5, 3)],
    )
    assert_equal((expected(f, 0)["camera"]["shape"], expected(f, 0)["camera"]["cornerRadius"]), ("squircle", 194.4), "squircle at rest")
    assert_rect_close(expected(f, 1)["camera"]["rect"], (1498.8, 658.8, 388.8, 388.8), "squircle to card at start")
    assert_equal(expected(f, 1)["camera"]["shape"], "roundedRectangle", "squircle to card shape at start")
    assert_close(expected(f, 1)["camera"]["cornerRadius"], 85.536, "squircle to card radius at start: 0.22 * 388.8")
    assert_close(expected(f, 2)["camera"]["cornerRadius"], 53.568, "squircle to card radius halfway: between 85.536 and 21.6")
    assert_equal((expected(f, 3)["camera"]["shape"], expected(f, 3)["camera"]["cornerRadius"]), ("roundedRectangle", 21.6), "squircle to card at rest")
    fixtures["scene-morph-squircle-bubble-to-card.json"] = f

    return fixtures


def generate_autozooms():
    fixtures = {}

    def screen_project(number, name, **kwargs):
        return project(
            f"00000000-0000-4000-8000-{number:012d}",
            name=name,
            has_camera=False,
            scenes=[scene(layout="screen")],
            **kwargs,
        )

    f = autozoom_fixture(
        "One click gives one zoom on it, from 0.6 seconds before the click until 1.5 seconds after.",
        screen_project(70, "One click"),
        events_file(clicks=[click(3.0, 0.2, 0.3)]),
    )
    assert_suggestions(f, [(2.4, 4.5, 0.2, 0.3)], "one click")
    assert_equal(f["expected"]["zooms"][0]["scale"], 2, "suggested scale")
    assert_equal(f["expected"]["zooms"][0]["focus"]["mode"], "point", "suggested focus mode")
    fixtures["single-click.json"] = f

    f = autozoom_fixture(
        "Clicks that follow each other within 4 seconds and land inside the middle of the first click's window stay in one zoom, which ends 1.5 seconds after the last of them.",
        screen_project(71, "Clicks in one place"),
        events_file(clicks=[click(3.0, 0.61, 0.72), click(3.2, 0.61, 0.72), click(5.5, 0.55, 0.8), click(9.0, 0.7, 0.6)]),
    )
    assert_suggestions(f, [(2.4, 10.5, 0.61, 0.72)], "clicks in one place")
    fixtures["clicks-in-one-place.json"] = f

    f = autozoom_fixture(
        "A click somewhere else within 4 seconds ends the zoom and starts the next one at the same instant, so the two are chained: 0.6 seconds before the click, or half way between the two clicks when that is later.",
        screen_project(72, "Clicks that move"),
        events_file(clicks=[click(3.0, 0.2, 0.3), click(5.0, 0.8, 0.7), click(5.4, 0.85, 0.75), click(6.0, 0.1, 0.1)]),
    )
    assert_suggestions(f, [(2.4, 4.4, 0.2, 0.3), (4.4, 5.7, 0.8, 0.7), (5.7, 7.5, 0.1, 0.1)], "clicks that move")
    assert_equal(f["expected"]["zooms"][0]["end"], f["expected"]["zooms"][1]["start"], "moved zooms are chained")
    assert_equal(f["expected"]["zooms"][1]["end"], f["expected"]["zooms"][2]["start"], "moved zooms are chained again")
    fixtures["clicks-that-move.json"] = f

    f = autozoom_fixture(
        "Clicks more than 4 seconds apart get separate zooms even in the same place, and a click exactly 4 seconds after the one before still belongs with it.",
        screen_project(73, "Clicks far apart"),
        events_file(clicks=[click(2.0, 0.5, 0.5), click(8.0, 0.5, 0.5), click(12.0, 0.5, 0.5)]),
    )
    assert_suggestions(f, [(1.4, 3.5, 0.5, 0.5), (7.4, 13.5, 0.5, 0.5)], "clicks far apart")
    fixtures["clicks-far-apart.json"] = f

    f = autozoom_fixture(
        "A zoom cannot start before the recording or end after it, a click at the very end still counts, and clicks outside the recording's time are ignored.",
        screen_project(74, "Clicks at the start and the end", screen_duration=10),
        events_file(
            clicks=[
                click(-0.5, 0.5, 0.5),
                click(0.2, 0.3, 0.3),
                click(9.5, 0.7, 0.7),
                click(10, 0.7, 0.7),
                click(10.5, 0.7, 0.7),
            ]
        ),
    )
    assert_suggestions(f, [(0, 1.7, 0.3, 0.3), (8.9, 10, 0.7, 0.7)], "clicks at the start and the end")
    fixtures["clicks-at-the-start-and-end.json"] = f

    f = autozoom_fixture(
        "Three quick clicks in three places: the zoom for the middle one would last a tenth of a second, which is under the shortest allowed, so it is left out and its neighbours are not chained.",
        screen_project(75, "Quick clicks in different places"),
        events_file(clicks=[click(5.0, 0.1, 0.1), click(5.1, 0.9, 0.9), click(5.2, 0.1, 0.9)]),
    )
    assert_suggestions(f, [(4.4, 5.05, 0.1, 0.1), (5.15, 6.7, 0.1, 0.9)], "quick clicks")
    fixtures["quick-clicks-in-different-places.json"] = f

    f = autozoom_fixture(
        "With a screen crop, clicks outside it are ignored, a click on its edge counts, and the window that decides whether a click is in the same place is the cropped view's.",
        screen_project(76, "Clicks with a crop", screen_style={"crop": rect(0.25, 0.25, 0.5, 0.5)}),
        events_file(
            clicks=[
                click(2.0, 0.1, 0.1),
                click(3.0, 0.3, 0.3),
                click(4.0, 0.45, 0.45),
                click(5.0, 0.7, 0.7),
                click(12.0, 0.75, 0.5),
            ]
        ),
    )
    assert_suggestions(f, [(2.4, 4.5, 0.3, 0.3), (4.5, 6.5, 0.7, 0.7), (11.4, 13.5, 0.75, 0.5)], "clicks with a crop")
    fixtures["clicks-with-a-crop.json"] = f

    manual_project = screen_project(
        77,
        "Manual zooms win",
        zooms=[
            zoom(2, 4),
            zoom(7, 9, origin="auto"),
            {"start": 12.5, "end": 14},
            zoom(19.5, 20),
        ],
    )
    f = autozoom_fixture(
        "A suggestion that overlaps a zoom the user made is dropped. One that overlaps only an earlier suggestion is kept, because applying replaces those, and one that ends exactly where a manual zoom starts does not overlap it. A zoom without an origin is manual.",
        manual_project,
        events_file(clicks=[click(3.0, 0.5, 0.5), click(8.0, 0.5, 0.5), click(13.0, 0.2, 0.2), click(18.0, 0.5, 0.5)]),
    )
    assert_suggestions(f, [(7.4, 9.5, 0.5, 0.5), (17.4, 19.5, 0.5, 0.5)], "manual zooms win")
    add_fixture(fixtures, "manual-zooms-win.json", f, folder="autozoom", omitted=["project.zooms[2].origin"])

    f = autozoom_fixture(
        "A recording without clicks, which is what a window recording is, gets no suggestions.",
        screen_project(78, "No clicks"),
        events_file(kind="window", cursor=[cursor_sample(1.0, 0.5, 0.5)]),
    )
    assert_suggestions(f, [], "no clicks")
    fixtures["no-clicks.json"] = f

    f = autozoom_fixture(
        "Clicks are taken in time order whatever order they are stored in, every mouse button counts, and a null entry is skipped.",
        screen_project(79, "Unsorted clicks"),
        events_file(clicks=[click(9.0, 0.5, 0.5, "right"), None, click(2.0, 0.5, 0.5), click(2.5, 0.52, 0.5, "middle")]),
    )
    assert_suggestions(f, [(1.4, 4.0, 0.5, 0.5), (8.4, 10.5, 0.5, 0.5)], "unsorted clicks")
    add_fixture(fixtures, "unsorted-clicks.json", f, folder="autozoom", null=["events.clicks[1]"])

    return fixtures


def generate_timemaps():
    return {
        "no-edits.json": timemap_fixture("No trim or cuts maps the full source directly.", 20, {"trimStart": 0, "trimEnd": None, "cuts": [], "speed": []}, [-1, 0, 7.5, 20, 25], [-1, 0, 7.5, 20, 25]),
        "trim-only.json": timemap_fixture("Trim start and end with boundary, before-start, and after-end queries.", 20, {"trimStart": 2, "trimEnd": 18, "cuts": [], "speed": []}, [-1, 0, 2, 10, 18, 20], [-1, 0, 8, 16, 20]),
        "one-cut.json": timemap_fixture("One cut removes the middle of the trim range.", 20, {"trimStart": 2, "trimEnd": 18, "cuts": [{"start": 5, "end": 7}], "speed": []}, [2, 4.999, 5, 6, 7, 18], [0, 3, 3.5, 14, 15]),
        "unsorted-overlapping-touching-cuts.json": timemap_fixture("Unsorted cuts that overlap or touch merge before mapping.", 20, {"trimStart": 1, "trimEnd": 19, "cuts": [{"start": 9, "end": 12}, {"start": 4, "end": 6}, {"start": 6, "end": 8}, {"start": 11, "end": 14}], "speed": []}, [0, 1, 3, 4, 7, 8, 10, 14, 19, 21], [-1, 0, 2, 3, 5, 8, 10, 11, 12]),
        "cuts-outside-and-straddling-trim.json": timemap_fixture("Cuts outside the trim range and straddling both trim ends are clamped or dropped.", 20, {"trimStart": 3, "trimEnd": 15, "cuts": [{"start": -5, "end": 1}, {"start": 1, "end": 4}, {"start": 8, "end": 10}, {"start": 14, "end": 25}, {"start": 16, "end": 17}], "speed": []}, [2, 3, 3.5, 4, 9, 14.5, 15, 16], [-1, 0, 1, 4, 7, 8, 9]),
        "trim-end-null.json": timemap_fixture("Null trimEnd uses the screen source duration.", 12, {"trimStart": 3, "trimEnd": None, "cuts": [{"start": 5, "end": 6}], "speed": []}, [2, 3, 5.5, 6, 12, 13], [-1, 0, 2, 3, 8, 9, 10]),
        "trim-start-beyond-duration.json": timemap_fixture("trimStart beyond duration clamps to duration and produces no kept segments.", 10, {"trimStart": 15, "trimEnd": None, "cuts": [], "speed": []}, [-1, 0, 10, 15], [-1, 0, 1]),
        "trim-end-before-start.json": timemap_fixture("trimEnd before trimStart clamps up to start and produces no kept segments.", 20, {"trimStart": 12, "trimEnd": 5, "cuts": [], "speed": []}, [0, 12, 20], [-1, 0, 5]),
        "everything-cut.json": timemap_fixture("Cuts remove the entire trimmed range.", 20, {"trimStart": 2, "trimEnd": 18, "cuts": [{"start": 0, "end": 20}], "speed": []}, [-1, 2, 10, 18, 21], [-1, 0, 1]),
        "speed-one-range.json": timemap_fixture("One range at twice the speed in the middle of the trim takes half its time.", 20, {"trimStart": 2, "trimEnd": 18, "cuts": [], "speed": [speed(6, 10, 2)]}, [0, 2, 6, 8, 10, 14, 18, 20], [-1, 0, 4, 5, 5.5, 6, 10, 14, 15]),
        "speed-slow.json": timemap_fixture("A range at half speed takes twice its time, so the video is longer than the recording.", 10, {"trimStart": 0, "trimEnd": None, "cuts": [], "speed": [speed(4, 6, 0.5)]}, [0, 4, 4.5, 5, 6, 10], [0, 4, 5, 6, 8, 9, 12, 13]),
        "speed-three-halves.json": timemap_fixture("A rate that is not a power of two.", 12, {"trimStart": 0, "trimEnd": None, "cuts": [], "speed": [speed(3, 9, 1.5)]}, [0, 3, 4.5, 6, 9, 12], [0, 3, 4, 5, 7, 10]),
        "speed-with-cut-inside.json": timemap_fixture("A cut inside a speed range: what is kept on both sides of it has the rate.", 20, {"trimStart": 0, "trimEnd": None, "cuts": [{"start": 6, "end": 8}], "speed": [speed(4, 12, 4)]}, [0, 4, 5, 6, 7, 8, 10, 12, 20], [0, 4, 4.25, 4.5, 5, 5.5, 13.5]),
        "speed-inside-a-cut.json": timemap_fixture("A speed range inside a cut changes nothing, and one that reaches out of a cut counts where video is kept.", 20, {"trimStart": 0, "trimEnd": None, "cuts": [{"start": 6, "end": 12}], "speed": [speed(7, 9, 2), speed(10, 14, 2)]}, [0, 6, 8, 12, 13, 14, 20], [0, 6, 6.5, 7, 13]),
        "speed-unsorted-overlapping.json": timemap_fixture("Speed entries out of order that overlap: the later one starts where the one before it ends, and one that lies inside another is dropped.", 20, {"trimStart": 0, "trimEnd": None, "cuts": [], "speed": [speed(8, 12, 2), speed(4, 9, 4), speed(5, 7, 8)]}, [0, 4, 6, 8, 9, 10, 12, 20], [0, 4, 4.5, 5.25, 6, 6.75, 14.75]),
        "speed-touching.json": timemap_fixture("Speed ranges that touch: two with the same rate are one piece, and one with another rate is its own.", 20, {"trimStart": 0, "trimEnd": None, "cuts": [], "speed": [speed(4, 6, 2), speed(6, 8, 2), speed(8, 10, 4)]}, [0, 4, 6, 7, 8, 9, 10, 20], [0, 4, 5, 6, 6.25, 6.5, 16.5]),
        "speed-same-range-twice.json": timemap_fixture("Two entries for the same stretch: the first in the file counts.", 20, {"trimStart": 0, "trimEnd": None, "cuts": [], "speed": [speed(4, 8, 4), speed(4, 8, 2)]}, [0, 4, 6, 8, 20], [0, 4, 4.5, 5, 17]),
        "speed-rates.json": timemap_fixture("A rate above 8 counts as 8 and one below 0.25 as 0.25. A rate of 1, of 0, below 0, or left out makes no range.", 40, {"trimStart": 0, "trimEnd": None, "cuts": [], "speed": [speed(2, 4, 16), speed(6, 8, 0.125), speed(10, 12, 1), speed(14, 16, 0), speed(18, 20, -2), {"start": 22, "end": 24}]}, [0, 2, 3, 4, 6, 7, 8, 11, 15, 19, 23, 40], [0, 2, 2.125, 2.25, 4.25, 8.25, 12.25, 44.25]),
        "speed-rate-one-overlaps.json": timemap_fixture("An entry with a rate of 1 is no range at all, so it takes nothing from an entry it overlaps.", 20, {"trimStart": 0, "trimEnd": None, "cuts": [], "speed": [speed(4, 8, 1), speed(6, 10, 2), speed(12, 16, 0), speed(14, 18, 4)]}, [0, 6, 8, 10, 14, 16, 18, 20], [0, 6, 7, 8, 12, 13, 15]),
        "speed-and-trim.json": timemap_fixture("Speed entries outside the trim change nothing, and those that straddle its ends count for the part inside it.", 20, {"trimStart": 4, "trimEnd": 16, "cuts": [], "speed": [speed(0, 2, 2), speed(2, 6, 2), speed(14, 18, 4), speed(17, 19, 2)]}, [0, 4, 5, 6, 14, 15, 16, 20], [-1, 0, 0.5, 1, 9, 9.25, 9.5, 10]),
        "speed-overlapping-before-the-trim.json": timemap_fixture("Which of two overlapping speed entries counts does not depend on the trim. Both start before it: the one that starts first in the recording counts, not the one that ends first inside the trim.", 20, {"trimStart": 2, "trimEnd": 10, "cuts": [], "speed": [speed(1, 5, 2), speed(0, 8, 4)]}, [0, 2, 3, 5, 6, 8, 9, 10, 20], [-1, 0, 0.5, 1, 1.5, 2.5, 3.5, 4]),
        "speed-overlapping-past-the-trim.json": timemap_fixture("Which of two overlapping speed entries counts does not depend on the trim. Both start together and end after it: the one that ends first in the recording counts, not the first in the file.", 20, {"trimStart": 0, "trimEnd": 10, "cuts": [], "speed": [speed(4, 14, 4), speed(4, 12, 2)]}, [0, 4, 6, 8, 10, 12, 20], [-1, 0, 4, 5, 6, 7, 8]),
        "speed-everything.json": timemap_fixture("The whole recording at eight times the speed.", 16, {"trimStart": 0, "trimEnd": None, "cuts": [], "speed": [speed(0, 16, 8)]}, [-1, 0, 4, 8, 16, 17], [-1, 0, 0.5, 1, 2, 3]),
    }


def speed(start, end, rate):
    return {"start": start, "end": end, "rate": rate}


# A 1x1 transparent PNG stands in for a recorded pointer image; the fixtures check geometry, not pixels.
CURSOR_IMAGE = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR4nGNgYGBgAAAABQABpfZFQAAAAABJRU5ErkJggg=="


def cursor_shape(shape_id, width, height, hot_x, hot_y):
    return {"id": shape_id, "image": CURSOR_IMAGE, "width": width, "height": height, "hotX": hot_x, "hotY": hot_y}


ARROW = cursor_shape("1", 17, 23, 4, 4)
IBEAM = cursor_shape("2", 9, 18, 4.5, 9)


def separate_cursor_events(*, cursor, clicks=None, shapes=None, capture_size=(1920, 1080), scale=1.0, in_video=False):
    events = events_file(clicks=clicks, cursor=cursor, capture_size=capture_size)
    events["capture"]["scale"] = scale
    if in_video is not None:
        events["capture"]["cursorInVideo"] = in_video
    events["cursorShapes"] = shapes if shapes is not None else [ARROW]
    return events


def pointer(t, x, y, shape="1", hidden=None):
    sample = {"t": t, "x": x, "y": y, "shape": shape}
    if hidden is not None:
        sample["hidden"] = hidden
    return sample


def cursor_fixture(description, p, events, cases):
    return {
        "description": description,
        "project": p,
        "events": events,
        "cases": [
            {"time": t, "canvas": canvas, "expected": cursor_draw(p, events, t, canvas)} for t, canvas in cases
        ],
    }


def generate_cursors():
    fixtures = {}
    canvas = size(1920, 1080)

    def screen_project(number, name, cursor=None, **kwargs):
        p = project(
            f"00000000-0000-4000-8000-{number:012d}",
            name=name,
            has_camera=False,
            canvas={"padding": 0},
            screen_style={"cornerRadius": 0, "shadow": 0},
            scenes=[scene(layout="screen")],
            **kwargs,
        )
        if cursor is not None:
            p["overlays"]["cursor"] = cursor
        return p

    moves = [pointer(0, 0.2, 0.2), pointer(1, 0.6, 0.4), pointer(3, 0.6, 0.6)]

    f = cursor_fixture(
        "A recording whose events do not say the pointer is missing from the video keeps the pointer it recorded: Studio draws none, however the overlay is set.",
        screen_project(901, "Pointer in the video", cursor={"enabled": True, "smoothing": 1}),
        separate_cursor_events(cursor=moves, in_video=None),
        [(0.5, canvas), (2, canvas)],
    )
    assert_equal([c["expected"] for c in f["cases"]], [None, None], "baked pointer draws nothing")
    fixtures["pointer-in-the-video.json"] = f

    f = cursor_fixture(
        "With overlays.cursor.enabled false a recording without a pointer in its video shows none.",
        screen_project(902, "Pointer switched off", cursor={"enabled": False}),
        separate_cursor_events(cursor=moves),
        [(0.5, canvas)],
    )
    assert_equal(f["cases"][0]["expected"], None, "disabled pointer")
    fixtures["switched-off.json"] = f

    f = cursor_fixture(
        "Smoothing 0 draws the pointer where the latest sample put it, as steps. Before the first sample it is at the first, and the hotspot sits on the point. On a 1920x1080 canvas with no padding a point of the capture is a canvas pixel.",
        screen_project(903, "No smoothing", cursor={"smoothing": 0}),
        separate_cursor_events(cursor=moves),
        [(-0.25, canvas), (0, canvas), (0.999, canvas), (1, canvas), (2.5, canvas), (10, canvas)],
    )
    assert_close(f["cases"][3]["expected"]["x"], 0.6, "step x")
    assert_close(f["cases"][3]["expected"]["rect"]["x"], 0.6 * 1920 - 4, "hotspot placement")
    fixtures["no-smoothing.json"] = f

    f = cursor_fixture(
        "The default overlay smooths with a triangle 0.15 seconds to each side: a jump becomes a glide that starts 0.15 seconds early, passes the halfway point at the sample, and lands 0.15 seconds late.",
        screen_project(904, "Default smoothing"),
        separate_cursor_events(cursor=moves),
        [(0.8, canvas), (0.9, canvas), (0.95, canvas), (1, canvas), (1.05, canvas), (1.1, canvas), (1.2, canvas)],
    )
    assert_close(f["cases"][0]["expected"]["x"], 0.2, "before the glide")
    assert_close(f["cases"][3]["expected"]["x"], 0.4, "halfway at the sample")
    assert_close(f["cases"][6]["expected"]["x"], 0.6, "after the glide")
    fixtures["default-smoothing.json"] = f

    f = cursor_fixture(
        "Smoothing 1 is the most: 0.3 seconds to each side. Values outside 0 to 1 are clamped when used. Samples are taken in time order, and null samples are dropped.",
        screen_project(905, "Most smoothing", cursor={"smoothing": 4}),
        separate_cursor_events(cursor=[pointer(1, 0.6, 0.4), None, pointer(0, 0.2, 0.2), pointer(1.2, 0.7, 0.45)]),
        [(0.75, canvas), (0.9, canvas), (1.1, canvas), (1.3, canvas), (1.6, canvas)],
    )
    fixtures["most-smoothing.json"] = f

    f = cursor_fixture(
        "A click pins the smoothed pointer to where it happened: at the click the pointer is on it exactly, and the pull fades out over the smoothing radius, or half the gap to a neighbouring click when that is shorter.",
        screen_project(906, "Clicks pin the pointer", cursor={"smoothing": 1}),
        separate_cursor_events(
            cursor=[pointer(0, 0.2, 0.2), pointer(1, 0.5, 0.5), pointer(1.05, 0.7, 0.6), pointer(2, 0.3, 0.3)],
            clicks=[click(1.1, 0.7, 0.6), click(1.2, 0.7, 0.6), click(2, 0.3, 0.3)],
        ),
        [(1.0, canvas), (1.1, canvas), (1.13, canvas), (1.2, canvas), (1.3, canvas), (1.8, canvas), (2, canvas), (2.25, canvas)],
    )
    for index in (1, 3, 6):
        case = f["cases"][index]
        click_at = {1: (0.7, 0.6), 3: (0.7, 0.6), 6: (0.3, 0.3)}[index]
        assert_close(case["expected"]["x"], click_at[0], f"pinned x at {case['time']}")
        assert_close(case["expected"]["y"], click_at[1], f"pinned y at {case['time']}")
    fixtures["clicks-pin-the-pointer.json"] = f

    f = cursor_fixture(
        "Hide when idle: a pointer that has not moved or clicked for idleDelay seconds, plus the smoothing radius, fades out over 0.25 seconds, and fades back in over the 0.25 seconds before its glide to the next sample starts.",
        screen_project(907, "Hide when idle", cursor={"smoothing": 0.5, "hideWhenIdle": True, "idleDelay": 1}),
        separate_cursor_events(cursor=[pointer(0, 0.2, 0.2), pointer(5, 0.6, 0.6)], clicks=[click(0.5, 0.2, 0.2)]),
        [(1.5, canvas), (1.7, canvas), (1.75, canvas), (1.8, canvas), (3, canvas), (4.65, canvas), (4.75, canvas), (4.85, canvas), (5, canvas), (6.15, canvas), (6.3, canvas)],
    )
    assert_equal(f["cases"][4]["expected"], None, "idle pointer is hidden")
    assert_close(f["cases"][0]["expected"]["opacity"], 1, "still visible while not yet idle")
    fixtures["hide-when-idle.json"] = f

    f = cursor_fixture(
        "idleDelay is clamped to 0.5 to 10 seconds when used, and the first sample counts as movement.",
        screen_project(908, "Idle delay clamp", cursor={"smoothing": 0, "hideWhenIdle": True, "idleDelay": 0.1}),
        separate_cursor_events(cursor=[pointer(0, 0.5, 0.5)]),
        [(0.4, canvas), (0.6, canvas), (0.8, canvas)],
    )
    fixtures["idle-delay-clamp.json"] = f

    f = cursor_fixture(
        "The shape is the latest sample's, as a step even while the position glides. A hidden sample, a sample without a shape, and a shape that is not in cursorShapes draw nothing.",
        screen_project(909, "Shapes and hidden"),
        separate_cursor_events(
            cursor=[
                pointer(0, 0.2, 0.2),
                pointer(1, 0.4, 0.4, shape="2"),
                pointer(2, 0.4, 0.4, shape="2", hidden=True),
                {"t": 3, "x": 0.5, "y": 0.5},
                pointer(4, 0.5, 0.5, shape="9"),
                pointer(5, 0.6, 0.6),
            ],
            shapes=[ARROW, IBEAM],
        ),
        [(0.95, canvas), (1.05, canvas), (2.5, canvas), (3.5, canvas), (4.5, canvas), (5.5, canvas)],
    )
    assert_equal(f["cases"][1]["expected"]["shape"], "2", "shape steps")
    assert_equal([f["cases"][i]["expected"] for i in (2, 3, 4)], [None, None, None], "nothing drawn")
    fixtures["shapes-and-hidden.json"] = f

    zoomed = screen_project(
        910,
        "Size, zoom, and a Retina capture",
        cursor={"size": 2, "smoothing": 0},
        screen_size=(2880, 1800),
        zooms=[zoom(1, 4, scale=2, easeIn=0, easeOut=0, focus={"mode": "point", "x": 0.25, "y": 0.25})],
    )
    f = cursor_fixture(
        "The pointer is drawn at its size in points times the canvas pixels per point that click rings use, times size. A zoom makes it larger with the picture, and a Retina capture (scale 2) of a 1440x900 point display is drawn at the same size as the display showed it.",
        zoomed,
        separate_cursor_events(cursor=[pointer(0, 0.2, 0.3)], capture_size=(2880, 1800), scale=2.0),
        [(0.5, canvas), (2, canvas), (2, size(960, 540))],
    )
    fixtures["size-zoom-and-retina.json"] = f

    f = cursor_fixture(
        "size is clamped to 0.25 to 10 when used: 40 is drawn as 10.",
        screen_project(911, "Size clamp", cursor={"size": 40, "smoothing": 0}),
        separate_cursor_events(cursor=[pointer(0, 0.5, 0.5)]),
        [(0, canvas)],
    )
    assert_close(f["cases"][0]["expected"]["rect"]["width"], 17 * 10, "size clamp")
    fixtures["size-clamp.json"] = f

    f = cursor_fixture(
        "A size below 0.25 is drawn as 0.25.",
        screen_project(913, "Size clamp low", cursor={"size": 0.1, "smoothing": 0}),
        separate_cursor_events(cursor=[pointer(0, 0.5, 0.5)]),
        [(0, canvas)],
    )
    assert_close(f["cases"][0]["expected"]["rect"]["width"], 17 * 0.25, "size clamp low")
    fixtures["size-clamp-low.json"] = f

    f = cursor_fixture(
        "A size of 10 (1000%) is drawn ten times as large around the hotspot, which stays on the point. At the edge of the frame the pointer reaches past the canvas; its rectangle is not cut to it.",
        screen_project(914, "Size 1000 percent", cursor={"size": 10, "smoothing": 0}),
        separate_cursor_events(cursor=[pointer(0, 0.5, 0.5), pointer(1, 0.95, 0.9)]),
        [(0, canvas), (0, size(960, 540)), (1, canvas)],
    )
    assert_close(f["cases"][0]["expected"]["rect"]["width"], 170, "size 1000 percent")
    fixtures["size-1000-percent.json"] = f

    bounce_shape = cursor_shape("1", 20, 30, 4, 6)

    def bounce_fixture(description, cursor, clicks, cases, *, number=932, screen_size=(1920, 1080), capture_size=(1920, 1080), scale=1):
        p = screen_project(
            number,
            "Click bounce",
            cursor={"size": 1, "smoothing": 0, **cursor},
            screen_size=screen_size,
        )
        events = separate_cursor_events(
            cursor=[pointer(0, 0.5, 0.5)],
            clicks=clicks,
            shapes=[bounce_shape],
            capture_size=capture_size,
            scale=scale,
        )
        return cursor_fixture(description, p, events, cases)

    bounce_cases = lambda *times: [(time, canvas) for time in times]
    fixtures["click-bounce-amount-below-range.json"] = bounce_fixture(
        "The amount is clamped to 0.1 to 0.8 when it is used: this project stores 0.05 for a press, which shrinks the pointer by 10% at most. The pointer is 20x30 points with its hotspot at (4, 6) at the center of a 1920x1080 screen drawn full-frame, so rect.x = 960 - 4 * s, rect.y = 540 - 6 * s and the size is 20 * s by 30 * s, where s is the bounce.",
        {"clickBounce": True, "clickBounceStyle": "press", "clickBounceAmount": 0.05},
        [click(1, 0.5, 0.5)],
        bounce_cases(0.99, 1, 1.05, 1.1, 1.2, 1.3),
    )
    fixtures["click-bounce-press.json"] = bounce_fixture(
        "Bounce style press at the default amount (left out of the project): a click at 1 s makes the pointer shrink to 65% over 0.1 s and ease back over 0.2 s, around its hotspot. The pointer is 20x30 points with its hotspot at (4, 6) at the center of a 1920x1080 screen drawn full-frame, so rect.x = 960 - 4 * s, rect.y = 540 - 6 * s and the size is 20 * s by 30 * s, where s is the bounce.",
        {"clickBounce": True, "clickBounceStyle": "press"},
        [click(1, 0.5, 0.5)],
        bounce_cases(0.99, 1, 1.025, 1.05, 1.1, 1.15, 1.2, 1.25, 1.299, 1.3, 1.4),
    )
    fixtures["click-bounce-amount-above-range.json"] = bounce_fixture(
        "The amount is clamped to 0.1 to 0.8 when it is used: this project stores 5 for a spring, which swings the pointer by 80% at most. The pointer is 20x30 points with its hotspot at (4, 6) at the center of a 1920x1080 screen drawn full-frame, so rect.x = 960 - 4 * s, rect.y = 540 - 6 * s and the size is 20 * s by 30 * s, where s is the bounce.",
        {"clickBounce": True, "clickBounceStyle": "spring", "clickBounceAmount": 5},
        [click(1, 0.5, 0.5)],
        bounce_cases(0.99, 1, 1.04, 1.08, 1.1, 1.2, 1.3, 1.6),
    )
    fixtures["click-bounce-spring.json"] = bounce_fixture(
        "Bounce style spring at the default amount: bounce = 1 + a * m(d) for the active click with the largest |m|. m rises to 1 over 0.08 s, then is a decaying wave of 2.5 Hz that dips below 1 and settles, until 0.6 s after the click. Clicks at 1 s and 1.2 s. The pointer is 20x30 points with its hotspot at (4, 6) at the center of a 1920x1080 screen drawn full-frame, so rect.x = 960 - 4 * s, rect.y = 540 - 6 * s and the size is 20 * s by 30 * s, where s is the bounce.",
        {"clickBounce": True, "clickBounceStyle": "spring"},
        [click(1, 0.5, 0.5), click(1.2, 0.5, 0.5)],
        bounce_cases(0.99, 1, 1.04, 1.08, 1.1, 1.18, 1.2, 1.25, 1.28, 1.3, 1.4, 1.5, 1.59, 1.7, 1.79, 1.8, 1.9),
    )
    fixtures["click-bounce-pop-amount.json"] = bounce_fixture(
        "Bounce style pop with the largest amount, 0.8: bounce = 1 + 0.8 * ease(pulse), for a click at 1 s and a second one at 1.2 s that overlaps it without adding. The pointer is 20x30 points with its hotspot at (4, 6) at the center of a 1920x1080 screen drawn full-frame, so rect.x = 960 - 4 * s, rect.y = 540 - 6 * s and the size is 20 * s by 30 * s, where s is the bounce.",
        {"clickBounce": True, "clickBounceStyle": "pop", "clickBounceAmount": 0.8},
        [click(1, 0.5, 0.5), click(1.2, 0.5, 0.5)],
        bounce_cases(0.99, 1, 1.05, 1.1, 1.15, 1.2, 1.25, 1.3, 1.35, 1.4, 1.499, 1.5),
    )
    fixtures["click-bounce-unknown-style-is-pop.json"] = bounce_fixture(
        "An unknown bounce style reads as pop, at the default amount. The pointer is 20x30 points with its hotspot at (4, 6) at the center of a 1920x1080 screen drawn full-frame, so rect.x = 960 - 4 * s, rect.y = 540 - 6 * s and the size is 20 * s by 30 * s, where s is the bounce.",
        {"clickBounce": True, "clickBounceStyle": "swirl"},
        [click(1, 0.5, 0.5)],
        bounce_cases(0.99, 1, 1.05, 1.1, 1.2, 1.3),
    )
    fixtures["large-display-click-bounce.json"] = bounce_fixture(
        "A 4K desktop at 150% DPI (2560x1440 points). The pointer is drawn as large in proportion to the screen as the pointer was, with no extra enlargement for large desktops. The same hotspot and 35% peak at preview and export sizes, including a double click with rings off.",
        {"clickBounce": True},
        [click(1.1, 0.5, 0.5), click(1, 0.5, 0.5)],
        [
            (0.99, canvas),
            (1.1, size(960, 540)),
            (1.1, size(3840, 2160)),
            (1.2, canvas),
            (1.3, canvas),
            (1.4, canvas),
        ],
        number=912,
        screen_size=(3840, 2160),
        capture_size=(3840, 2160),
        scale=1.5,
    )

    return fixtures


def generate_recordings():
    bottom_right = scene(bubble={"anchor": "bottomRight"})
    fixtures = {
        "no-changes.json": recording_fixture(
            "A recording in which nothing was changed has its one scene.",
            20, bottom_right, [corner(0, "bottomRight")], [],
        ),
        "corner-changes.json": recording_fixture(
            "Each move of the camera to another corner starts a scene that is entered by moving. The offsets a look gave the bubble belong to the first corner only.",
            20, scene(bubble={"anchor": "bottomRight", "size": 0.3, "offsetX": 0.04, "offsetY": -0.02}),
            [corner(0, "bottomRight"), corner(5, "topLeft"), corner(12.5, "bottomLeft")], [],
        ),
        "same-corner-again.json": recording_fixture(
            "A corner the bubble is already in changes nothing.",
            20, bottom_right,
            [corner(0, "bottomRight"), corner(4, "bottomRight"), corner(8, "topLeft"), corner(9, "topLeft")], [],
        ),
        "changes-in-quick-succession.json": recording_fixture(
            "Corners passed through on the way: a change less than 0.3 s after the last scene started changes that scene, so it starts where it did and shows the last of them.",
            20, bottom_right,
            [corner(0, "bottomRight"), corner(5, "topLeft"), corner(5.2, "topRight"), corner(5.25, "bottomLeft")], [],
        ),
        "just-past-the-shortest-scene.json": recording_fixture(
            "A change a little more than 0.3 s after the last scene started gets a scene of its own.",
            20, bottom_right, [corner(0, "bottomRight"), corner(5, "topLeft"), corner(5.35, "topRight")], [],
        ),
        "change-undone-at-once.json": recording_fixture(
            "A change that is taken back within 0.3 s leaves no scene.",
            20, bottom_right,
            [corner(0, "bottomRight"), corner(5, "topLeft"), corner(5.1, "bottomRight"), corner(9, "topRight")], [],
        ),
        "change-undone-from-an-offset.json": recording_fixture(
            "A bubble that was moved off its corner, sent to another corner and back at once: it is in the corner now and not where it was, so the scene stays.",
            20, scene(bubble={"anchor": "bottomRight", "offsetX": 0.04, "offsetY": -0.02}),
            [corner(0, "bottomRight"), corner(5, "topLeft"), corner(5.1, "bottomRight")], [],
        ),
        "change-at-the-start.json": recording_fixture(
            "A change in the first 0.3 s, or from before the recording has any time, changes the first scene, which stays one that is cut to.",
            20, bottom_right, [corner(-0.5, "topRight"), corner(0.2, "topLeft"), corner(0.35, "bottomLeft")], [],
        ),
        "changes-near-the-end.json": recording_fixture(
            "A change in the last 0.3 s of the recording is left out. One a little before that is kept.",
            20, bottom_right, [corner(0, "bottomRight"), corner(19.6, "topLeft"), corner(19.95, "topRight")], [],
        ),
        "short-recording.json": recording_fixture(
            "A recording too short for a second scene: a change in its first 0.3 s changes the one scene, and a later one is left out.",
            0.5, bottom_right, [corner(0, "bottomRight"), corner(0.1, "topLeft"), corner(0.4, "topRight")], [],
        ),
        "same-time-same-kind.json": recording_fixture(
            "Two corners at the same time: the later one in the list is where the bubble ends up.",
            20, bottom_right, [corner(0, "bottomRight"), corner(6, "topLeft"), corner(6, "bottomLeft")], [],
        ),
        "layout-markers.json": recording_fixture(
            "A change of layout made while recording starts a scene with that layout. The bubble and the split stay as they were.",
            30, scene(bubble={"anchor": "topRight", "size": 0.2}, split={"cameraSide": "leading", "cameraFraction": 0.4}),
            [corner(0, "topRight")],
            [marker(4, "camera"), marker(9.5, "sideBySide"), marker(15, "sideBySide"), marker(21, "bubble"), marker(26, "screen")],
        ),
        "corner-and-marker-at-the-same-time.json": recording_fixture(
            "A corner and a marker at the same time make one scene: the corner comes first, and the marker changes the scene the corner started.",
            20, bottom_right, [corner(0, "bottomRight"), corner(6, "topLeft")], [marker(6, "sideBySide")],
        ),
        "corner-while-no-bubble-shows.json": recording_fixture(
            "A corner chosen while the camera fills the frame starts no scene. It counts from when the bubble shows again.",
            20, bottom_right, [corner(0, "bottomRight"), corner(8, "topLeft")], [marker(3, "camera"), marker(12, "bubble")],
        ),
        "corner-and-marker-back-to-the-bubble.json": recording_fixture(
            "A corner and a marker at the same time while the camera fills the frame: the corner comes first and goes to the scene that is showing, and the marker then starts the scene with the bubble.",
            20, bottom_right, [corner(0, "bottomRight"), corner(8, "topLeft")], [marker(3, "camera"), marker(8, "bubble")],
        ),
        "unsorted-changes.json": recording_fixture(
            "Changes are taken in the order of their times, whatever order the lists are in.",
            20, bottom_right,
            [corner(10, "topLeft"), corner(0, "bottomRight"), corner(4, "topRight")],
            [marker(15, "camera"), marker(7, "sideBySide")],
        ),
    }

    def told(name):
        return [
            (s["start"], s["layout"], s["bubble"]["anchor"], s["transition"]["kind"])
            for s in fixtures[name]["expected"]
        ]

    assert_equal(told("no-changes.json"), [(0, "bubble", "bottomRight", "cut")], "no changes")
    assert_equal(
        told("corner-changes.json"),
        [(0, "bubble", "bottomRight", "cut"), (5, "bubble", "topLeft", "morph"), (12.5, "bubble", "bottomLeft", "morph")],
        "corner changes",
    )
    moved = fixtures["corner-changes.json"]["expected"]
    assert_equal((moved[0]["bubble"]["offsetX"], moved[0]["bubble"]["offsetY"]), (0.04, -0.02), "the first corner keeps its offsets")
    assert_equal((moved[1]["bubble"]["offsetX"], moved[1]["bubble"]["offsetY"], moved[1]["bubble"]["size"]), (0, 0, 0.3), "a new corner has none")
    assert_equal(moved[1]["transition"], {"kind": "morph", "duration": 0.35}, "entered by moving")
    assert_equal(told("same-corner-again.json"), [(0, "bubble", "bottomRight", "cut"), (8, "bubble", "topLeft", "morph")], "same corner")
    assert_equal(told("changes-in-quick-succession.json"), [(0, "bubble", "bottomRight", "cut"), (5, "bubble", "bottomLeft", "morph")], "quick succession")
    assert_equal(
        told("just-past-the-shortest-scene.json"),
        [(0, "bubble", "bottomRight", "cut"), (5, "bubble", "topLeft", "morph"), (5.35, "bubble", "topRight", "morph")],
        "just past",
    )
    assert_equal(told("change-undone-at-once.json"), [(0, "bubble", "bottomRight", "cut"), (9, "bubble", "topRight", "morph")], "undone")
    assert_equal(told("change-undone-from-an-offset.json"), [(0, "bubble", "bottomRight", "cut"), (5, "bubble", "bottomRight", "morph")], "undone from an offset")
    back = fixtures["change-undone-from-an-offset.json"]["expected"]
    assert_equal((back[0]["bubble"]["offsetX"], back[1]["bubble"]["offsetX"]), (0.04, 0), "back in the corner itself")
    assert_equal(
        told("corner-and-marker-back-to-the-bubble.json"),
        [(0, "bubble", "bottomRight", "cut"), (3, "camera", "topLeft", "morph"), (8, "bubble", "topLeft", "morph")],
        "corner and marker back to the bubble",
    )
    assert_equal(told("change-at-the-start.json"), [(0, "bubble", "topLeft", "cut"), (0.35, "bubble", "bottomLeft", "morph")], "at the start")
    assert_equal(told("changes-near-the-end.json"), [(0, "bubble", "bottomRight", "cut"), (19.6, "bubble", "topLeft", "morph")], "near the end")
    assert_equal(told("short-recording.json"), [(0, "bubble", "topLeft", "cut")], "short recording")
    assert_equal(told("same-time-same-kind.json"), [(0, "bubble", "bottomRight", "cut"), (6, "bubble", "bottomLeft", "morph")], "same time")
    assert_equal(
        told("layout-markers.json"),
        [
            (0, "bubble", "topRight", "cut"),
            (4, "camera", "topRight", "morph"),
            (9.5, "sideBySide", "topRight", "morph"),
            (21, "bubble", "topRight", "morph"),
            (26, "screen", "topRight", "morph"),
        ],
        "layout markers",
    )
    assert_equal(fixtures["layout-markers.json"]["expected"][2]["split"], {"cameraSide": "leading", "cameraFraction": 0.4}, "the split stays")
    assert_equal(
        told("corner-and-marker-at-the-same-time.json"),
        [(0, "bubble", "bottomRight", "cut"), (6, "sideBySide", "topLeft", "morph")],
        "corner and marker together",
    )
    assert_equal(
        told("corner-while-no-bubble-shows.json"),
        [(0, "bubble", "bottomRight", "cut"), (3, "camera", "topLeft", "morph"), (12, "bubble", "topLeft", "morph")],
        "corner while no bubble shows",
    )
    assert_equal(
        told("unsorted-changes.json"),
        [
            (0, "bubble", "bottomRight", "cut"),
            (4, "bubble", "topRight", "morph"),
            (7, "sideBySide", "topLeft", "morph"),
            (15, "camera", "topLeft", "morph"),
        ],
        "unsorted changes",
    )
    return fixtures


def generate_canvases():
    fixtures = {
        "limits-no-limit-and-no-upscale.json": canvas_fixture(
            "Limit 0 and negative limits do not scale, and a limit above the long side never upscales.",
            [(size(1920, 1080), 0), (size(1920, 1080), -1), (size(1920, 1080), 4000)],
        ),
        "natural-orientations.json": canvas_fixture(
            "Landscape, portrait, and square natural canvas export sizes, including a portrait case that rounds down.",
            [(size(1920, 1080), 1280), (size(1080, 1920), 1280), (size(1000, 1000), 512), (size(1080, 1920), 1000)],
        ),
        "ultrawide-3440-limit-1920.json": canvas_fixture(
            "3440x1440 natural canvas at long-side limit 1920 exports to 1920x804.",
            [(size(3440, 1440), 1920)],
        ),
        "exact-ties-power-of-two-scale.json": canvas_fixture(
            "Exact power-of-two scales hit even() midpoint ties plus a no-tie landscape half-scale case.",
            [(size(2004, 1002), 1002), (size(4008, 2004), 1002), (size(3840, 2160), 1920)],
        ),
        "tiny-limit-minimum-even-size.json": canvas_fixture(
            "Tiny long-side limits floor both export dimensions at the minimum even size of 2.",
            [(size(1000, 500), 1)],
        ),
    }
    assert_equal(fixtures["ultrawide-3440-limit-1920.json"]["cases"][0]["expected"], size(1920, 804), "ultrawide export")
    assert_equal(fixtures["natural-orientations.json"]["cases"][3]["expected"], size(562, 1000), "portrait rounds down export")
    assert_equal(fixtures["exact-ties-power-of-two-scale.json"]["cases"][0]["expected"], size(1002, 502), "s=0.5 tie")
    assert_equal(fixtures["exact-ties-power-of-two-scale.json"]["cases"][1]["expected"], size(1002, 502), "s=0.25 tie")
    assert_equal(fixtures["exact-ties-power-of-two-scale.json"]["cases"][2]["expected"], size(1920, 1080), "s=0.5 no tie")
    assert_equal(fixtures["tiny-limit-minimum-even-size.json"]["cases"][0]["expected"], size(2, 2), "tiny limit")
    return fixtures


def clean_caption_text(text):
    """Section 15.2: every line without the space around it, and no blank lines."""
    lines = text.replace("\r\n", "\n").replace("\r", "\n").split("\n")
    return "\n".join(line.strip() for line in lines if line.strip())


def caption_words(cue):
    words = []
    for word in cue.get("words") or []:
        if word is None:
            continue
        s, e = word.get("start") or 0, word.get("end") or 0
        text = (word.get("text") or "").strip()
        if text and math.isfinite(s) and math.isfinite(e) and e >= s:
            words.append({"start": s, "end": e, "text": text})
    return sorted(words, key=lambda item: (item["start"], item["end"]))


def resolve_captions(duration, edits, captions):
    """Section 15.2: the captions a video has, in output time and clear of each other."""
    _, _, pieces, _ = time_map(duration, edits)
    cues = []
    for cue in captions.get("cues") or []:
        if cue is None:
            continue
        s, e = cue.get("start") or 0, cue.get("end") or 0
        text = clean_caption_text(cue.get("text") or "")
        if text and math.isfinite(s) and math.isfinite(e) and e > s:
            cues.append({"start": s, "end": e, "text": text, "words": caption_words(cue)})
    cues = sorted(cues, key=lambda item: (item["start"], item["end"]))

    parts = []
    for cue in cues:
        elapsed = 0
        for piece in pieces:
            a, b, rate = piece["start"], piece["end"], piece["rate"]
            if rate == 1:
                s = max(cue["start"], a)
                e = min(cue["end"], b)
                text = cue["text"]
                keep = e > s
                if keep and cue["words"]:
                    kept = [w for w in cue["words"] if a <= (w["start"] + w["end"]) / 2 < b]
                    keep = len(kept) > 0
                    if keep and len(kept) < len(cue["words"]):
                        text = " ".join(w["text"] for w in kept)
                        s = max(a, kept[0]["start"])
                        e = min(b, kept[-1]["end"])
                if keep and e - s >= CAPTION_SHORTEST_PART:
                    parts.append({"start": elapsed + (s - a), "end": elapsed + (e - a), "text": text})
            elapsed = elapsed + at_rate(b - a, rate)
    parts = sorted(parts, key=lambda item: (item["start"], item["end"]))

    result = []
    for part in parts:
        if result and result[-1]["end"] > part["start"]:
            result[-1]["end"] = part["start"]
            if result[-1]["end"] - result[-1]["start"] < CAPTION_SHORTEST_PART:
                result.pop()
        result.append(part)
    return result


def caption_index_at(captions, output_time):
    for index, caption in enumerate(captions):
        if caption["start"] <= output_time < caption["end"]:
            return index
    return None


def caption_timestamp(seconds, separator):
    ms = math.floor(seconds * 1000 + 0.5)
    return f"{ms // 3600000:02d}:{ms // 60000 % 60:02d}:{ms // 1000 % 60:02d}{separator}{ms % 1000:03d}"


def write_srt(captions):
    blocks = []
    for number, caption in enumerate(captions, start=1):
        timing = f"{caption_timestamp(caption['start'], ',')} --> {caption_timestamp(caption['end'], ',')}"
        blocks.append(f"{number}\n{timing}\n{caption['text']}\n")
    return "\n".join(blocks)


def write_vtt(captions):
    text = "WEBVTT\n"
    for caption in captions:
        escaped = caption["text"].replace("&", "&amp;").replace("<", "&lt;").replace(">", "&gt;")
        timing = f"{caption_timestamp(caption['start'], '.')} --> {caption_timestamp(caption['end'], '.')}"
        text += f"\n{timing}\n{escaped}\n"
    return text


def read_caption_file(text):
    """Section 15.3: the cues of an SRT or WebVTT file, and how many blocks could not be read."""
    if text.startswith("\ufeff"):
        text = text[1:]
    lines = text.replace("\r\n", "\n").replace("\r", "\n").split("\n")
    blocks = []
    current = []
    for line in lines:
        if line.strip():
            current.append(line)
        elif current:
            blocks.append(current)
            current = []
    if current:
        blocks.append(current)

    is_vtt = bool(blocks) and re.match(r"WEBVTT(?:[ \t]|$)", blocks[0][0]) is not None
    if is_vtt:
        blocks = blocks[1:]
    cues = []
    skipped = 0
    for block in blocks:
        if is_vtt and re.match(r"(?:NOTE|STYLE|REGION)(?:[ \t]|$)", block[0]):
            continue
        timing_index = next((i for i in range(min(2, len(block))) if CAPTION_TIMING.match(block[i])), None)
        if timing_index is None:
            skipped += 1
            continue
        match = CAPTION_TIMING.match(block[timing_index])
        start = caption_file_seconds(match.group(1, 2, 3, 4))
        end = caption_file_seconds(match.group(5, 6, 7, 8))
        markup = CAPTION_VTT_MARKUP if is_vtt else CAPTION_SRT_MARKUP
        body = markup.sub("", "\n".join(block[timing_index + 1:]))
        if is_vtt:
            for entity, value in (("&lt;", "<"), ("&gt;", ">"), ("&nbsp;", "\u00a0"), ("&lrm;", "\u200e"), ("&rlm;", "\u200f"), ("&amp;", "&")):
                body = body.replace(entity, value)
        body = clean_caption_text(body)
        if end <= start or not body:
            skipped += 1
            continue
        cues.append({"start": start, "end": end, "text": body})
    return cues, skipped


def caption_file_seconds(groups):
    hours, minutes, seconds, fraction = groups
    ms = int(hours or 0) * 3600000 + int(minutes) * 60000 + int(seconds) * 1000 + int(fraction.ljust(3, "0"))
    return ms / 1000


def caption_edits(trim_start=0, trim_end=None, cuts=(), speeds=()):
    return {
        "trimStart": trim_start,
        "trimEnd": trim_end,
        "cuts": [{"start": s, "end": e} for s, e in cuts],
        "speed": [speed(s, e, rate) for s, e, rate in speeds],
    }


def caption_cue(start, end, text, words=None):
    cue = {"id": f"cue-{start}", "start": start, "end": end, "text": text}
    if words is not None:
        cue["words"] = [{"start": s, "end": e, "text": t} for s, e, t in words]
    return cue


def caption_fixture(description, duration, edits, cues, expected, at=()):
    """`expected` is worked out by hand, which is what checks the code above."""
    captions = {"language": "en", "cues": cues}
    resolved = resolve_captions(duration, edits, captions)
    assert_equal(len(resolved), len(expected), f"{description}: how many captions")
    for actual, (start, end, text) in zip(resolved, expected):
        assert_close(actual["start"], start, f"{description}: start")
        assert_close(actual["end"], end, f"{description}: end")
        assert_equal(actual["text"], text, f"{description}: text")
    return {
        "description": description,
        "sourceDuration": duration,
        "edits": edits,
        "captions": captions,
        "expected": resolved,
        "at": [{"output": u, "index": caption_index_at(resolved, u)} for u in at],
        "srt": write_srt(resolved),
        "vtt": write_vtt(resolved),
    }


def caption_file_fixture(description, text, expected, skipped):
    cues, actual_skipped = read_caption_file(text)
    assert_equal(actual_skipped, skipped, f"{description}: skipped")
    assert_equal(len(cues), len(expected), f"{description}: how many cues")
    for actual, (start, end, body) in zip(cues, expected):
        assert_close(actual["start"], start, f"{description}: start")
        assert_close(actual["end"], end, f"{description}: end")
        assert_equal(actual["text"], body, f"{description}: text")
    return {"description": description, "text": text, "expected": cues, "skipped": skipped}


def generate_captions():
    fixtures = {}

    def add(filename, *args, **kwargs):
        fixtures[filename] = caption_fixture(*args, **kwargs)

    add("no-edits.json", "With no edits a caption is where its cue is, and only one shows at a time.", 20, caption_edits(),
        [caption_cue(1, 3, "Hello there."), caption_cue(3.5, 5.25, "Second line\nof text.")],
        [(1, 3, "Hello there."), (3.5, 5.25, "Second line\nof text.")],
        at=[0, 1, 2.999, 3, 3.25, 3.5, 5.25, 6])
    add("trim.json", "The trim clips a cue and moves what is left to the start of the video.", 20, caption_edits(2, 10),
        [caption_cue(0, 1, "Before the trim."), caption_cue(1, 4, "Starts before."), caption_cue(5, 6, "Inside."),
         caption_cue(9, 12, "Ends after."), caption_cue(11, 13, "After the trim.")],
        [(0, 2, "Starts before."), (3, 4, "Inside."), (7, 8, "Ends after.")])
    add("cut-splits-a-cue-without-words.json", "A cue without words cannot be divided, so each side of a cut shows all of its text.", 20,
        caption_edits(cuts=[(4, 6)]),
        [caption_cue(3, 8, "All of it, twice."), caption_cue(9, 10, "Moved earlier.")],
        [(3, 4, "All of it, twice."), (4, 6, "All of it, twice."), (7, 8, "Moved earlier.")])
    add("cut-takes-words.json", "Words in a cut are gone, and each side covers only the words it keeps.", 20, caption_edits(cuts=[(4, 6)]),
        [caption_cue(2, 8, "One two three four five six.", [(2, 3, "One"), (3, 3.9, "two"), (4, 4.9, "three"), (5, 5.9, "four"), (6, 7, "five"), (7, 8, "six.")])],
        [(2, 3.9, "One two"), (4, 6, "five six.")])
    add("word-goes-by-its-middle.json", "A word a cut reaches into stays or goes by where its middle is.", 20, caption_edits(cuts=[(5, 7)]),
        [caption_cue(3, 8, "before stays goes after", [(3, 4, "before"), (4, 5.4, "stays"), (5.4, 6, "goes"), (6.8, 8, "after")])],
        [(3, 5, "before stays"), (5, 6, "after")])
    add("all-words-kept-keeps-the-text.json", "A part with all the words keeps the cue's own text, with its punctuation and lines.", 20, caption_edits(1),
        [caption_cue(0.5, 4, "Hi,\nthere!", [(1, 2, "Hi"), (2, 3.5, "there")])],
        [(0, 3, "Hi,\nthere!")])
    add("speed-has-no-captions.json", "Pieces at another rate have no sound, so they have no captions, faster or slower.", 20,
        caption_edits(speeds=[(5, 10, 2), (15, 18, 0.5)]),
        [caption_cue(1, 3, "Before."), caption_cue(4, 6, "Runs into the fast part."), caption_cue(6, 9, "In the fast part."),
         caption_cue(9, 11, "Comes out of it."), caption_cue(16, 17, "In the slow part."), caption_cue(18.5, 19, "After.")],
        [(1, 3, "Before."), (4, 5, "Runs into the fast part."), (7.5, 8.5, "Comes out of it."), (19, 19.5, "After.")])
    add("overlapping-cues.json", "A caption ends where the next starts, and one left too short to read is dropped.", 20, caption_edits(),
        [caption_cue(1, 4, "First."), caption_cue(3, 5, "Second."), caption_cue(6, 8, "Long one."), caption_cue(6, 7, "Same start."),
         caption_cue(9, 12, "Early."), caption_cue(9.05, 10, "Late.")],
        [(1, 3, "First."), (3, 5, "Second."), (6, 8, "Long one."), (9.05, 10, "Late.")],
        at=[2.5, 3, 6.5, 9, 9.05])
    add("unsorted-and-invalid-cues.json", "Cues are put in time order. One with no time or no text is not shown.", 20, caption_edits(),
        [caption_cue(5, 6, "Later."), caption_cue(1, 2, "Earlier."), caption_cue(3, 3, "No time."), caption_cue(4, 3.5, "Backwards."), caption_cue(7, 8, "   \n ")],
        [(1, 2, "Earlier."), (5, 6, "Later.")])
    add("too-short-to-read.json", "What a cut leaves of a cue is dropped when it is under a tenth of a second.", 20, caption_edits(cuts=[(2.05, 8)]),
        [caption_cue(2, 8.5, "Only the end is left."), caption_cue(9, 9.05, "Blink.")],
        [(2.05, 2.55, "Only the end is left.")])
    add("text-is-cleaned.json", "Space around lines and blank lines go, whatever ends the lines.", 10, caption_edits(),
        [caption_cue(1, 2, "  Line one  \r\n\r\n  Line two\rLine three \n")],
        [(1, 2, "Line one\nLine two\nLine three")])
    add("nulls-and-missing.json", "Section 2 applies: null and missing values take their defaults and null elements are dropped.", 20, caption_edits(),
        [None, {"id": "a", "start": 1, "end": 2, "text": "No words."}, {"start": 3, "end": 4, "text": "No id.", "words": None},
         {"start": None, "end": 0.5, "text": "Start counts as 0."}, {"start": 7, "end": 8, "text": None},
         {"start": 9, "end": 10, "text": "A null word.", "words": [None, {"start": 9, "end": 10, "text": "A"}]}],
        [(0, 0.5, "Start counts as 0."), (1, 2, "No words."), (3, 4, "No id."), (9, 10, "A null word.")])
    add("everything-cut.json", "Nothing is kept, so there are no captions.", 10, caption_edits(cuts=[(0, 10)]), [caption_cue(1, 2, "Gone.")], [])
    add("no-cues.json", "No cues: an SRT is empty and a VTT is only its header.", 10, caption_edits(), [], [])
    add("file-text.json", "Times round to the nearest millisecond, half up. A VTT escapes its text and an SRT does not.", 7200, caption_edits(),
        [caption_cue(3661.5, 3662.0625, "Fish & chips <now> -> later"), caption_cue(0.0625, 1, "Half a millisecond rounds up.")],
        [(0.0625, 1, "Half a millisecond rounds up."), (3661.5, 3662.0625, "Fish & chips <now> -> later")])
    assert_equal(fixtures["file-text.json"]["srt"], "1\n00:00:00,063 --> 00:00:01,000\nHalf a millisecond rounds up.\n\n2\n01:01:01,500 --> 01:01:02,063\nFish & chips <now> -> later\n", "srt")
    assert_equal(fixtures["file-text.json"]["vtt"], "WEBVTT\n\n00:00:00.063 --> 00:00:01.000\nHalf a millisecond rounds up.\n\n01:01:01.500 --> 01:01:02.063\nFish &amp; chips &lt;now&gt; -&gt; later\n", "vtt")
    assert_equal(fixtures["no-cues.json"]["srt"], "", "empty srt")
    assert_equal(fixtures["no-cues.json"]["vtt"], "WEBVTT\n", "empty vtt")

    # Section 15.5: what section 15.3 wrote, read back timed to the edited video, is the same captions.
    for filename, fixture in fixtures.items():
        for name in ("srt", "vtt"):
            cues, skipped = read_caption_file(fixture[name])
            assert_equal(skipped, 0, f"{filename}: {name} skipped")
            mapped, _ = map_caption_times(cues, fixture["sourceDuration"], fixture["edits"])
            again = resolve_captions(fixture["sourceDuration"], fixture["edits"], {"cues": mapped})
            assert_equal(len(again), len(fixture["expected"]), f"{filename}: {name} read back")
            for actual, expected in zip(again, fixture["expected"]):
                assert_equal(actual["text"], expected["text"], f"{filename}: {name} text read back")
                if abs(actual["start"] - expected["start"]) > 0.0011 or abs(actual["end"] - expected["end"]) > 0.0011:
                    raise AssertionError(f"{filename}: {name} times read back: {actual} against {expected}")
    return fixtures


def generate_caption_files():
    def fixture(*args):
        return caption_file_fixture(*args)

    return {
        "srt.json": fixture("A byte order mark and Windows line ends. Text keeps its lines, and hours go past the first.",
            "\ufeff1\r\n00:00:01,000 --> 00:00:02,500\r\nFirst line\r\nSecond line\r\n\r\n2\r\n00:00:03,000 --> 01:00:04,250\r\nThird\r\n",
            [(1, 2.5, "First line\nSecond line"), (3, 3604.25, "Third")], 0),
        "srt-markup.json": fixture("The tags and overrides of an SRT go, and what only looks like them stays. An SRT has no entities.",
            "1\n00:00:01,000 --> 00:00:02,000\n<i>Slanted</i> and <FONT color=\"#fff\">white</FONT>\n\n2\n00:00:03,000 --> 00:00:04,000\n{\\an8}On top\n\n3\n00:00:05,000 --> 00:00:06,000\n3 < 4 & 5 > 2 &amp; <now>\n",
            [(1, 2, "Slanted and white"), (3, 4, "On top"), (5, 6, "3 < 4 & 5 > 2 &amp; <now>")], 0),
        "srt-loose.json": fixture("No number, a dot, a short fraction, no spaces around the arrow, and extra blank lines.",
            "\n\n00:00:01.5 --> 00:00:02.25\nNo number\n\n\n\n7\n0:00:03,000-->0:00:04,000\nNo spaces\n",
            [(1.5, 2.25, "No number"), (3, 4, "No spaces")], 0),
        "srt-bad-blocks.json": fixture("Blocks with no timing, a backwards timing, no text, or only markup are skipped and counted.",
            "1\nnot a time\nHello\n\n2\n00:00:05,000 --> 00:00:04,000\nBackwards\n\n3\n00:00:06,000 --> 00:00:07,000\n\n4\n00:00:08,000 --> 00:00:09,000\n<i></i>\n\n5\n00:00:10,000 --> 00:00:11,000\nGood\n",
            [(10, 11, "Good")], 4),
        "vtt.json": fixture("A title, a comment, a style, a cue name, cue settings, short times, voices, inline times, and entities.",
            "WEBVTT - a title\n\nNOTE a comment\nover two lines\n\nSTYLE\n::cue { color: red }\n\nintro\n00:01.000 --> 00:02.500 align:start position:10%\n<v Sam>Fish &amp; chips</v>\n\n00:00:03.000 --> 00:00:04.000\n<00:00:03.500><c.yellow>1 &lt; 2</c> &gt; 0\n\n01:00:05.000 --> 01:00:06.000\nAn &amp;lt; stays\n",
            [(1, 2.5, "Fish & chips"), (3, 4, "1 < 2 > 0"), (3605, 3606, "An &lt; stays")], 0),
        "vtt-only-a-header.json": fixture("A VTT with no cues has nothing to skip.", "WEBVTT\n", [], 0),
        "not-captions.json": fixture("Text with no times has no cues.", "Just some words.\nNothing here has a time.\n\nAnother paragraph.\n", [], 2),
        "empty.json": fixture("An empty file has no cues.", "", [], 0),
    }


def caption_tidy(text):
    """Section 15.6: runs of white space become one space, and blank lines go."""
    lines = text.replace("\r\n", "\n").replace("\r", "\n").split("\n")
    tidied = [" ".join(line.split()) for line in lines]
    return "\n".join(line for line in tidied if line)


def caption_count(text):
    return sum(1 for character in text if not character.isspace())


def caption_wanted(length, text):
    target = length
    if length < CAPTION_SHORTEST:
        target = 1
    reading = caption_count(text) / CAPTION_FASTEST
    return reading if reading > target else target


def caption_balance(words, n):
    if n <= 1:
        return [words]
    if len(words) <= n:
        return [[word] for word in words]
    groups = []
    cursor = 0
    for group in range(1, n):
        target = len(" ".join(words[cursor:])) / (n - group + 1)
        best = cursor + 1
        best_score = math.inf
        length = -1
        for index in range(cursor, len(words) - (n - group)):
            length += len(words[index]) + 1
            last = words[index][-1]
            bonus = 6 if last in ".!?" else 3 if last in ",;:" else 0
            score = abs(length - target) - bonus
            if score < best_score:
                best_score = score
                best = index + 1
        groups.append(words[cursor:best])
        cursor = best
    groups.append(words[cursor:])
    return groups


def caption_wrap(text):
    words = caption_tidy(text).split()
    if not words or any(len(word) > CAPTION_LONGEST_LINE for word in words):
        return None
    for n in range(1, CAPTION_MOST_LINES + 1):
        lines = [" ".join(group) for group in caption_balance(words, n)]
        if all(len(line) <= CAPTION_LONGEST_LINE for line in lines):
            return "\n".join(lines)
    return None


def caption_split(text):
    words = caption_tidy(text).split()
    if len(words) < 2 or any(len(word) > CAPTION_LONGEST_LINE for word in words):
        return None
    first = max(2, math.ceil(len(" ".join(words)) / (CAPTION_LONGEST_LINE * CAPTION_MOST_LINES)))
    for n in range(first, min(64, len(words)) + 1):
        parts = [caption_wrap(" ".join(group)) for group in caption_balance(words, n)]
        if all(part is not None for part in parts):
            return parts
    return None


def caption_split_timing(start, end, parts):
    weights = [max(1, caption_count(part)) for part in parts]
    total = sum(weights)
    length = max(0, end - start)
    timings = []
    cursor = start
    for index, weight in enumerate(weights):
        following = end if index == len(parts) - 1 else cursor + length * (weight / total)
        timings.append((cursor, following))
        cursor = following
    return timings


def caption_can_split(cue, parts):
    return parts is not None and all(
        e - s >= CAPTION_SHORTEST for s, e in caption_split_timing(cue["start"], cue["end"], parts)
    )


def caption_in_order(cues):
    return sorted(
        ({**cue, "text": cue.get("text") or "", "words": cue.get("words") or []} for cue in cues),
        key=lambda cue: (cue["start"], cue["end"]),
    )


def caption_enough(text):
    """The least time that reads, and a millisecond so rounding cannot leave a cue just short."""
    return max(CAPTION_SHORTEST, caption_count(text) / CAPTION_FASTEST) + CAPTION_ROOM


def caption_present(cue):
    s, e = cue["start"], cue["end"]
    return math.isfinite(s) and math.isfinite(e) and e > s and bool(cue["text"])


def caption_hard(cue):
    length = cue["end"] - cue["start"]
    return length < CAPTION_SHORTEST or caption_count(cue["text"]) / length > CAPTION_FASTEST


def caption_spare(cue):
    if not caption_present(cue):
        return 0
    return min(CAPTION_MOST_MOVED, max(0, cue["end"] - cue["start"] - caption_enough(cue["text"])))


def caption_room(cues, index, duration):
    """The seconds the cue at index can take after its end and before its start."""
    cue = cues[index]
    if index + 1 == len(cues):
        after = duration - cue["end"]
    else:
        following = cues[index + 1]
        if not caption_present(following) or following["start"] < cue["end"]:
            after = 0
        else:
            after = min(duration, following["start"] + caption_spare(following)) - cue["end"]
    if index == 0:
        before = min(CAPTION_MOST_MOVED, cue["start"])
    else:
        previous = cues[index - 1]
        if not caption_present(previous) or previous["end"] > cue["start"]:
            before = 0
        else:
            before = min(CAPTION_MOST_MOVED, cue["start"] - (previous["end"] - caption_spare(previous)))
    return max(0, after), max(0, before)


def caption_spells(words, text):
    return "".join("".join(word["text"].split()) for word in words) == "".join(text.split())


def caption_join(first, second):
    if not caption_present(first) or not caption_present(second):
        return None
    if not 0 <= second["start"] - first["end"] <= CAPTION_MOST_MOVED:
        return None
    text = caption_wrap(first["text"] + " " + second["text"])
    if text is None or second["end"] - first["start"] < caption_enough(text):
        return None
    both = all(cue["words"] and caption_spells(cue["words"], cue["text"]) for cue in (first, second))
    return {**first, "end": second["end"], "text": text, "words": first["words"] + second["words"] if both else []}


def caption_join_order(cues, index):
    """Where a cue too hard to read looks for one to join: the one before it first, unless that ends a sentence."""
    if index > 0 and cues[index - 1]["text"][-1:] not in (".", "!", "?"):
        return [index - 1, index]
    return [index, index - 1]


def caption_can_join(cues, index):
    return any(
        0 <= first and first + 1 < len(cues) and caption_join(cues[first], cues[first + 1]) is not None
        for first in caption_join_order(cues, index)
    )


def check_captions(cues, duration):
    ordered = caption_in_order(cues)
    tidied_cues = [{**cue, "text": caption_tidy(cue["text"])} for cue in ordered]
    findings = []
    previous = None

    def found(index, kind, can_fix):
        findings.append({"cue": index, "kind": kind, "canFix": can_fix})

    for index, cue in enumerate(ordered):
        s, e = cue["start"], cue["end"]
        if not math.isfinite(s) or not math.isfinite(e) or e <= s:
            found(index, "invalidTiming", False)
            continue
        if previous is not None and s < previous["end"]:
            found(index, "overlap", s - previous["start"] >= CAPTION_SHORTEST)
        tidied = caption_tidy(cue["text"])
        if tidied:
            if tidied != cue["text"]:
                found(index, "whitespace", True)
            lines = tidied.split("\n")
            wrapped = caption_wrap(tidied)
            fixes_layout = wrapped is not None or caption_can_split(cue, caption_split(tidied))
            if max(len(line) for line in lines) > CAPTION_LONGEST_LINE:
                found(index, "longLine", fixes_layout)
            if len(lines) > CAPTION_MOST_LINES:
                found(index, "tooManyLines", fixes_layout)
            length = e - s
            limit = duration if index + 1 == len(ordered) else min(ordered[index + 1]["start"], duration)
            can_fix_time = False
            if caption_hard(tidied_cues[index]):
                more = caption_enough(tidied) - length
                can_fix_time = (
                    s + caption_wanted(length, tidied) <= limit
                    or sum(caption_room(tidied_cues, index, duration)) >= more
                    or caption_can_join(tidied_cues, index)
                )
            if length < CAPTION_SHORTEST:
                found(index, "shortDuration", can_fix_time)
            if caption_count(tidied) / length > CAPTION_FASTEST:
                found(index, "readingSpeed", can_fix_time)
        else:
            found(index, "empty", True)
        previous = cue
    return findings


def fix_captions(cues, duration):
    ordered = [cue for cue in caption_in_order(cues)]
    kept = [cue for cue in ordered if caption_tidy(cue["text"])]
    applied = len(ordered) - len(kept)
    for cue in kept:
        tidied = caption_tidy(cue["text"])
        if tidied != cue["text"]:
            cue["text"] = tidied
            applied += 1
    for previous, cue in zip(kept, kept[1:]):
        if cue["start"] < previous["end"] and cue["start"] - previous["start"] >= CAPTION_SHORTEST:
            previous["end"] = cue["start"]
            applied += 1
    laid_out = []
    for cue in kept:
        lines = cue["text"].split("\n")
        if len(lines) <= CAPTION_MOST_LINES and all(len(line) <= CAPTION_LONGEST_LINE for line in lines):
            laid_out.append(cue)
            continue
        wrapped = caption_wrap(cue["text"])
        if wrapped is not None:
            cue["text"] = wrapped
            applied += 1
            laid_out.append(cue)
            continue
        parts = caption_split(cue["text"])
        if not caption_can_split(cue, parts):
            laid_out.append(cue)
            continue
        for part, (s, e) in zip(parts, caption_split_timing(cue["start"], cue["end"], parts)):
            laid_out.append({**cue, "start": s, "end": e, "text": part, "words": []})
        applied += 1
    for index, cue in enumerate(laid_out):
        length = cue["end"] - cue["start"]
        if length <= 0:
            continue
        wanted = caption_wanted(length, cue["text"])
        if wanted <= length:
            continue
        limit = duration if index + 1 == len(laid_out) else min(laid_out[index + 1]["start"], duration)
        if cue["start"] + wanted <= limit:
            cue["end"] = cue["start"] + wanted
            applied += 1
    for index, cue in enumerate(laid_out):
        if not caption_present(cue) or not caption_hard(cue):
            continue
        more = caption_enough(cue["text"]) - (cue["end"] - cue["start"])
        after, before = caption_room(laid_out, index, duration)
        if after + before < more:
            continue
        later = min(more, after)
        earlier = more - later
        if later > 0:
            cue["end"] += later
            if index + 1 < len(laid_out):
                laid_out[index + 1]["start"] = max(laid_out[index + 1]["start"], cue["end"])
        if earlier > 0:
            cue["start"] -= earlier
            if index > 0:
                laid_out[index - 1]["end"] = min(laid_out[index - 1]["end"], cue["start"])
        applied += 1
    index = 0
    while index < len(laid_out):
        if caption_present(laid_out[index]) and caption_hard(laid_out[index]):
            for first in caption_join_order(laid_out, index):
                joined = None
                if 0 <= first and first + 1 < len(laid_out):
                    joined = caption_join(laid_out[first], laid_out[first + 1])
                if joined is not None:
                    laid_out[first:first + 2] = [joined]
                    applied += 1
                    index = first
                    break
        index += 1
    return laid_out, applied


def caption_summary(findings):
    names = [
        ("invalidTiming", "invalid time", "invalid times"),
        ("overlap", "overlap", "overlaps"),
        ("empty", "empty caption", "empty captions"),
        ("whitespace", "with extra space", "with extra space"),
        ("longLine", "long line", "long lines"),
        ("tooManyLines", "with too many lines", "with too many lines"),
        ("shortDuration", "too short", "too short"),
        ("readingSpeed", "too fast to read", "too fast to read"),
    ]
    parts = []
    for kind, one, more in names:
        count = sum(1 for finding in findings if finding["kind"] == kind)
        if count:
            parts.append(f"{count} {one if count == 1 else more}")
    return ", ".join(parts)


def map_caption_times(cues, duration, edits):
    """Section 15.5: the cues of a file timed to the edited video, in source time."""
    start, _, pieces, output_duration = time_map(duration, edits)
    mapped = []
    dropped = 0
    for cue in cues:
        s = output_to_source(cue["start"], start, pieces, output_duration)
        e = output_to_source(cue["end"], start, pieces, output_duration)
        if e > s:
            mapped.append({"start": s, "end": e, "text": cue["text"]})
        else:
            dropped += 1
    return mapped, dropped


def quality_cue(start, end, text, words=None):
    cue = {"id": f"cue-{start}", "start": start, "end": end, "text": text}
    if words is not None:
        cue["words"] = [{"start": s, "end": e, "text": t} for s, e, t in words]
    return cue


def quality_fixture(description, duration, cues, findings, summary, fixed, applied, after):
    """Findings and fixes are worked out by hand, which is what checks the code above."""
    actual = [(f["cue"], f["kind"], f["canFix"]) for f in check_captions(cues, duration)]
    assert_equal(actual, findings, f"{description}: findings")
    assert_equal(caption_summary(check_captions(cues, duration)), summary, f"{description}: summary")
    result, actual_applied = fix_captions(copy.deepcopy(cues), duration)
    assert_equal(actual_applied, applied, f"{description}: applied")
    assert_equal(len(result), len(fixed), f"{description}: fixed count")
    for cue, (start, end, text, words) in zip(result, fixed):
        assert_close(cue["start"], start, f"{description}: start")
        assert_close(cue["end"], end, f"{description}: end")
        assert_equal(cue["text"], text, f"{description}: text")
        assert_equal(len(cue["words"]), words, f"{description}: words")
    remaining = [f["kind"] for f in check_captions(result, duration)]
    assert_equal(remaining, after, f"{description}: after")
    return {
        "description": description,
        "sourceDuration": duration,
        "cues": cues,
        "findings": [{"cue": c, "kind": k, "canFix": f} for c, k, f in findings],
        "summary": summary,
        "fixed": [
            {"start": cue["start"], "end": cue["end"], "text": cue["text"], "wordCount": len(cue["words"])}
            for cue in result
        ],
        "applied": applied,
        "after": after,
    }


LONG_LINE = "This line of a caption is much too long to fit on one line"  # 58 characters
LONG_CUE = (
    "One two three four five six seven eight nine ten eleven twelve thirteen fourteen "
    "fifteen sixteen seventeen eighteen nineteen twenty twentyone twentytwo twentythree"
)  # 163 characters, so more than two full lines
A_WORD_TOO_LONG = "x" * 43


def generate_caption_quality():
    return {
        "clean.json": quality_fixture("Nothing to find and nothing to fix.", 60,
            [quality_cue(1, 3, "A short caption."), quality_cue(3, 5, "Two lines\nof text.")],
            [], "", [(1, 3, "A short caption.", 0), (3, 5, "Two lines\nof text.", 0)], 0, []),
        "invalid-timing.json": quality_fixture("A cue with no time is only reported, and is not the cue before the next one.", 60,
            [quality_cue(4, 4, "No time."), quality_cue(5, 3, "Backwards."), quality_cue(6, 8, "Fine.")],
            [(0, "invalidTiming", False), (1, "invalidTiming", False)], "2 invalid times",
            [(4, 4, "No time.", 0), (5, 3, "Backwards.", 0), (6, 8, "Fine.", 0)], 0,
            ["invalidTiming", "invalidTiming"]),
        "overlap.json": quality_fixture("An overlap is fixed when the later cue starts at least 0.7 after the earlier one, and not otherwise.", 60,
            [quality_cue(1, 4, "Long overlap."), quality_cue(2, 5, "Fixed."), quality_cue(10, 13, "Too close."), quality_cue(10.5, 14, "Not fixed.")],
            [(1, "overlap", True), (3, "overlap", False)], "2 overlaps",
            [(1, 2, "Long overlap.", 0), (2, 5, "Fixed.", 0), (10, 13, "Too close.", 0), (10.5, 14, "Not fixed.", 0)], 1,
            ["overlap"]),
        "empty.json": quality_fixture("An empty cue is removed, and the one after it is compared with it first.", 60,
            [quality_cue(1, 2, "Kept."), quality_cue(3, 4, " \n "), quality_cue(5, 6, "")],
            [(1, "empty", True), (2, "empty", True)], "2 empty captions",
            [(1, 2, "Kept.", 0)], 2, []),
        "whitespace.json": quality_fixture("Extra space and blank lines are tidied, and the words stay.", 60,
            [quality_cue(1, 3, "  Too   many\r\n\r\n spaces ", [(1, 2, "Too"), (2, 3, "many")])],
            [(0, "whitespace", True)], "1 with extra space",
            [(1, 3, "Too many\nspaces", 2)], 1, []),
        "long-line-wraps.json": quality_fixture("A line that is too long becomes two balanced lines, and the words stay.", 60,
            [quality_cue(1, 6, LONG_LINE, [(1, 6, "This")])],
            [(0, "longLine", True)], "1 long line",
            [(1, 6, "This line of a caption is much\ntoo long to fit on one line", 1)], 1, []),
        "too-many-lines-wrap.json": quality_fixture("Three short lines fit on two.", 60,
            [quality_cue(1, 6, "One\nTwo\nThree")],
            [(0, "tooManyLines", True)], "1 with too many lines",
            [(1, 6, "One Two Three", 0)], 1, []),
        "too-long-splits.json": quality_fixture("Text that cannot fit on two lines becomes cues that share its time by their length, and only the first keeps its place. Their words are gone.", 60,
            [quality_cue(0, 16, LONG_CUE, [(0, 16, "One")])],
            [(0, "longLine", True)], "1 long line",
            [
                (0, 16 * 45 / 141, "One two three four five six\nseven eight nine ten eleven", 0),
                (16 * 45 / 141, 16 * 90 / 141, "twelve thirteen fourteen\nfifteen sixteen seventeen", 0),
                (16 * 90 / 141, 16, "eighteen nineteen twenty\ntwentyone twentytwo twentythree", 0),
            ], 1, []),
        "too-long-too-short-to-split.json": quality_fixture("Parts that would last under 0.7 seconds are not made: reading speed is all that is left, and there is no room to extend.", 8,
            [quality_cue(7, 8, LONG_CUE)],
            [(0, "longLine", False), (0, "readingSpeed", False)], "1 long line, 1 too fast to read",
            [(7, 8, LONG_CUE, 0)], 0, ["longLine", "readingSpeed"]),
        "a-word-too-long.json": quality_fixture("A word longer than a line cannot be wrapped or split.", 60,
            [quality_cue(1, 6, A_WORD_TOO_LONG + " tail")],
            [(0, "longLine", False)], "1 long line",
            [(1, 6, A_WORD_TOO_LONG + " tail", 0)], 0, ["longLine"]),
        "short-extends.json": quality_fixture("A short cue lasts a second when there is room, and only as long as it needs when there is less.", 60,
            [quality_cue(1, 1.5, "Hi."), quality_cue(5, 5.5, "Tight."), quality_cue(5.75, 8, "Next.")],
            [(0, "shortDuration", True), (1, "shortDuration", True)], "2 too short",
            [(1, 2, "Hi.", 0), (5, 5.701, "Tight.", 0), (5.75, 8, "Next.", 0)], 2, []),
        "fast-extends.json": quality_fixture("A cue too fast to read lasts as long as its text needs, up to the next cue, or borrows what the cues around it can spare.", 60,
            [quality_cue(1, 2, "Thirty characters of plain text"), quality_cue(10, 11, "Thirty characters of plain text"), quality_cue(11.25, 12, "Close.")],
            [(0, "readingSpeed", True), (1, "readingSpeed", True)], "2 too fast to read",
            [(1, 2.35, "Thirty characters of plain text", 0), (9.948, 11.299, "Thirty characters of plain text", 0), (11.299, 12, "Close.", 0)], 2,
            []),
        "end-of-recording.json": quality_fixture("A cue is not extended past the end of the recording, so it starts a little earlier instead.", 2,
            [quality_cue(1.5, 1.75, "Hi.")],
            [(0, "shortDuration", True)], "1 too short",
            [(1.299, 2, "Hi.", 0)], 1, []),
        "borrow.json": quality_fixture("A cue too fast to read takes what the next cue can spare after it, and up to half a second before it, and those cues move over.", 60,
            [quality_cue(0, 3, "A calm first caption."), quality_cue(3, 4, "This caption has rather a lot to say."), quality_cue(4, 5, "Then a pause.")],
            [(1, "readingSpeed", True)], "1 too fast to read",
            [(0, 2.798, "A calm first caption.", 0), (2.798, 4.299, "This caption has rather a lot to say.", 0), (4.299, 5, "Then a pause.", 0)], 1,
            []),
        "join-previous.json": quality_fixture("A cue too short to read that cannot borrow joins the cue before it, when that does not end a sentence, and keeps both cues' words.", 60,
            [
                quality_cue(0, 1.7, "multiple sessions, like, that's your",
                    [(0, 0.4, "multiple"), (0.4, 0.8, "sessions,"), (0.8, 1.1, "like,"), (1.1, 1.4, "that's"), (1.4, 1.7, "your")]),
                quality_cue(1.7, 2.1, "go-to.", [(1.7, 2.1, "go-to.")]),
                quality_cue(2.1, 2.85, "Next one."),
            ],
            [(1, "shortDuration", True)], "1 too short",
            [(0, 2.1, "multiple sessions, like,\nthat's your go-to.", 6), (2.1, 2.85, "Next one.", 0)], 1,
            []),
        "join-next.json": quality_fixture("A cue too short to read after one that ends a sentence joins the cue after it, and its words go when one of them has none.", 60,
            [quality_cue(1.3, 2.2, "That is all."), quality_cue(2.2, 2.5, "So"), quality_cue(2.5, 3.3, "here we go.", [(2.5, 3.3, "here")])],
            [(1, "shortDuration", True)], "1 too short",
            [(1.3, 2.2, "That is all.", 0), (2.2, 3.3, "So here we go.", 0)], 1,
            []),
        "back-to-back.json": quality_fixture("Fast speech in cues back to back leaves nothing to borrow and is too much to join, so it is only reported.", 2,
            [quality_cue(0, 1, "Every word here comes out fast."), quality_cue(1, 2, "and the next one is just as quick.")],
            [(0, "readingSpeed", False), (1, "readingSpeed", False)], "2 too fast to read",
            [(0, 1, "Every word here comes out fast.", 0), (1, 2, "and the next one is just as quick.", 0)], 0,
            ["readingSpeed", "readingSpeed"]),
        "unsorted.json": quality_fixture("Findings name a cue by its place in time order, and fixes come back in that order.", 60,
            [quality_cue(5, 6, " Later"), quality_cue(1, 2, "Earlier.")],
            [(1, "whitespace", True)], "1 with extra space",
            [(1, 2, "Earlier.", 0), (5, 6, "Later", 0)], 1, []),
    }


def generate_caption_imports():
    def fixture(description, duration, edits, cues, expected, dropped):
        mapped, actual_dropped = map_caption_times(cues, duration, edits)
        assert_equal(actual_dropped, dropped, f"{description}: dropped")
        assert_equal(len(mapped), len(expected), f"{description}: how many cues")
        for cue, (start, end) in zip(mapped, expected):
            assert_close(cue["start"], start, f"{description}: start")
            assert_close(cue["end"], end, f"{description}: end")
        return {"description": description, "sourceDuration": duration, "edits": edits, "cues": cues, "expected": mapped, "dropped": dropped}

    def cue(start, end):
        return {"start": start, "end": end, "text": f"At {start}"}

    return {
        "no-edits.json": fixture("With no edits the times are the same, and a cue past the end has no time left.", 20, caption_edits(),
            [cue(1, 2), cue(19, 25), cue(21, 22)], [(1, 2), (19, 20)], 1),
        "trim.json": fixture("The start of the video is the start of the trim.", 20, caption_edits(2, 10),
            [cue(0, 1), cue(7, 9)], [(2, 3), (9, 10)], 0),
        "cut.json": fixture("A time at the end of a piece is the start of the next, so a cue that ends at a cut reaches over it, and section 15.2 clips it.", 20, caption_edits(cuts=[(4, 6)]),
            [cue(3, 4), cue(4, 5), cue(3, 5)], [(3, 6), (6, 7), (3, 7)], 0),
        "speed.json": fixture("Output time in a faster piece takes in more of the recording.", 20, caption_edits(speeds=[(5, 10, 2)]),
            [cue(4, 6), cue(6, 8)], [(4, 7), (7, 10.5)], 0),
    }


def parse_path(path):
    parts = []
    for piece in path.split("."):
        while "[" in piece:
            before, rest = piece.split("[", 1)
            if before:
                parts.append(before)
            index, piece = rest.split("]", 1)
            parts.append(int(index))
            if piece.startswith("."):
                piece = piece[1:]
        if piece:
            parts.append(piece)
    return parts


def path_state(root, path):
    current = root
    for part in parse_path(path):
        if isinstance(part, int):
            if not isinstance(current, list) or part >= len(current):
                return False, None
            current = current[part]
        else:
            if not isinstance(current, dict) or part not in current:
                return False, None
            current = current[part]
    return True, current


def verify_claims(files):
    for rel, claims in CLAIMS.items():
        fixture = files[rel]
        serialized = json.loads(json_text(fixture))
        for path in claims["null"]:
            present, value = path_state(serialized, path)
            if not present or value is not None:
                raise AssertionError(f"{rel}: claimed null path {path} is {value!r} (present={present})")
        for path in claims["omitted"]:
            present, value = path_state(serialized, path)
            if present:
                raise AssertionError(f"{rel}: claimed omitted path {path} is present with {value!r}")
        for path, expected in claims["unknown"].items():
            present, value = path_state(serialized, path)
            if not present or value != expected:
                raise AssertionError(f"{rel}: claimed unknown path {path} expected {expected!r}, got {value!r}")


def generated_files():
    CLAIMS.clear()
    files = {}
    for filename, fixture in generate_canvases().items():
        files[Path("canvas") / filename] = fixture
    for filename, fixture in generate_layouts().items():
        files[Path("layout") / filename] = fixture
    for filename, fixture in generate_zoom_layouts().items():
        files[Path("layout") / filename] = fixture
    for filename, fixture in generate_scene_layouts().items():
        files[Path("layout") / filename] = fixture
    for filename, fixture in generate_timemaps().items():
        files[Path("timemap") / filename] = fixture
    for filename, fixture in generate_autozooms().items():
        files[Path("autozoom") / filename] = fixture
    for filename, fixture in generate_recordings().items():
        files[Path("recording") / filename] = fixture
    for filename, fixture in generate_cursors().items():
        files[Path("cursor") / filename] = fixture
    for filename, fixture in generate_captions().items():
        files[Path("captions") / filename] = fixture
    for filename, fixture in generate_caption_files().items():
        files[Path("captionfiles") / filename] = fixture
    for filename, fixture in generate_caption_quality().items():
        files[Path("captionquality") / filename] = fixture
    for filename, fixture in generate_caption_imports().items():
        files[Path("captionimport") / filename] = fixture
    verify_claims(files)
    return files


def json_text(value):
    return json.dumps(value, indent=2, ensure_ascii=False) + "\n"


def write_json(path, value):
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(json_text(value), encoding="utf-8", newline="\n")


def check_files(files):
    expected = {FIXTURES / rel for rel in files}
    actual = set()
    for directory in FIXTURE_DIRS:
        if directory.exists():
            actual.update(path for path in directory.rglob("*.json"))
    stray = sorted(actual - expected)
    missing = sorted(expected - actual)
    changed = []
    for rel, value in files.items():
        path = FIXTURES / rel
        if path.exists() and path.read_text(encoding="utf-8") != json_text(value):
            changed.append(path)
    if stray or missing or changed:
        for path in stray:
            print(f"stray fixture: {path.relative_to(ROOT)}", file=sys.stderr)
        for path in missing:
            print(f"missing fixture: {path.relative_to(ROOT)}", file=sys.stderr)
        for path in changed:
            print(f"outdated fixture: {path.relative_to(ROOT)}", file=sys.stderr)
        return 1
    return 0


def write_files(files):
    for directory in FIXTURE_DIRS:
        if directory.exists():
            shutil.rmtree(directory)
    for rel, fixture in files.items():
        write_json(FIXTURES / rel, fixture)


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--check", action="store_true", help="exit non-zero if generated fixtures differ from disk")
    args = parser.parse_args()
    files = generated_files()
    if args.check:
        return check_files(files)
    write_files(files)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
