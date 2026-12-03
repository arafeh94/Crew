"""Makes Jira Chat's wallpaper: a seamless tile of thin line icons scattered like WhatsApp's doodles.

Icons come from Lucide (ISC licence, https://lucide.dev). Get them with `npm pack lucide-static` and unpack it, then:
    python build/chat-wallpaper.py <path-to-unpacked-package> src/Crew.App/WidgetGallery/jira-chat

Writes bg-dark.svg (white lines) and bg-light.svg (black lines), both faint, for any page colour of that theme.
The layout is blue noise on a torus: icons keep an even distance from each other, also across the edges, and an
icon that crosses an edge is drawn again on the opposite side, so the tile repeats without a seam.
"""
import math
import random
import re
import sys
from pathlib import Path

TILE = 720          # tile size in CSS pixels
# Packed like WhatsApp's: big icons first, then medium ones in the gaps, then tiny shapes filling what is left.
# Each layer: (icon size range in px, how many tries before the layer is full).
LAYERS = [((44, 60), 1500), ((26, 36), 3000), ((12, 18), 6000)]
GAP = 5             # space kept between the outlines of neighbouring icons, px
TURN = 28           # max rotation either way, degrees
STROKE = 1.5        # line width in px (kept the same at every icon size)
OPACITY = {"dark": ("#ffffff", 0.085), "light": ("#000000", 0.09)}
SEED = 7
FILLERS = "circle sparkle plus x triangle square diamond music-2 dot asterisk".split()

ICONS = """laptop code-xml terminal git-branch git-pull-request git-merge bug list-checks sticky-note kanban
message-circle message-square at-sign hash paperclip rocket lightbulb settings coffee headphones calendar clock search
keyboard cloud database puzzle flag trophy star heart smile braces file-code folder send bell zap cpu server monitor
mouse pencil book-open palette sparkles target users mail music plane globe camera umbrella gamepad-2 pizza sun moon
leaf bike""".split()


def icon_body(path: Path) -> str:
    svg = path.read_text(encoding="utf-8")
    return re.search(r"<svg[^>]*>(.*)</svg>", svg, re.S).group(1).strip()


def scatter(rng: random.Random) -> list[tuple[float, float, float]]:
    """Circle packing on a torus: each icon keeps GAP from its neighbours, also across the tile's edges."""
    placed: list[tuple[float, float, float]] = []   # x, y, size
    def free(x: float, y: float, r: float) -> bool:
        for qx, qy, qs in placed:
            dx = min(abs(x - qx), TILE - abs(x - qx)); dy = min(abs(y - qy), TILE - abs(y - qy))
            if math.hypot(dx, dy) < r + qs * 0.5 + GAP:
                return False
        return True
    for (lo, hi), tries in LAYERS:
        misses = 0
        while misses < tries:
            x, y, size = rng.uniform(0, TILE), rng.uniform(0, TILE), rng.uniform(lo, hi)
            if free(x, y, size * 0.5):
                placed.append((x, y, size)); misses = 0
            else:
                misses += 1
    return placed


def build(icons_dir: Path, out_dir: Path) -> None:
    rng = random.Random(SEED)
    names = ICONS + FILLERS
    defs = "".join(f'<g id="i{n}">{icon_body(icons_dir / (name + ".svg"))}</g>' for n, name in enumerate(names))
    points = scatter(rng)
    # Deal the icons out in shuffled rounds so each appears about equally often and neighbours rarely match;
    # the tiny layer gets simple shapes, which read better than shrunken icons.
    def dealer(ids: list[int]):
        while True:
            batch = ids[:]
            rng.shuffle(batch)
            yield from batch
    icons = dealer(list(range(len(ICONS))))
    fillers = dealer(list(range(len(ICONS), len(names))))
    tiny = LAYERS[-1][0][1]
    uses = []
    for x, y, size in points:
        n = next(fillers) if size <= tiny else next(icons)
        scale = size / 24
        turn = rng.uniform(-TURN, TURN)
        reach = size * 0.75
        for dx in (-TILE, 0, TILE):
            for dy in (-TILE, 0, TILE):
                cx, cy = x + dx, y + dy
                if -reach < cx < TILE + reach and -reach < cy < TILE + reach:
                    uses.append(f'<use href="#i{n}" stroke-width="{STROKE / scale:.2f}" '
                                f'transform="translate({cx:.1f} {cy:.1f}) rotate({turn:.0f}) scale({scale:.3f}) translate(-12 -12)"/>')
    body = "".join(uses)
    for theme, (colour, alpha) in OPACITY.items():
        svg = (f'<svg xmlns="http://www.w3.org/2000/svg" width="{TILE}" height="{TILE}" viewBox="0 0 {TILE} {TILE}">'
               f'<!-- Icons: Lucide (lucide.dev), ISC License, Copyright (c) Lucide Icons and Contributors. Made by build/chat-wallpaper.py -->'
               f'<defs>{defs}</defs>'
               f'<g fill="none" stroke="{colour}" opacity="{alpha}" stroke-linecap="round" stroke-linejoin="round">{body}</g></svg>')
        (out_dir / f"bg-{theme}.svg").write_text(svg, encoding="utf-8")
    print(f"{len(points)} icons, {len(uses)} drawn with edge copies")


if __name__ == "__main__":
    build(Path(sys.argv[1]) / "icons", Path(sys.argv[2]))
