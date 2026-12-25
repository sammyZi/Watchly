#!/bin/sh
# Builds linux/out/Beta-Watchly-linux-v<version>-x86_64.AppImage. From the repo root:
#   dotnet publish linux/Watchly -c Release -o linux/out/publish
#   docker build -t watchly-linux linux
#   docker run --rm -v "$PWD:/repo" watchly-linux sh /repo/linux/build-appimage.sh
# The app is self-contained .NET; libVLC and its plugins come from Ubuntu 22.04 and
# ride along in usr/lib. Graphics, sound and glibc stay the host's.
set -e
cd /repo/linux
VERSION=$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' Watchly/Watchly.csproj)
A=out/AppDir
L=/usr/lib/x86_64-linux-gnu
rm -rf $A && mkdir -p $A/usr/lib
cp -a out/publish $A/app

cp -L $L/libvlc.so.5 $L/libvlccore.so.9 $A/usr/lib/
ln -s libvlc.so.5 $A/usr/lib/libvlc.so
mkdir -p $A/usr/lib/vlc && cp -a $L/vlc/plugins $A/usr/lib/vlc/ && rm -rf $A/usr/lib/vlc/plugins/gui
# Everything libVLC and its plugins link to, minus what every desktop already has. The PulseAudio
# and ALSA client libraries ride along: WSL and minimal installs lack them, and VLC played silent.
# So do libxcb's extensions (only libxcb itself is the host's): without libxcb-keysyms VLC can't
# draw into Watchly's window and opens one of its own.
for f in $A/usr/lib/*.so.* $(find $A/usr/lib/vlc -name '*.so'); do ldd "$f" | awk '/=> \//{print $3}'; done | sort -u \
  | grep -vE '/(libc|libm|libdl|libpthread|librt|libresolv|ld-linux-x86-64|libgcc_s|libstdc\+\+|libGL|libGLX|libEGL|libGLdispatch|libdrm|libgbm|libX[a-zA-Z0-9]*|libxcb|libwayland-[a-z]*|libfontconfig|libfreetype|libexpat|libz|libdbus-1|libsystemd|libudev)\.so' \
  | while read -r lib; do cp -nL "$lib" $A/usr/lib/; done

cat > $A/AppRun <<'EOF'
#!/bin/sh
HERE="$(dirname "$(readlink -f "$0")")"
# Kept for the programs Watchly starts: a browser handed Watchly's own libraries may not open (Program.cs puts it back).
export WATCHLY_LD_LIBRARY_PATH="$LD_LIBRARY_PATH"
export LD_LIBRARY_PATH="$HERE/usr/lib${LD_LIBRARY_PATH:+:$LD_LIBRARY_PATH}"
export VLC_PLUGIN_PATH="$HERE/usr/lib/vlc/plugins"
# WSLg draws X11 apps at 100% whatever Windows' display scaling is: take Windows' own (AppliedDPI, 96 = 100%).
if [ -n "$WSL_DISTRO_NAME" ] && [ -z "$AVALONIA_GLOBAL_SCALE_FACTOR" ]; then
  REG=$(command -v reg.exe || echo /mnt/c/Windows/System32/reg.exe)
  DPI=$("$REG" query 'HKCU\Control Panel\Desktop\WindowMetrics' /v AppliedDPI 2>/dev/null | tr -d '\r' | awk '/AppliedDPI/{print $3}')
  [ -n "$DPI" ] && export AVALONIA_GLOBAL_SCALE_FACTOR=$(awk "BEGIN{print $(printf '%d' "$DPI")/96}")
fi
exec "$HERE/app/Watchly" "$@"
EOF
chmod +x $A/AppRun
cat > $A/watchly.desktop <<'EOF'
[Desktop Entry]
Type=Application
Name=Watchly
Comment=Stream torrents, films and shows
Exec=Watchly %u
Icon=watchly
Terminal=false
Categories=AudioVideo;Video;Player;
MimeType=x-scheme-handler/magnet;x-scheme-handler/stremio;x-scheme-handler/watchly;application/x-bittorrent;
EOF
# The .ico's largest frame becomes the icon.
convert "../windows/Watchly/Assets/app.ico[$(identify -format '%w %p\n' ../windows/Watchly/Assets/app.ico | sort -n | tail -1 | cut -d' ' -f2)]" -resize 256x256 $A/watchly.png
ln -sf watchly.png $A/.DirIcon

ARCH=x86_64 appimagetool --no-appstream $A out/Beta-Watchly-linux-v$VERSION-x86_64.AppImage
ls -la out/*.AppImage
