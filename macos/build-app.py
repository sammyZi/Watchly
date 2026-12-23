"""Builds macos/out/Beta-Watchly-mac-v<version>-arm64.zip, a signed Watchly.app, on any machine: no Mac needed.

    cargo install apple-codesign      (once: rcodesign, which signs Mac apps anywhere)
    python macos/build-app.py [path to rcodesign]

The app is linux/Watchly published for Apple Silicon, with VideoLAN's own libVLC from NuGet. It is
signed ad hoc: Apple Silicon runs nothing unsigned, but only a paid Apple developer account stops
the "could not verify" message on first open (System Settings > Privacy & Security > Open Anyway).
"""
import pathlib, plistlib, re, shutil, struct, subprocess, sys, zipfile

here = pathlib.Path(__file__).resolve().parent
project = here.parent / "linux" / "Watchly"
rcodesign = sys.argv[1] if len(sys.argv) > 1 else "rcodesign"
version = re.search(r"<Version>(.*?)</Version>", (project / "Watchly.csproj").read_text("utf-8")).group(1)

out = here / "out"
published, app = out / "publish", out / "Watchly.app"
shutil.rmtree(published, ignore_errors=True)
shutil.rmtree(app, ignore_errors=True)
# One file for the managed code: loose .dlls beside the program would each need a signature of their own.
subprocess.run(["dotnet", "publish", str(project), "-c", "Release", "-r", "osx-arm64", "-p:PublishSingleFile=true", "-o", str(published)], check=True)

contents, resources = app / "Contents", app / "Contents" / "Resources"
resources.mkdir(parents=True)
shutil.move(published / "libvlc", resources / "libvlc")
shutil.move(published, contents / "MacOS")
vlc = resources / "libvlc" / "osx-arm64" / "lib" / "vlc"
shutil.rmtree(vlc / "share" / "lua")  # Watchly runs libVLC with --no-lua.
for jar in vlc.rglob("*.jar"):
    jar.unlink()


def icns(ico: bytes) -> bytes:
    """The Windows icon's own PNGs, in Apple's wrapper: 128 px (ic07) and 256 px (ic08)."""
    entries = b""
    for i in range(struct.unpack_from("<H", ico, 4)[0]):
        width, size, at = ico[6 + 16 * i], *struct.unpack_from("<II", ico, 14 + 16 * i)
        if kind := {128: b"ic07", 0: b"ic08"}.get(width):  # an .ico writes 256 as 0
            entries += kind + struct.pack(">I", size + 8) + ico[at:at + size]
    return b"icns" + struct.pack(">I", len(entries) + 8) + entries


(resources / "Watchly.icns").write_bytes(icns((here.parent / "windows/Watchly/Assets/app.ico").read_bytes()))
(contents / "Info.plist").write_bytes(plistlib.dumps({
    "CFBundleIdentifier": "com.torrentviewer.mac",
    "CFBundleName": "Watchly",
    "CFBundleDisplayName": "Watchly",
    "CFBundleExecutable": "Watchly",
    "CFBundleIconFile": "Watchly",
    "CFBundlePackageType": "APPL",
    "CFBundleInfoDictionaryVersion": "6.0",
    "CFBundleShortVersionString": version,
    "CFBundleVersion": version,
    "LSMinimumSystemVersion": "12.0",
    "LSApplicationCategoryType": "public.app-category.video",
    "NSHighResolutionCapable": True,
    "NSLocalNetworkUsageDescription": "Watchly finds peers and servers on your own network.",
    "CFBundleURLTypes": [{"CFBundleURLName": "Watchly links", "CFBundleURLSchemes": ["magnet", "stremio", "watchly"]}],
    "CFBundleDocumentTypes": [{
        "CFBundleTypeName": "Torrent", "CFBundleTypeRole": "Viewer", "LSHandlerRank": "Alternate",
        "CFBundleTypeExtensions": ["torrent"], "LSItemContentTypes": ["org.bittorrent.torrent"],
    }],
    "UTImportedTypeDeclarations": [{
        "UTTypeIdentifier": "org.bittorrent.torrent", "UTTypeConformsTo": ["public.data"],
        "UTTypeTagSpecification": {"public.filename-extension": ["torrent"], "public.mime-type": ["application/x-bittorrent"]},
    }],
}))

subprocess.run([rcodesign, "sign", str(app)], check=True)

# By hand rather than with a zip tool: Windows keeps no "may be run" bit, and a Mac won't start a program without it.
done = out / f"Beta-Watchly-mac-v{version}-arm64.zip"
with zipfile.ZipFile(done, "w", zipfile.ZIP_DEFLATED) as z:
    for file in sorted(p for p in app.rglob("*") if p.is_file()):
        info = zipfile.ZipInfo.from_file(file, file.relative_to(out).as_posix())
        info.compress_type = zipfile.ZIP_DEFLATED
        info.create_system = 3  # Unix, so the mode below is read
        with file.open("rb") as f:
            runs = f.read(4) == b"\xcf\xfa\xed\xfe"
        info.external_attr = (0o100755 if runs else 0o100644) << 16
        z.writestr(info, file.read_bytes())
print(done, f"{done.stat().st_size / 1e6:.0f} MB")
