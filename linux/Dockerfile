# The box the AppImage is built in (and the app smoke-tested in): Ubuntu 22.04's
# libVLC gets bundled, so the AppImage runs on that glibc or newer.
FROM ubuntu:22.04
RUN apt-get update && DEBIAN_FRONTEND=noninteractive apt-get install -y --no-install-recommends \
      ca-certificates curl file imagemagick xvfb x11-utils xdotool \
      libvlc5 libvlc-dev vlc-plugin-base vlc-plugin-video-output \
      libice6 libsm6 libfontconfig1 libx11-6 libx11-xcb1 libxext6 libxrandr2 libxi6 libxcursor1 \
      fonts-dejavu-core \
  && rm -rf /var/lib/apt/lists/* \
  && curl -fsSL -o /usr/local/bin/appimagetool https://github.com/AppImage/appimagetool/releases/download/continuous/appimagetool-x86_64.AppImage \
  && chmod +x /usr/local/bin/appimagetool
ENV APPIMAGE_EXTRACT_AND_RUN=1
