"""Draws the README's download count from GitHub's own numbers, as a pill in the website's style:

    pip install fonttools brotli
    python docs/readme/count.py downloads.svg

.github/workflows/download-count.yml runs it on a schedule, as a README can't run a script itself. The letters are drawn
as shapes from landing-site/fonts, because a picture in a README can't load a font.
"""
import json, os, pathlib, re, sys, urllib.request
from fontTools.pens.svgPathPen import SVGPathPen
from fontTools.ttLib import TTFont

site = pathlib.Path(__file__).resolve().parents[2] / "landing-site"
deleted = int(re.search(r"const deleted = (\d+);", (site / "counts.js").read_text("utf-8"))[1])
ask = urllib.request.Request("https://api.github.com/repos/sammyZi/Watchly/releases?per_page=100")
if token := os.environ.get("GH_TOKEN"):
    ask.add_header("Authorization", f"Bearer {token}")
releases = json.load(urllib.request.urlopen(ask, timeout=30))
total = sum(a["download_count"] for r in releases for a in r["assets"])
assert total > 0, "GitHub gave no downloads"  # Better the last picture than a wrong one.
number = f"{total + deleted:,}+"


def words(text, font, x, colour, size=14):
    font = TTFont(site / "fonts" / font)
    glyphs, names, scale, out = font.getGlyphSet(), font.getBestCmap(), size / font["head"].unitsPerEm, ""
    for letter in text:
        glyph, pen = glyphs[names[ord(letter)]], SVGPathPen(glyphs)
        glyph.draw(pen)
        out += f'<path transform="translate({x:.2f} 22.5) scale({scale:.5f} {-scale:.5f})" d="{pen.getCommands()}"/>'
        x += glyph.width * scale
    return f'<g fill="{colour}">{out}</g>', x


bold, x = words(number, "poppins-semibold.woff2", 38, "#fff")
plain, x = words("downloads", "poppins-medium.woff2", x + 7, "#b3b3b3")
pathlib.Path(sys.argv[1]).write_text(
    f'<svg xmlns="http://www.w3.org/2000/svg" width="{x + 15:.0f}" height="35" role="img" aria-label="{number} downloads">'
    f'<rect width="100%" height="35" rx="17.5" fill="#262626"/>'
    f'<path transform="translate(15 9.5) scale(.6667)" fill="none" stroke="#e50914" stroke-width="2" stroke-linecap="round"'
    f' stroke-linejoin="round" d="M12 4v12M6.500 11l5.500 5.500L17.500 11M5 20.500h14"/>{bold}{plain}</svg>', "utf-8")
print(number)
