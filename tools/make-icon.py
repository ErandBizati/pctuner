"""Draws the program's icon: a fan, a processor and a board, pulled apart along a centre line on a sheet of paper.

Run it with Python and Pillow to make src/PcTuner.App/PcTuner.ico again. Every size is drawn for itself: the small
ones have fewer parts and thicker lines, since a large picture made small would only be a smudge.
"""
import math, pathlib, sys
from PIL import Image, ImageDraw

PAPER, EDGE, GRID = "#F9F8F4", "#CFCBBF", "#E4E1D7"
INK, COAL, SLATE, SIDE = "#1B1A18", "#2E2D2A", "#45433D", "#191917"
BONE, METAL, SHADE, GOLD = "#FFFFFF", "#CFCBC0", "#9B978C", "#D9AE5F"
RED, RED_LIT, RED_DARK = "#D93200", "#FF5A26", "#A32600"
OVER = 8


def draw(size):
    n = size * OVER
    image = Image.new("RGBA", (n, n))
    d = ImageDraw.Draw(image)
    u = n / 100  # everything below is in hundredths of the icon
    tiny, small = size <= 20, size <= 40

    def line(points, colour, width):
        points = [(x * u, y * u) for x, y in points]
        d.line(points, fill=colour, width=max(1, round(width * u)), joint="curve")
        r = width * u / 2
        for x, y in points:
            d.ellipse((x - r, y - r, x + r, y + r), fill=colour)

    def poly(points, fill, ink=None, width=0):
        d.polygon([(x * u, y * u) for x, y in points], fill=fill)
        if ink:
            line(points + [points[0]], ink, width)

    cx = 50

    def at(a, b, y):
        """A place on a level sheet: a to the right and front, b to the left and front, each -1 to 1 at 34 wide."""
        return cx + (a - b) * 17 * 1.02, y + (a + b) * 7.3

    def slab(half, y, thick, top, left, right, width):
        back, east, front, west = (at(-half, -half, y), at(half, -half, y), at(half, half, y), at(-half, half, y))
        down = lambda p: (p[0], p[1] + thick)
        poly([west, front, down(front), down(west)], left, INK, width)
        poly([front, east, down(east), down(front)], right, INK, width)
        poly([back, east, front, west], top, INK, width)

    edge = 3 if tiny else 2
    d.rounded_rectangle((u * 2, u * 2, n - u * 2, n - u * 2), radius=u * 21, fill=PAPER, outline=EDGE, width=round(edge * u))
    if not small:
        mask = Image.new("L", (n, n))
        ImageDraw.Draw(mask).rounded_rectangle((u * 4, u * 4, n - u * 4, n - u * 4), radius=u * 19, fill=255)
        grid = Image.new("RGBA", (n, n))
        g = ImageDraw.Draw(grid)
        for i in range(1, 8):
            g.line((i * 12.5 * u, 0, i * 12.5 * u, n), fill=GRID, width=max(1, round(0.5 * u)))
            g.line((0, i * 12.5 * u, n, i * 12.5 * u), fill=GRID, width=max(1, round(0.5 * u)))
        image.paste(grid, (0, 0), Image.composite(grid.getchannel("A"), Image.new("L", (n, n)), mask))

    if tiny:
        # Two parts and the line between them: what the mark in the title bar says too.
        slab(1.12, 66, 8, COAL, SIDE, INK, 3)
        line([(cx, 46), (cx, 62)], RED, 7)
        slab(1.12, 29, 9, RED, RED_DARK, RED_DARK, 4)
        return image.resize((size, size), Image.LANCZOS)

    ink = 2.8 if small else 1.7
    # The board, with the gold of its socket.
    slab(1.14, 72.5, 4.5, COAL, SIDE, INK, ink)
    if not small:
        for i in range(5):
            for j in range(5):
                x, y = at(-0.44 + i * 0.22, -0.44 + j * 0.22, 72.5)
                d.ellipse(((x - 1.1) * u, (y - 0.65) * u, (x + 1.1) * u, (y + 0.65) * u), fill=GOLD)
        for i in range(4):
            a, b = at(0.72 + 0.1 * (i % 2), -0.8 + i * 0.36, 72.5), at(0.95, -0.8 + i * 0.36, 72.5)
            line([a, b], SHADE, 1.1)
    # The processor over it.
    if small:
        line([(cx, 42), (cx, 72)], RED, 4)
    slab(0.6, 53, 4.5, METAL, SHADE, "#B9B5A8", ink)
    if not small:
        slab(0.42, 50.8, 2.2, BONE, METAL, SHADE, 1.2)
    # The fan on top: a red case, dark where one looks into it, white blades.
    slab(1.0, 22.5, 7.5, RED, RED_DARK, "#BF2C00", ink)

    def oval(r, y=22.5):
        return [at(r * math.cos(t * math.tau / 60), r * math.sin(t * math.tau / 60), y) for t in range(60)]

    poly(oval(0.86), INK)
    blades = 5 if small else 7
    for i in range(blades):
        a = i * math.tau / blades
        wide = math.tau / blades * (0.6 if small else 0.66)
        # Swept: the tip stands behind the root.
        points = [at(r * math.cos(a + lean), r * math.sin(a + lean), 22.5) for r, lean in
                  [(0.24, 0), (0.5, 0.16), (0.78, 0.42)] + [(0.78, 0.42 + wide * s / 4) for s in range(1, 5)] + [(0.5, 0.16 + wide), (0.24, wide)]]
        poly(points, BONE if i % 2 or small else "#E9E6DD")
    poly(oval(0.27), RED_LIT, INK, ink * 0.6)
    if not small:
        # The centre line everything came apart along: long and short by turns, as on a drawing.
        for a, b in [(46.5, 47.6), (49, 52), (69, 72.5)]:
            line([(cx, a), (cx, b)], RED, 1.2)
    return image.resize((size, size), Image.LANCZOS)


if __name__ == "__main__":
    target = pathlib.Path(sys.argv[1]) if len(sys.argv) > 1 else pathlib.Path(__file__).parent.parent / "src/PcTuner.App/PcTuner.ico"
    sizes = [256, 128, 96, 64, 48, 40, 32, 24, 20, 16]
    pictures = [draw(s) for s in sizes]
    pictures[0].save(target, format="ICO", sizes=[(s, s) for s in sizes], append_images=pictures[1:])
    if len(sys.argv) > 2:
        sheet = Image.new("RGB", (1300, 560), "#F3F3F3")
        ImageDraw.Draw(sheet).rectangle((0, 280, 1300, 560), fill="#1C1C1C")
        for row in (0, 280):
            x = 10
            for p in pictures:
                sheet.paste(p, (x, row + 12), p)
                x += p.width + 12
            x = 700
            for p in pictures[6:]:
                big = p.resize((p.width * 4, p.height * 4), Image.NEAREST)
                sheet.paste(big, (x, row + 140), big)
                x += big.width + 12
        sheet.save(sys.argv[2])
