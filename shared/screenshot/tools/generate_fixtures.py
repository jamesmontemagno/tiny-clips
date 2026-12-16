#!/usr/bin/env python3
"""Generate Tiny Clips screenshot editor shared golden fixtures.

This is a stdlib-only reference implementation of the annotation geometry the
macOS and Windows editors share (see docs/screenshot-annotation-strokes-research.md).
It intentionally does not import platform code.
"""

from __future__ import annotations

import argparse
import json
import math
import shutil
import sys
from pathlib import Path


ROOT = Path(__file__).resolve().parents[3]
FIXTURES = ROOT / "shared" / "screenshot" / "fixtures"
ARROW_DIR = FIXTURES / "arrow"
ALIGNMENT_DIR = FIXTURES / "alignment"
LINE_DIR = FIXTURES / "line"
PEN_DIR = FIXTURES / "pen"
POINTER_DIR = FIXTURES / "pointer"
CALLOUT_DIR = FIXTURES / "callout"
MAGNIFY_DIR = FIXTURES / "magnify"
SHAPES_DIR = FIXTURES / "shapes"
FIXTURE_DIRS = [ARROW_DIR, ALIGNMENT_DIR, LINE_DIR, PEN_DIR, POINTER_DIR, CALLOUT_DIR, MAGNIFY_DIR, SHAPES_DIR]

# Arrow geometry. Points are y-down; widths are in source-image pixels and `scale` is the
# caller's units per image pixel. An arrow is one filled outline: a tapered shaft along a
# quadratic Bezier, the head, and the tail cap. `bend` is how far the curve's midpoint sits from
# the chord's midpoint, as a fraction of the chord length; positive bows left of travel.
MINIMUM_HEAD_LENGTH = 12
HEAD_LENGTH_PER_WIDTH = 3.5
HEAD_SPREAD = math.pi / 7
MAXIMUM_HEAD_FRACTION = 0.45
SHAFT_END_FRACTION = 0.8
SHAFT_SAMPLES = 24
CAP_SEGMENTS = 8
CORNER_SEGMENTS = 6
TRIM_ITERATIONS = 40
VALID_CAPS = {"butt", "round", "square"}
ARROW_PRESETS = {
    "classic": {"bend": 0, "startWidthScale": 1, "endWidthScale": 1, "headScale": 1},
    "tapered": {"bend": 0, "startWidthScale": 0.25, "endWidthScale": 1, "headScale": 1.2},
}


def point(x, y):
    return {"x": x, "y": y}


def add(a, b):
    return point(a["x"] + b["x"], a["y"] + b["y"])


def sub(a, b):
    return point(a["x"] - b["x"], a["y"] - b["y"])


def mul(a, k):
    return point(a["x"] * k, a["y"] * k)


def length(a):
    return math.sqrt(a["x"] * a["x"] + a["y"] * a["y"])


def normalize(a, fallback):
    n = length(a)
    return mul(a, 1 / n) if n > 1e-9 else fallback


def lerp(a, b, t):
    return point(a["x"] + (b["x"] - a["x"]) * t, a["y"] + (b["y"] - a["y"]) * t)


def clamp(v, lo, hi):
    return max(lo, min(hi, v))


def head_length(width):
    return max(MINIMUM_HEAD_LENGTH, width * HEAD_LENGTH_PER_WIDTH)


def right_normal(direction):
    """The unit normal to the right of travel in a y-down space."""
    return point(-direction["y"], direction["x"])


def quad(p0, c, p2, t):
    u = 1 - t
    return point(
        u * u * p0["x"] + 2 * u * t * c["x"] + t * t * p2["x"],
        u * u * p0["y"] + 2 * u * t * c["y"] + t * t * p2["y"],
    )


def quad_tangent(p0, c, p2, t):
    return point(
        2 * (1 - t) * (c["x"] - p0["x"]) + 2 * t * (p2["x"] - c["x"]),
        2 * (1 - t) * (c["y"] - p0["y"]) + 2 * t * (p2["y"] - c["y"]),
    )


def arrow_handle(start, end, bend):
    """The point on the curve at t = 1/2, where the bend handle sits."""
    chord = sub(end, start)
    mid = lerp(start, end, 0.5)
    n = right_normal(normalize(chord, point(1, 0)))
    return sub(mid, mul(n, bend * length(chord)))


def arrow_bend(start, end, handle):
    """The bend that puts the curve's midpoint nearest `handle`, clamped to -1...1."""
    chord = sub(end, start)
    l = length(chord)
    if l < 0.001:
        return 0
    n = right_normal(mul(chord, 1 / l))
    offset = sub(handle, lerp(start, end, 0.5))
    return clamp(-(offset["x"] * n["x"] + offset["y"] * n["y"]) / l, -1, 1)


def cubic(p0, c1, c2, p3, t):
    u = 1 - t
    a, b, c, d = u * u * u, 3 * u * u * t, 3 * u * t * t, t * t * t
    return point(
        a * p0["x"] + b * c1["x"] + c * c2["x"] + d * p3["x"],
        a * p0["y"] + b * c1["y"] + c * c2["y"] + d * p3["y"],
    )


def cubic_tangent(p0, c1, c2, p3, t):
    u = 1 - t
    a, b, c = 3 * u * u, 6 * u * t, 3 * t * t
    return point(
        a * (c1["x"] - p0["x"]) + b * (c2["x"] - c1["x"]) + c * (p3["x"] - c2["x"]),
        a * (c1["y"] - p0["y"]) + b * (c2["y"] - c1["y"]) + c * (p3["y"] - c2["y"]),
    )


def arrow_centerline(start, end, control):
    """The arrow's centerline as a cubic: its bend's quadratic, raised to a cubic."""
    return start, add(start, mul(sub(control, start), 2 / 3)), add(end, mul(sub(control, end), 2 / 3)), end


def corner(prev, vertex, nxt, size, join):
    if join == "miter" or size <= 0:
        return [vertex]
    to_prev = sub(prev, vertex)
    to_next = sub(nxt, vertex)
    k = min(size, 0.45 * length(to_prev), 0.45 * length(to_next))
    a = add(vertex, mul(normalize(to_prev, point(0, 0)), k))
    b = add(vertex, mul(normalize(to_next, point(0, 0)), k))
    if join == "bevel":
        return [a, b]
    return [quad(a, vertex, b, j / CORNER_SEGMENTS) for j in range(CORNER_SEGMENTS + 1)]


def arrow_outline(start, end, width, bend, start_scale, end_scale, head_scale, start_cap, join, scale):
    if start_cap not in VALID_CAPS:
        raise ValueError(f"unknown cap {start_cap!r}")
    if join not in VALID_JOINS:
        raise ValueError(f"unknown join {join!r}")
    chord = sub(end, start)
    l = length(chord)
    handle = arrow_handle(start, end, bend)
    control = sub(mul(handle, 2), lerp(start, end, 0.5))
    if l < 0.001:
        return {"control": control, "handle": handle, "points": []}
    u = mul(chord, 1 / l)
    p0, c1, c2, p3 = arrow_centerline(start, end, control)

    head = min(head_scale * head_length(width) * scale, MAXIMUM_HEAD_FRACTION * l)
    tip_direction = normalize(sub(p3, c2), u)
    angle = math.atan2(tip_direction["y"], tip_direction["x"])
    wing_right = point(p3["x"] - head * math.cos(angle - HEAD_SPREAD), p3["y"] - head * math.sin(angle - HEAD_SPREAD))
    wing_left = point(p3["x"] - head * math.cos(angle + HEAD_SPREAD), p3["y"] - head * math.sin(angle + HEAD_SPREAD))

    # The shaft stops where the curve is as far from the tip as the head's base.
    base = head * math.cos(HEAD_SPREAD)
    lo, hi = 0.0, 1.0
    for _ in range(TRIM_ITERATIONS):
        m = (lo + hi) / 2
        if length(sub(cubic(p0, c1, c2, p3, m), p3)) > base:
            lo = m
        else:
            hi = m
    trim = (lo + hi) / 2

    start_half = width * start_scale / 2 * scale
    end_half = min(width * end_scale / 2 * scale, SHAFT_END_FRACTION * head * math.sin(HEAD_SPREAD))
    left, right = shaft_edges(p0, c1, c2, p3, trim, start_half, end_half, u)

    size = min(width / 2 * scale, 0.2 * head)
    points = list(left)
    points += corner(left[-1], wing_left, p3, size, join)
    points += corner(wing_left, p3, wing_right, size, join)
    points += corner(p3, wing_right, right[-1], size, join)
    points += list(reversed(right))

    tail_tangent = normalize(cubic_tangent(p0, c1, c2, p3, 0), u)
    points += cap_points(p0, mul(tail_tangent, -1), mul(right_normal(tail_tangent), -1), start_half, start_cap)
    return {"control": control, "handle": handle, "points": points}


def shaft_edges(p0, c1, c2, p3, t_end, start_half, end_half, fallback):
    """The left and right edges of a stroke along a cubic, from t = 0 to `t_end`, whose half
    width runs from `start_half` to `end_half`."""
    left, right = [], []
    for i in range(SHAFT_SAMPLES + 1):
        f = i / SHAFT_SAMPLES
        t = t_end * f
        p = cubic(p0, c1, c2, p3, t)
        n = right_normal(normalize(cubic_tangent(p0, c1, c2, p3, t), fallback))
        half = start_half + (end_half - start_half) * f
        left.append(sub(p, mul(n, half)))
        right.append(add(p, mul(n, half)))
    return left, right


# Stroke alignment for closed shapes. A rectangle's stroke is drawn as a filled ring: the outer
# outline (corners shaped by the join) minus the inner rectangle (always sharp). An ellipse's
# outer edge is not an ellipse, so renderers that can clip use a doubled stroke clipped to the
# shape; `centerline` is the ellipse to stroke where they cannot (an approximation).
VALID_ALIGNMENTS = {"center", "inside", "outside"}
VALID_JOINS = {"miter", "round", "bevel"}


def rect(x, y, width, height):
    return {"x": x, "y": y, "width": width, "height": height}


def inset(r, d):
    """Insets by d (outsets when negative), never below an empty rectangle at the center."""
    dx = min(d, r["width"] / 2)
    dy = min(d, r["height"] / 2)
    return rect(r["x"] + dx, r["y"] + dy, r["width"] - 2 * dx, r["height"] - 2 * dy)


def rect_stroke_ring(bounds, width, alignment, join):
    if alignment not in VALID_ALIGNMENTS:
        raise ValueError(f"unknown alignment {alignment!r}")
    if join not in VALID_JOINS:
        raise ValueError(f"unknown join {join!r}")
    outer_offset = {"center": width / 2, "inside": 0, "outside": width}[alignment]
    inner_inset = {"center": width / 2, "inside": width, "outside": 0}[alignment]
    return {
        "outer": inset(bounds, -outer_offset),
        "outerJoin": join if outer_offset > 0 else "miter",
        "cornerSize": outer_offset if outer_offset > 0 and join != "miter" else 0,
        "inner": inset(bounds, inner_inset),
    }


def ellipse_centerline(bounds, width, alignment):
    if alignment not in VALID_ALIGNMENTS:
        raise ValueError(f"unknown alignment {alignment!r}")
    return inset(bounds, {"center": 0, "inside": width / 2, "outside": -width / 2}[alignment])


def generate_alignments():
    bounds_cases = [rect(40, 30, 200, 120), rect(10, 10, 6, 40)]
    rect_cases = []
    for bounds in bounds_cases:
        for alignment in sorted(VALID_ALIGNMENTS):
            for join in sorted(VALID_JOINS):
                rect_cases.append({
                    "bounds": bounds,
                    "width": 8,
                    "alignment": alignment,
                    "join": join,
                    "expected": rect_stroke_ring(bounds, 8, alignment, join),
                })
    ellipse_cases = []
    for bounds in bounds_cases:
        for alignment in sorted(VALID_ALIGNMENTS):
            ellipse_cases.append({
                "bounds": bounds,
                "width": 8,
                "alignment": alignment,
                "expected": ellipse_centerline(bounds, 8, alignment),
            })
    return {
        "rectangle.json": {
            "description": "Rectangle stroke rings for each alignment and join, including a rectangle narrower than an inside stroke.",
            "cases": rect_cases,
        },
        "ellipse.json": {
            "description": "The ellipse to stroke for each alignment where a renderer cannot clip; inside never shrinks below empty.",
            "cases": ellipse_cases,
        },
    }


def line_outline(start, end, width, start_cap, end_cap, scale):
    """A line's filled outline: its two edges joined by each end's cap."""
    for cap in (start_cap, end_cap):
        if cap not in VALID_CAPS:
            raise ValueError(f"unknown cap {cap!r}")
    chord = sub(end, start)
    if length(chord) < 0.001:
        return []
    u = normalize(chord, point(1, 0))
    n = right_normal(u)
    half = width / 2 * scale
    points = [sub(start, mul(n, half)), sub(end, mul(n, half))]
    points += cap_points(end, u, n, half, end_cap)
    points += [add(end, mul(n, half)), add(start, mul(n, half))]
    points += cap_points(start, mul(u, -1), mul(n, -1), half, start_cap)
    return points


def cap_points(center, outward, normal, half, cap):
    """Points between a line's left edge and right edge around one end, going away along
    `outward`. `normal` points from the edge the outline arrives on to the one it leaves by."""
    if cap == "round":
        return [
            add(center, add(
                mul(normal, -half * math.cos(math.pi * j / CAP_SEGMENTS)),
                mul(outward, half * math.sin(math.pi * j / CAP_SEGMENTS)),
            ))
            for j in range(1, CAP_SEGMENTS)
        ]
    if cap == "square":
        out = mul(outward, half)
        return [add(sub(center, mul(normal, half)), out), add(add(center, mul(normal, half)), out)]
    return []


# Freehand pen: a port of perfect-freehand's getStroke (MIT, (c) 2021 Stephen Ruiz Ltd,
# github.com/steveruizok/perfect-freehand at 176e00f) with fixed options: size = the stroke width,
# thinning 0.3 (so a stroke reads close to its width), smoothing 0.5, streamline 0.5, simulated pressure, linear easing, both ends
# tapered over PEN_TAPER_PER_WIDTH widths, and the stroke treated as complete. Lengths use
# sqrt rather than hypot so every platform rounds the same way; the cap loops keep the
# source's accumulating steps for the same reason.
PEN_THINNING = 0.3
PEN_SMOOTHING = 0.5
PEN_STREAMLINE = 0.5
PEN_TAPER_PER_WIDTH = 3
RATE_OF_PRESSURE_CHANGE = 0.275
FIXED_PI = math.pi + 0.0001
START_CAP_SEGMENTS = 13
END_CAP_SEGMENTS = 29
CORNER_CAP_SEGMENTS = 13
END_NOISE_THRESHOLD = 3
MIN_STREAMLINE_T = 0.15
STREAMLINE_T_RANGE = 0.85
MIN_RADIUS = 0.01
DEFAULT_FIRST_PRESSURE = 0.25
DEFAULT_PRESSURE = 0.5


def v_len(a):
    return math.sqrt(a["x"] * a["x"] + a["y"] * a["y"])


def v_uni(a):
    n = v_len(a)
    return point(a["x"] / n, a["y"] / n)


def v_per(a):
    return point(a["y"], -a["x"])


def v_dpr(a, b):
    return a["x"] * b["x"] + a["y"] * b["y"]


def v_dist2(a, b):
    dx = a["x"] - b["x"]
    dy = a["y"] - b["y"]
    return dx * dx + dy * dy


def v_lrp(a, b, t):
    return point(a["x"] + (b["x"] - a["x"]) * t, a["y"] + (b["y"] - a["y"]) * t)


def v_rot_around(a, c, r):
    s_, c_ = math.sin(r), math.cos(r)
    px = a["x"] - c["x"]
    py = a["y"] - c["y"]
    return point(px * c_ - py * s_ + c["x"], px * s_ + py * c_ + c["y"])


def simulate_pressure(prev, distance, size):
    sp = min(1, distance / size)
    rp = min(1, 1 - sp)
    return min(1, prev + (rp - prev) * (sp * RATE_OF_PRESSURE_CHANGE))


def stroke_radius(size, pressure):
    return size * (0.5 - PEN_THINNING * (0.5 - pressure))


def pen_stroke_points(pts, size):
    """getStrokePoints with last = true. `pts` are input points without pressure."""
    if not pts:
        return []
    t = MIN_STREAMLINE_T + (1 - PEN_STREAMLINE) * STREAMLINE_T_RANGE
    if len(pts) == 2:
        last = pts[1]
        pts = [pts[0]] + [v_lrp(pts[0], last, i / 4) for i in range(1, 5)]
    if len(pts) == 1:
        pts = [pts[0], add(pts[0], point(1, 1))]
    stroke = [{"point": pts[0], "pressure": DEFAULT_FIRST_PRESSURE, "vector": point(1, 1), "distance": 0, "runningLength": 0}]
    reached_minimum = False
    running = 0
    prev = stroke[0]
    last_index = len(pts) - 1
    for i in range(1, len(pts)):
        p = pts[i] if i == last_index else v_lrp(prev["point"], pts[i], t)
        if p["x"] == prev["point"]["x"] and p["y"] == prev["point"]["y"]:
            continue
        distance = v_len(sub(p, prev["point"]))
        running += distance
        if i < last_index and not reached_minimum:
            if running < size:
                continue
            reached_minimum = True
        prev = {
            "point": p,
            "pressure": DEFAULT_PRESSURE,
            "vector": v_uni(sub(prev["point"], p)),
            "distance": distance,
            "runningLength": running,
        }
        stroke.append(prev)
    stroke[0]["vector"] = stroke[1]["vector"] if len(stroke) > 1 else point(0, 0)
    return stroke


def pen_outline(input_points, width):
    """getStrokeOutlinePoints for the fixed options above."""
    size = width
    points = pen_stroke_points(input_points, size)
    if not points or size <= 0:
        return []
    total = points[-1]["runningLength"]
    taper_start = size * PEN_TAPER_PER_WIDTH
    taper_end = size * PEN_TAPER_PER_WIDTH
    min_distance = (size * PEN_SMOOTHING) ** 2
    left, right = [], []

    prev_pressure = points[0]["pressure"]
    for curr in points[:10]:
        prev_pressure = (prev_pressure + simulate_pressure(prev_pressure, curr["distance"], size)) / 2

    radius = stroke_radius(size, points[-1]["pressure"])
    first_radius = None
    prev_vector = points[0]["vector"]
    prev_left = points[0]["point"]
    prev_right = prev_left
    temp_left = prev_left
    temp_right = prev_right
    prev_sharp = False

    for i, sp in enumerate(points):
        p, vector, distance, running = sp["point"], sp["vector"], sp["distance"], sp["runningLength"]
        is_last = i == len(points) - 1
        if not is_last and total - running < END_NOISE_THRESHOLD:
            continue
        pressure = simulate_pressure(prev_pressure, distance, size)
        radius = stroke_radius(size, pressure)
        if first_radius is None:
            first_radius = radius
        start_strength = (lambda x: x * (2 - x))(running / taper_start) if running < taper_start else 1
        end_strength = (lambda x: (x - 1) * (x - 1) * (x - 1) + 1)((total - running) / taper_end) if total - running < taper_end else 1
        radius = max(MIN_RADIUS, radius * min(start_strength, end_strength))

        next_vector = (points[i + 1] if not is_last else sp)["vector"]
        next_dpr = v_dpr(vector, next_vector) if not is_last else 1.0
        prev_dpr = v_dpr(vector, prev_vector)
        is_sharp = prev_dpr < 0 and not prev_sharp
        is_next_sharp = next_dpr < 0
        if is_sharp or is_next_sharp:
            offset = mul(v_per(prev_vector), radius)
            step = 1 / CORNER_CAP_SEGMENTS
            t = 0
            while t <= 1:
                temp_left = v_rot_around(sub(p, offset), p, FIXED_PI * t)
                left.append(temp_left)
                temp_right = v_rot_around(add(p, offset), p, FIXED_PI * -t)
                right.append(temp_right)
                t += step
            prev_left = temp_left
            prev_right = temp_right
            if is_next_sharp:
                prev_sharp = True
            continue
        prev_sharp = False
        if is_last:
            offset = mul(v_per(vector), radius)
            left.append(sub(p, offset))
            right.append(add(p, offset))
            continue
        offset = mul(v_per(v_lrp(next_vector, vector, next_dpr)), radius)
        temp_left = sub(p, offset)
        if i <= 1 or v_dist2(prev_left, temp_left) > min_distance:
            left.append(temp_left)
            prev_left = temp_left
        temp_right = add(p, offset)
        if i <= 1 or v_dist2(prev_right, temp_right) > min_distance:
            right.append(temp_right)
            prev_right = temp_right
        prev_pressure = pressure
        prev_vector = vector

    first = points[0]["point"]
    last = points[-1]["point"] if len(points) > 1 else add(points[0]["point"], point(1, 1))
    if len(points) == 1:
        # A dot: the stroke is complete, so even a tapered one draws a circle.
        center = first
        start = add(center, mul(v_uni(v_per(sub(center, add(center, point(1, 1))))), -(first_radius or radius)))
        dot = []
        step = 1 / START_CAP_SEGMENTS
        t = step
        while t <= 1:
            dot.append(v_rot_around(start, center, FIXED_PI * 2 * t))
            t += step
        return dot
    # Both ends taper, so there is no start cap and the end is the last point.
    return left + [last] + list(reversed(right))


def pen_case(description, points, width):
    pts = [point(x, y) for x, y in points]
    return {"description": description, "points": pts, "width": width, "expected": pen_outline(pts, width)}


def generate_pens():
    wave = [(20 + i * 6, 100 + 30 * math.sin(i / 5)) for i in range(60)]
    zigzag = [(20 + i * 4, 60) for i in range(30)] + [(136 - i * 4, 60 + i * 3) for i in range(1, 30)]
    slow = [(50 + i * 0.5, 50 + i * 0.25) for i in range(80)]
    return {
        "pen.json": {
            "description": "Freehand outlines: a smooth wave, a sharp reversal, slow dense input, a two-point dash, a single dot, and a thick stroke.",
            "cases": [
                pen_case("wave", wave, 6),
                pen_case("sharp reversal", zigzag, 8),
                pen_case("slow dense input", slow, 4),
                pen_case("two points", [(10, 10), (90, 40)], 6),
                pen_case("single point", [(40, 40)], 10),
                pen_case("thick wave", wave, 24),
            ],
        },
    }


def line_case(start, end, width, start_cap, end_cap, scale=1):
    start = point(*start)
    end = point(*end)
    return {
        "start": start,
        "end": end,
        "width": width,
        "startCap": start_cap,
        "endCap": end_cap,
        "scale": scale,
        "expected": line_outline(start, end, width, start_cap, end_cap, scale),
    }


def generate_lines():
    return {
        "line.json": {
            "description": "Straight line outlines for each pair of end caps, a diagonal, a preview scale, and a zero-length line (no points).",
            "cases": [
                line_case((100, 100), (400, 100), 8, start_cap, end_cap)
                for start_cap in sorted(VALID_CAPS)
                for end_cap in sorted(VALID_CAPS)
            ] + [
                line_case((50, 300), (350, 60), 6, "round", "square"),
                line_case((100, 100), (400, 100), 6, "round", "round", scale=0.5),
                line_case((120, 80), (120, 80), 6, "round", "round"),
            ],
        },
    }


def arrow_case(start, end, width, preset=None, scale=1, start_cap="round", join="round", **overrides):
    values = dict(ARROW_PRESETS[preset or "classic"])
    values.update(overrides)
    start = point(*start)
    end = point(*end)
    return {
        "start": start,
        "end": end,
        "width": width,
        "bend": values["bend"],
        "startWidthScale": values["startWidthScale"],
        "endWidthScale": values["endWidthScale"],
        "headScale": values["headScale"],
        "startCap": start_cap,
        "join": join,
        "scale": scale,
        "expected": arrow_outline(
            start, end, width, values["bend"], values["startWidthScale"], values["endWidthScale"],
            values["headScale"], start_cap, join, scale,
        ),
    }


def arrow_variety(preset=None, **overrides):
    return [
        arrow_case((100, 100), (400, 100), 2, preset, **overrides),
        arrow_case((100, 100), (400, 100), 10, preset, **overrides),
        arrow_case((50, 300), (350, 60), 6, preset, **overrides),
        arrow_case((200, 400), (200, 80), 4, preset, **overrides),
        arrow_case((10, 10), (22, 14), 8, preset, **overrides),
        arrow_case((100, 100), (400, 100), 6, preset, scale=0.5, **overrides),
    ]


def generate_arrows():
    fixtures = {}
    for preset in sorted(ARROW_PRESETS):
        fixtures[f"{preset}.json"] = {
            "description": f"The {preset} preset: thin (minimum head), thick, diagonal, upward, short (head clamp), and a preview scale.",
            "preset": ARROW_PRESETS[preset],
            "cases": arrow_variety(preset),
        }
    fixtures["bent.json"] = {
        "description": "A classic arrow bent with its handle (bend 0.2): thin (minimum head), thick, diagonal, upward, short (head clamp), and a preview scale.",
        "cases": arrow_variety(bend=0.2),
    }
    fixtures["options.json"] = {
        "description": "Tail caps, head corners, a right bend, a full bend, a wide tail, a small head that clamps the shaft, and a zero-length arrow.",
        "cases": [
            arrow_case((100, 100), (400, 100), 8, start_cap="butt"),
            arrow_case((100, 100), (400, 100), 8, start_cap="square"),
            arrow_case((100, 100), (400, 100), 8, join="miter"),
            arrow_case((100, 100), (400, 100), 8, join="bevel"),
            arrow_case((100, 100), (400, 220), 6, bend=-0.3),
            arrow_case((100, 100), (400, 100), 6, bend=1),
            arrow_case((100, 100), (400, 100), 6, startWidthScale=2, endWidthScale=0.5),
            arrow_case((100, 100), (400, 100), 20, endWidthScale=2, headScale=0.5),
            arrow_case((120, 80), (120, 80), 6),
        ],
    }
    fixtures["handle.json"] = {
        "description": "The bend a dragged handle sets: on the curve, off to the side (projected), past the clamp, and on a zero-length arrow.",
        "cases": [
            {"start": point(100, 100), "end": point(400, 100), "handle": point(250, 40), "expected": arrow_bend(point(100, 100), point(400, 100), point(250, 40))},
            {"start": point(100, 100), "end": point(400, 100), "handle": point(310, 130), "expected": arrow_bend(point(100, 100), point(400, 100), point(310, 130))},
            {"start": point(50, 300), "end": point(350, 60), "handle": point(300, 300), "expected": arrow_bend(point(50, 300), point(350, 60), point(300, 300))},
            {"start": point(100, 100), "end": point(110, 100), "handle": point(105, 400), "expected": arrow_bend(point(100, 100), point(110, 100), point(105, 400))},
            {"start": point(120, 80), "end": point(120, 80), "handle": point(130, 90), "expected": arrow_bend(point(120, 80), point(120, 80), point(130, 90))},
        ],
    }
    return fixtures


def callout_attachment(bounds, tip, radius, width):
    x, y, w, h = bounds["x"], bounds["y"], bounds["width"], bounds["height"]
    right, bottom = x + w, y + h
    if w <= 0 or h <= 0 or width <= 0 or (x <= tip["x"] <= right and y <= tip["y"] <= bottom):
        return None
    radius = clamp(radius, 0, min(w, h) / 2)
    dx = max(x - tip["x"], tip["x"] - right, 0)
    dy = max(y - tip["y"], tip["y"] - bottom, 0)
    if dy >= dx:
        half = min(width / 2, max(0, w / 2 - radius))
        if half <= 0:
            return None
        along = clamp(tip["x"], x + radius + half, right - radius - half)
        if tip["y"] < y:
            return {"edge": "top", "first": point(along - half, y), "second": point(along + half, y)}
        return {"edge": "bottom", "first": point(along + half, bottom), "second": point(along - half, bottom)}
    half = min(width / 2, max(0, h / 2 - radius))
    if half <= 0:
        return None
    along = clamp(tip["y"], y + radius + half, bottom - radius - half)
    if tip["x"] > right:
        return {"edge": "right", "first": point(right, along - half), "second": point(right, along + half)}
    return {"edge": "left", "first": point(x, along + half), "second": point(x, along - half)}


def generate_callouts():
    cases = []
    for name, bounds, tip, radius, width in [
        ("top", (100, 100, 120, 80), (150, 40), 10, 30),
        ("right", (100, 100, 120, 80), (260, 145), 10, 30),
        ("bottom", (100, 100, 120, 80), (150, 240), 10, 30),
        ("left", (100, 100, 120, 80), (40, 145), 10, 30),
        ("diagonal tie chooses vertical", (100, 100, 120, 80), (80, 80), 10, 30),
        ("base clamped away from corner", (100, 100, 120, 80), (100, 40), 15, 30),
        ("width clamped to straight edge", (100, 100, 120, 80), (150, 40), 25, 300),
        ("radius clamped to half height", (100, 100, 120, 80), (150, 40), 300, 30),
        ("no straight edge", (100, 100, 80, 80), (140, 40), 80, 20),
        ("tip inside", (100, 100, 120, 80), (150, 140), 10, 30),
        ("tip on boundary", (100, 100, 120, 80), (150, 100), 10, 30),
        ("zero pointer width", (100, 100, 120, 80), (150, 40), 10, 0),
        ("empty body", (100, 100, 0, 80), (150, 40), 10, 30),
    ]:
        rect = dict(zip(("x", "y", "width", "height"), bounds))
        target = point(*tip)
        cases.append({
            "description": name,
            "body": rect,
            "tip": target,
            "cornerRadius": radius,
            "pointerWidth": width,
            "expected": callout_attachment(rect, target, radius, width),
        })
    return {"description": "Callout attachment in source-image pixels; base points follow the clockwise body outline.", "cases": cases}


# Thought-bubble cloud. Puffs of uneven size are circular arcs between valley points spaced
# along a superellipse set inside the body, so every puff stays within the body rectangle and
# a centered rectangle of CLOUD_TEXT_FACTOR times the body stays inside the valleys.
CLOUD_DEPTH = 0.2
CLOUD_EXPONENT = 3
CLOUD_SAMPLES = 720
CLOUD_CHORD = 0.62
CLOUD_BULGE = 0.4
CLOUD_MIN_PUFFS = 10
CLOUD_MAX_PUFFS = 18
CLOUD_PHASE = 0.35
CLOUD_TEXT_FACTOR = 0.56
CLOUD_WEIGHTS = [1.22, 0.82, 1.06, 0.88, 1.26, 0.76, 1.00, 0.84, 1.16, 0.94, 0.80, 1.20, 0.90, 1.10, 0.78, 1.02]


def thought_cloud(bounds):
    """Clockwise (y-down) arcs as center, radius, start angle and positive sweep in radians."""
    w, h = bounds["width"], bounds["height"]
    if w <= 0 or h <= 0:
        return []
    rx, ry = w / 2, h / 2
    cx, cy = bounds["x"] + rx, bounds["y"] + ry
    m = min(rx, ry)
    depth = CLOUD_DEPTH * m
    ax, ay = rx - depth, ry - depth

    def sample(i):
        t = 2 * math.pi * (i % CLOUD_SAMPLES) / CLOUD_SAMPLES
        c, s = math.cos(t), math.sin(t)
        return (cx + ax * math.copysign(abs(c) ** (2 / CLOUD_EXPONENT), c),
                cy + ay * math.copysign(abs(s) ** (2 / CLOUD_EXPONENT), s))

    points = [sample(i) for i in range(CLOUD_SAMPLES + 1)]
    lengths = [0.0]
    for i in range(CLOUD_SAMPLES):
        lengths.append(lengths[-1] + math.hypot(points[i + 1][0] - points[i][0], points[i + 1][1] - points[i][1]))
    perimeter = lengths[-1]
    count = int(clamp(math.floor(perimeter / (CLOUD_CHORD * m) + 0.5), CLOUD_MIN_PUFFS, CLOUD_MAX_PUFFS))
    weights = [CLOUD_WEIGHTS[i % len(CLOUD_WEIGHTS)] for i in range(count)]
    total = sum(weights)

    def along(distance):
        distance = math.fmod(distance, perimeter)
        i = 0
        while i < CLOUD_SAMPLES - 1 and lengths[i + 1] <= distance:
            i += 1
        f = (distance - lengths[i]) / (lengths[i + 1] - lengths[i])
        return (points[i][0] + (points[i + 1][0] - points[i][0]) * f,
                points[i][1] + (points[i + 1][1] - points[i][1]) * f)

    valleys = []
    distance = CLOUD_PHASE * weights[0] / total * perimeter
    for weight in weights:
        valleys.append(along(distance))
        distance += weight / total * perimeter

    arcs = []
    for i in range(count):
        a, b = valleys[i], valleys[(i + 1) % count]
        chord = math.hypot(b[0] - a[0], b[1] - a[1])
        sagitta = min(depth, CLOUD_BULGE * chord)
        radius = (chord * chord / 4 + sagitta * sagitta) / (2 * sagitta)
        mx, my = (a[0] + b[0]) / 2, (a[1] + b[1]) / 2
        nx, ny = (b[1] - a[1]) / chord, -(b[0] - a[0]) / chord
        if nx * (mx - cx) + ny * (my - cy) < 0:
            nx, ny = -nx, -ny
        ox, oy = mx - nx * (radius - sagitta), my - ny * (radius - sagitta)
        arcs.append({
            "center": point(ox, oy),
            "radius": radius,
            "start": math.atan2(a[1] - oy, a[0] - ox),
            "sweep": 2 * math.asin(min(1, chord / (2 * radius))),
            "end": point(b[0], b[1]),
        })
    return arcs


def generate_clouds():
    cases = []
    for name, bounds in [
        ("landscape", (10, 20, 300, 180)),
        ("square", (0, 0, 240, 240)),
        ("wide single line", (40, 12, 600, 110)),
        ("tall", (5, 5, 160, 300)),
        ("small", (100, 100, 60, 40)),
        ("empty", (0, 0, 0, 40)),
    ]:
        rect = dict(zip(("x", "y", "width", "height"), bounds))
        cases.append({"description": name, "body": rect, "arcs": thought_cloud(rect)})
    return {
        "description": "Thought-bubble cloud in source-image pixels: clockwise circular arcs (y-down) that start at the previous arc's end. Angles are radians.",
        "textFactor": CLOUD_TEXT_FACTOR,
        "cases": cases,
    }


def generate_magnify():
    cases = []
    for radius, zoom, glass in [(0, 2, True), (0.76, 3.1, True), (0.88, 2, True),
                                (0.98, 5, True), (1, 1, True), (1, 2, False)]:
        bend = clamp((radius - 0.76) / 0.24, 0, 1) ** 2 if glass else 0
        cases.append({
            "radius": radius, "zoom": zoom, "glassOptics": glass,
            "scale": (1 - 0.095 * bend) / zoom, "fringe": 0.009 * bend / zoom,
        })
    return {"description": "Source sampling scales at fractions of the Magnify lens radius.", "cases": cases}


# Shapes. Every shape is laid out in a unit box (y-down) and stretched to its bounds, so the
# platforms only need to share the unit outlines and the parameter clamps.
SHAPE_KINDS = ["rectangle", "ellipse", "star", "triangle", "diamond", "polygon", "heart", "checkmark", "xmark"]
OPEN_SHAPE_KINDS = {"checkmark", "xmark"}
STAR_POINTS_RANGE = (4, 12)
STAR_POINTS_DEFAULT = 5
STAR_INNER_RATIO_RANGE = (0.2, 0.9)
STAR_INNER_RATIO_DEFAULT = 0.45
POLYGON_SIDES_RANGE = (5, 12)
POLYGON_SIDES_DEFAULT = 6
HEART_START = (0.5, 0.22)
HEART_CURVES = [
    ((0.38, 0.02), (0.0, 0.04), (0.0, 0.36)),
    ((0.0, 0.62), (0.3, 0.8), (0.5, 1.0)),
    ((0.7, 0.8), (1.0, 0.62), (1.0, 0.36)),
    ((1.0, 0.04), (0.62, 0.02), (0.5, 0.22)),
]
CHECKMARK_POINTS = [(0.0, 0.55), (0.36, 0.9), (1.0, 0.1)]


def round_half_away(value):
    return int(math.floor(abs(value) + 0.5)) * (1 if value >= 0 else -1)


def star_points(value):
    if value is None or not math.isfinite(value):
        return STAR_POINTS_DEFAULT
    return int(clamp(round_half_away(value), *STAR_POINTS_RANGE))


def star_inner_ratio(value):
    if value is None or not math.isfinite(value):
        return STAR_INNER_RATIO_DEFAULT
    return clamp(value, *STAR_INNER_RATIO_RANGE)


def polygon_sides(value):
    if value is None or not math.isfinite(value):
        return POLYGON_SIDES_DEFAULT
    return int(clamp(round_half_away(value), *POLYGON_SIDES_RANGE))


def unit_to_bounds(bounds, u, v):
    return point(bounds["x"] + u * bounds["width"], bounds["y"] + v * bounds["height"])


def radial(count, radius_at):
    """Vertices around the unit box center, starting straight up and turning clockwise (y-down)."""
    pts = []
    for k in range(count):
        angle = -math.pi / 2 + 2 * math.pi * k / count
        r = radius_at(k)
        pts.append((0.5 + r * math.cos(angle), 0.5 + r * math.sin(angle)))
    return pts


def unit_shape(kind, params):
    if kind == "triangle":
        return [[(0.5, 0.0), (1.0, 1.0), (0.0, 1.0)]]
    if kind == "diamond":
        return [[(0.5, 0.0), (1.0, 0.5), (0.5, 1.0), (0.0, 0.5)]]
    if kind == "polygon":
        return [radial(polygon_sides(params.get("polygonSides")), lambda k: 0.5)]
    if kind == "star":
        n = star_points(params.get("starPoints"))
        ratio = star_inner_ratio(params.get("starInnerRatio"))
        return [radial(2 * n, lambda k: 0.5 if k % 2 == 0 else 0.5 * ratio)]
    if kind == "checkmark":
        return [CHECKMARK_POINTS]
    if kind == "xmark":
        return [[(0.0, 0.0), (1.0, 1.0)], [(1.0, 0.0), (0.0, 1.0)]]
    raise ValueError(f"no unit outline for {kind!r}")


def shape_geometry(kind, bounds, params):
    if kind not in SHAPE_KINDS:
        raise ValueError(f"unknown shape {kind!r}")
    if kind == "rectangle":
        limit = min(bounds["width"], bounds["height"]) / 2
        radius = params.get("cornerRadius") or 0
        radius = clamp(radius if math.isfinite(radius) else 0, 0, max(0, limit))
        return {"closed": True, "fillable": True, "rect": bounds, "cornerRadius": radius}
    if kind == "ellipse":
        return {"closed": True, "fillable": True, "rect": bounds}
    if kind == "heart":
        return {
            "closed": True,
            "fillable": True,
            "start": unit_to_bounds(bounds, *HEART_START),
            "curves": [
                {
                    "control1": unit_to_bounds(bounds, *c1),
                    "control2": unit_to_bounds(bounds, *c2),
                    "end": unit_to_bounds(bounds, *end),
                }
                for c1, c2, end in HEART_CURVES
            ],
        }
    closed = kind not in OPEN_SHAPE_KINDS
    return {
        "closed": closed,
        "fillable": closed,
        "subpaths": [[unit_to_bounds(bounds, u, v) for u, v in sub] for sub in unit_shape(kind, params)],
    }


def generate_shapes():
    box = rect(40, 30, 200, 120)
    tall = rect(10, 10, 40, 160)
    cases = []

    def add_case(kind, bounds, **params):
        case = {"kind": kind, "bounds": bounds}
        case.update(params)
        resolved = {}
        if kind == "star":
            resolved = {"starPoints": star_points(params.get("starPoints")),
                        "starInnerRatio": star_inner_ratio(params.get("starInnerRatio"))}
        elif kind == "polygon":
            resolved = {"polygonSides": polygon_sides(params.get("polygonSides"))}
        case["expected"] = dict(resolved, **shape_geometry(kind, bounds, params))
        cases.append(case)

    for kind in SHAPE_KINDS:
        add_case(kind, box)
    add_case("rectangle", box, cornerRadius=24)
    add_case("rectangle", tall, cornerRadius=500)
    add_case("star", tall, starPoints=8, starInnerRatio=0.6)
    add_case("star", box, starPoints=20, starInnerRatio=0.05)
    add_case("star", box, starPoints=4.5, starInnerRatio=1.5)
    add_case("star", box, starPoints=2)
    add_case("polygon", box, polygonSides=5)
    add_case("polygon", tall, polygonSides=12)
    add_case("polygon", box, polygonSides=3)
    add_case("polygon", box, polygonSides=30)
    add_case("triangle", tall)
    add_case("heart", tall)
    add_case("checkmark", tall)
    return {
        "description": "Shape outlines in source-image pixels (y-down). Closed subpaths are filled and stroked as polygons; open ones (checkmark, xmark) are stroked only with the annotation's cap and join. Hearts are one closed cubic Bezier path from start. Rectangles round their corners by cornerRadius, clamped to half the shorter side; ellipses fill their rect.",
        "ranges": {
            "starPoints": {"min": STAR_POINTS_RANGE[0], "max": STAR_POINTS_RANGE[1], "default": STAR_POINTS_DEFAULT},
            "starInnerRatio": {"min": STAR_INNER_RATIO_RANGE[0], "max": STAR_INNER_RATIO_RANGE[1], "default": STAR_INNER_RATIO_DEFAULT},
            "polygonSides": {"min": POLYGON_SIDES_RANGE[0], "max": POLYGON_SIDES_RANGE[1], "default": POLYGON_SIDES_DEFAULT},
        },
        "cases": cases,
    }


def generated_files():
    files = {Path("magnify") / "lens.json": generate_magnify()}
    files[Path("shapes") / "shapes.json"] = generate_shapes()
    for filename, fixture in generate_arrows().items():
        files[Path("arrow") / filename] = fixture
    for filename, fixture in generate_pens().items():
        files[Path("pen") / filename] = fixture
    for filename, fixture in generate_lines().items():
        files[Path("line") / filename] = fixture
    for filename, fixture in generate_alignments().items():
        files[Path("alignment") / filename] = fixture
    files[Path("callout") / "attachment.json"] = generate_callouts()
    files[Path("callout") / "cloud.json"] = generate_clouds()
    files[Path("pointer") / "pointer.json"] = {
        "description": "Pointer silhouettes and hotspots in unit-square, top-left image coordinates.",
        "cases": [
            {"style": "arrow", "hotspot": point(0.08, 0.04), "outline": [
                point(0.08, 0.04), point(0.08, 0.84), point(0.29, 0.64), point(0.45, 0.96),
                point(0.59, 0.89), point(0.42, 0.58), point(0.72, 0.58),
            ]},
            {"style": "hand", "hotspot": point(0.36, 0.04), "outline": [
                point(0.36, 0.04), point(0.46, 0.04), point(0.46, 0.40), point(0.55, 0.36),
                point(0.63, 0.40), point(0.70, 0.38), point(0.81, 0.45), point(0.81, 0.72),
                point(0.70, 0.96), point(0.35, 0.96), point(0.25, 0.74), point(0.12, 0.62),
                point(0.13, 0.52), point(0.20, 0.48), point(0.36, 0.61),
            ]},
            {"style": "text", "hotspot": point(0.5, 0.5), "outline": [
                point(0.24, 0.04), point(0.76, 0.04), point(0.76, 0.16), point(0.58, 0.16),
                point(0.58, 0.84), point(0.76, 0.84), point(0.76, 0.96), point(0.24, 0.96),
                point(0.24, 0.84), point(0.42, 0.84), point(0.42, 0.16), point(0.24, 0.16),
            ]},
        ],
    }
    return files


def json_text(value):
    return json.dumps(value, indent=2, ensure_ascii=False) + "\n"


def write_json(path, value):
    path.parent.mkdir(parents=True, exist_ok=True)
    with path.open("w", encoding="utf-8", newline="\n") as output:
        output.write(json_text(value))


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
