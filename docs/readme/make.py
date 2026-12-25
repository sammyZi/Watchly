"""Draws the README's pictures (this folder's .webp files) in the website's own style: GitHub drops all
styling from a README, so its rounded headings, buttons and cards have to be images.

    python docs/readme/make.py [names]     (Windows, with Edge; needs Pillow. All of them take about a minute)

The look, the icons and the banner's phones come from landing-site/, so change them there and run this again.
A card's words are also its alt text in README.md: change both together.
The m- pictures are the same cards for phones, where README.md shows two in a row.
"""
import pathlib, re, subprocess, sys, tempfile
from concurrent.futures import ThreadPoolExecutor
from PIL import Image

here = pathlib.Path(__file__).resolve().parent
site = here.parents[1] / "landing-site"
EDGE = r"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe"

index = (site / "index.html").read_text("utf-8")
symbols = re.search(r'<svg width="0".*?</defs></svg>', index, re.S)[0]
fan = re.search(r'<div class="fan".*?(?=\n  </div>\n  <div class="shown">)', index.replace("\r", ""), re.S)[0]
own = {  # Icons the website has no need of.
    "user": '<circle cx="12" cy="8" r="4"/><path d="M4 21c0-4 3.500-6 8-6s8 2 8 6"/>',
    "sync": '<path d="M4 8h15l-4-4M20 16H5l4 4"/>',
    "star": '<path d="m12 3 2.800 5.900 6.200.900-4.500 4.500 1.100 6.400L12 17.600 6.400 20.700l1.100-6.400L3 9.800l6.200-.900z"/>',
    "bolt": '<path d="M13 2 4 14h7l-1 8 9-12h-7z"/>',
    "drop": '<path d="M12 3s7 7 7 11.500a7 7 0 0 1-14 0C5 10 12 3 12 3z"/>',
    "smile": '<circle cx="12" cy="12" r="9"/><path d="M8 14c1 1.500 2.500 2 4 2s3-.500 4-2M9 9.500v.010M15 9.500v.010"/>',
}
icon = lambda n: f'<svg class="i" viewBox="0 0 24 24">{own.get(n) or f"""<use href="#i-{n}"/>"""}</svg>'
logos = {name: svg for svg, name in re.findall(r'(<svg class="os"[^>]*><use href="#o-(\w+)"/></svg>)', index)}

pieces = {"banner": f"""<div class="hero"><div class="copy"><h1>One player for your phone, TV and PC</h1><p>Bring your
own sources, and your Stremio or Nuvio account comes along.</p></div>{fan}</div>"""}
for name, text in {
    "features": "Features", "install": "Install", "first-launch": "First launch", "party": "Watch party",
    "apps": "The apps", "built-on": "Built on", "disclaimer": "Disclaimer",
}.items():
    pieces["h-" + name] = f'<div class="head">{text}</div>'
    pieces["n-" + name] = f'<div class="nav">{text}</div>'
pieces["b-download"] = f'<div class="btn">{icon("down")}Download</div>'
pieces["b-install"] = '<div class="btn quiet">How to install</div>'
pieces["b-tech"] = '<div class="btn quiet">How it’s built</div>'
pieces["b-obtainium-phone"] = f'<div class="btn quiet">{icon("ph")}Add the phone app</div>'
pieces["b-obtainium-tv"] = f'<div class="btn quiet">{icon("tv")}Add the Android TV app</div>'

for name, i, title, text in [
    ("addons", "plus", "Any Stremio addon", "Catalogues, titles, streams and subtitles from the addons you add. Tap Install on an addon’s site and pick Watchly."),
    ("account", "user", "Your Stremio or Nuvio account", "Your library, Continue Watching, watched marks and addons follow you, both ways."),
    ("plays", "play", "Plays what you bring", "Debrid links, your own media server, any link you paste. 4K and HDR, on Media3, VLC or the TV’s own player."),
    ("detail", "film", "Every detail", "Ratings, cast, trailers and awards on every title, and Resume right where you stopped."),
    ("series", "tv", "Binge-ready series", "Seasons and episodes, what you’ve watched marked, and Skip intro."),
    ("yours", "set", "Made yours", "Profiles with PINs, Kids profiles, light and dark themes, subtitles in your language."),
    ("picked", "heart", "Picked for you", "Suggestions from what you actually played, each saying why, and never what you’ve already seen."),
    ("top", "star", "Top on IMDb", "Ranked charts in your genres, IMDb ratings on every poster, and filters from 7+ to 9+."),
    ("orders", "list", "Watch orders", "Franchises film by film, in release or story order, with what’s up next."),
    ("together", "people", "Watch party", "Watch together anywhere, kept in step. Share an 8-character code: no account, end-to-end encrypted."),
    ("chat", "chat", "Chat and reactions", "Talk and react over the film, see who’s still loading, and ask the host to pause."),
    ("copy", "tick", "Your own copy", "Join with the host’s source, or pick your own release of the same film. It stays in step either way."),
    ("resume", "bolt", "Instant resume", "A film you stopped part-way opens in about a second, even after closing the app."),
    ("change", "sync", "Change stream", "Switch to another release mid-film, picked by quality, and carry on from the same second."),
    ("looks", "drop", "Looks the part", "A floating glass dock, a theme change that spreads from your touch, and opening titles on a film reel."),
    ("bell", "bell", "Notifications", "New episodes, finished downloads, updates and your AniList notifications in one place."),
    ("anilist", "smile", "AniList for anime", "What you finish is marked there, and what you watch there comes back, with scores and air dates."),
    ("smooth", "warn", "Plays smooth, or says so", "A release this device can’t decode in hardware is marked Choppy here before you pick it."),
]:
    pieces["f-" + name] = f'<div class="card">{icon(i)}<h3>{title}</h3><p>{text}</p></div>'
    pieces["m-f-" + name] = pieces["f-" + name].replace('"card"', '"card sm"')

for name, i, title, text, beta in [
    ("phone", "ph", "Android phone", "64-bit, most phones", 0),
    ("androidtv", "tv", "Android TV", "And Google TV", 0),
    ("lg", "tv", "LG TV", "2020 or newer", 1),
    ("samsung", "tv", "Samsung TV", "2020 or newer", 1),
    ("windows", "pc", "Windows", "10 or 11, 64-bit", 0),
    ("mac", "pc", "Mac", "M1 or newer", 1),
    ("intel-mac", "pc", "Intel Mac", "From before M1", 1),
    ("linux", "pc", "Linux", "64-bit AppImage", 1),
    ("any-phone", "ph", "Any Android phone", "Universal APK", 0),
    ("old-phone", "ph", "Older phone", "32-bit APK", 0),
    ("any-tv", "tv", "Any Android TV", "Universal APK", 0),
    ("tv-box", "tv", "64-bit TV box", "Such as NVIDIA Shield", 0),
]:
    tag = '<em class="beta">Beta</em>' if beta else ""
    logo = logos[{"mac": "apple", "intel-mac": "apple"}.get(name, name if name in logos else "android")]
    pieces["d-" + name] = f'<div class="dev"><div>{icon(i)}{logo}{tag}<s></s>{icon("down")}</div><h3>{title}</h3><p>{text}</p></div>'
    pieces["m-d-" + name] = f'<div class="dev sm"><div>{icon(i)}{logo}<s></s>{icon("down")}</div><h3>{title}{tag}</h3><p>{text}</p></div>'

page = f"""<!DOCTYPE html><meta charset="utf-8"><link rel="stylesheet" href="style.css"><style>
*,*::before,*::after{{animation:none!important;transition:none!important}}
html,body{{background:none;overflow:hidden}}
section{{display:none;padding:10px}} section:target{{display:block}}
section>div{{width:max-content}}
.hero{{width:1200px!important;height:460px;border-radius:40px;background:var(--bg);display:grid;grid-template-columns:480px 1fr;align-items:center;gap:40px;padding-left:64px;overflow:hidden}}
.hero h1{{font-size:54px}} .hero p{{font-size:20px;margin-top:20px}}
.fan{{--w:186px!important;gap:16px!important}}
.head{{padding:11px 24px;border-radius:99px;background:var(--red);font-weight:800;font-size:24px;line-height:1.3;letter-spacing:-.02em;word-spacing:.12em}}
.nav{{padding:7px 15px;border-radius:99px;background:var(--surface2);font-size:14px;font-weight:500;line-height:1.5}}
.btn.quiet{{background:var(--surface2)}}
.card{{width:268px!important;height:212px;padding:22px;border-radius:24px;background:var(--surface)}}
.card .i{{color:#fff;background:var(--red);border-radius:50%;width:38px;height:38px;padding:9px;margin-bottom:14px}}
.card p{{font-size:13.500px;line-height:1.5;margin-top:5px}} .card h3{{font-size:15.500px;white-space:nowrap;letter-spacing:-.01em}}
.dev{{width:200px!important;padding:18px 16px;border-radius:24px;background:var(--surface)}}
.dev>div{{display:flex;align-items:center;gap:7px;margin-bottom:26px}} .dev s{{flex:1}}
.dev .i{{width:30px;height:30px;stroke-width:1.500}} .dev .i:last-child{{width:19px;height:19px;stroke-width:2}}
.dev h3{{font-weight:800;font-size:17px;letter-spacing:-.02em;word-spacing:.12em;white-space:nowrap}} .dev p{{font-size:13px}}
.beta{{padding:2px 9px;border-radius:99px;background:#ffd21f;color:#0a0a0a;font:600 12px/1.4 Poppins}}
.os{{width:calc(var(--w)*.75px);flex:none;fill:currentColor}}
.sm{{width:144px!important;padding:14px 13px;border-radius:18px;zoom:1.5}}  /* A phone's: two in a row, shown up to 1.8 times this size. */
.card.sm{{height:206px}} .sm.card .i{{width:30px;height:30px;padding:7px;margin-bottom:9px}}
.sm.card h3{{font-size:13px;line-height:1.3;white-space:normal}} .sm.card p{{font-size:11px;line-height:1.4;margin-top:4px}}
.sm.dev>div{{gap:7px;margin-bottom:14px}} .sm.dev .i{{width:26px;height:26px}} .sm.dev .i:last-child{{width:15px;height:15px}}
.sm.dev h3{{display:flex;align-items:center;justify-content:space-between;font-size:12.500px}} .sm.dev p{{font-size:10.500px}} .sm .beta{{padding:1px 6px;font-size:9.500px;letter-spacing:0;word-spacing:0}}
</style>{symbols}{"".join(f'<section id="{k}">{v}</section>' for k, v in pieces.items())}"""


def draw(name, profile):
    shot = pathlib.Path(profile) / f"{name}.png"
    subprocess.run([EDGE, "--headless", "--disable-gpu", "--hide-scrollbars", "--default-background-color=00000000",
                    "--force-device-scale-factor=2", "--window-size=1240,520", f"--user-data-dir={profile}/{name}",
                    f"--screenshot={shot}", temp.as_uri() + "#" + name], check=True, capture_output=True)
    image = Image.open(shot).convert("RGBA")
    image = image.crop(image.getbbox())
    image.save(here / f"{name}.webp", quality=88, method=6)
    return f"{name} {image.width // 2}x{image.height // 2}"


temp = site / "_readme.html"  # Beside style.css, so its fonts and pictures load.
temp.write_text(page, "utf-8")
try:
    with tempfile.TemporaryDirectory(ignore_cleanup_errors=True) as profile, ThreadPoolExecutor(6) as pool:
        print(*pool.map(lambda n: draw(n, profile), sys.argv[1:] or pieces), sep="\n")
finally:
    temp.unlink()
