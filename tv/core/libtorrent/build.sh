#!/bin/bash
# Builds Watchly's own libtorrent into ../src/main/jniLibs: libtorrent 2.1.3 behind the Java classes of
# libtorrent4j 2.1.0-39, with the two patches beside this file.
#
#   bash build.sh [arm64] [arm]        both when none is named; WORK=~/elsewhere for another work folder
#
# Linux x86_64 or WSL, with git, curl, unzip, perl, make, cmake and g++. About 8GB, and 5 minutes for each chip.
#
# libtorrent-2.1.3.patch: the blocks the player needs are fetched before the rest of their piece (want_first, told by
#   set_piece_deadline: see firstBlocks in Store.kt); a block a slow peer is holding up is asked of a faster one too
#   (hedge_late_blocks), looked for more often while the player waits (player_waits); and blocks are written as they
#   come, not once their piece is whole; and pieces can be given up while the torrent runs, to free their space
#   (forget_piece, told by set_piece_deadline too: see letGo in TorrentStream.kt); and on 32-bit devices, which can't map a
#   film into memory, the file stays open and is read, written and checked on a thread of its own (posix_disk_io): a
#   television opened it anew for every 16KB, and hashed every piece, on the one thread that also serves all peers.
#   Tried and dropped: no peer booking more than half a second ahead while the player waits. A peer that takes that
#   long to answer never got faster, and a film heavy enough to keep the player waiting sat at 1.6MB/s, not 6.5.
# libtorrent4j-2.1.0-39.patch: the wrapper made to fit 2.1.3, which it was not written for.
#
# OpenSSL is built with threads, unlike libtorrent4j's own recipe: without them its reference counts are not
# atomic, and closing a session ended the app with a double free.
set -e
HERE=$(cd "$(dirname "$0")" && pwd); W=${WORK:-~/watchly-lt}; mkdir -p "$W/dl"; cd "$W"
NDK=r29 BOOST=1.90.0 SSL=3.5.5

[ -d ndk ] || { curl -sfL -o dl/ndk.zip https://dl.google.com/android/repository/android-ndk-$NDK-linux.zip; unzip -qq -o dl/ndk.zip -d dl; mv dl/android-ndk-$NDK ndk; }
[ -d boost ] || { curl -sfL -o dl/boost.tgz https://archives.boost.io/release/$BOOST/source/boost_${BOOST//./_}.tar.gz; tar xzf dl/boost.tgz -C dl; mv dl/boost_${BOOST//./_} boost; (cd boost && ./bootstrap.sh >/dev/null); }
[ -d openssl-src ] || {
  u=https://github.com/openssl/openssl/releases/download/openssl-$SSL/openssl-$SSL.tar.gz
  curl -sfL -o dl/ssl.tgz $u; echo "$(curl -sfL $u.sha256 | cut -d' ' -f1)  dl/ssl.tgz" | sha256sum -c; tar xzf dl/ssl.tgz -C dl; mv dl/openssl-$SSL openssl-src; }
[ -d lt ] || { git clone -q --depth 1 --branch v2.1.3 --recurse-submodules --shallow-submodules https://github.com/arvidn/libtorrent.git lt; git -C lt apply "$HERE/libtorrent-2.1.3.patch"; }
[ -d lt4j ] || { git clone -q --depth 1 --branch v2.1.0-39 https://github.com/aldenml/libtorrent4j.git lt4j; git -C lt4j apply "$HERE/libtorrent4j-2.1.0-39.patch"; }

export ANDROID_TOOLCHAIN=$W/ndk/toolchains/llvm/prebuilt/linux-x86_64 BOOST_ROOT=$W/boost LIBTORRENT_ROOT=$W/lt
B=$ANDROID_TOOLCHAIN/bin; export AR=$B/llvm-ar LD=$B/ld RANLIB=$B/llvm-ranlib
[ -d cmake ] && export PATH=$W/cmake/bin:$PATH
[ $# -gt 0 ] || set -- arm64 arm
for a in "$@"; do
  case $a in
    arm64) t=aarch64-linux-android28; ssl="linux-aarch64 -march=armv8-a+crypto"; ts=clang-arm64; abi=arm64-v8a;;
    arm) t=armv7a-linux-androideabi28; ssl="linux-armv4 -march=armv7-a -mfpu=neon"; ts=clang-linux-arm; abi=armeabi-v7a;;
    *) echo "arm64 or arm, not $a"; exit 1;;
  esac
  export CC=$B/$t-clang CXX=$B/$t-clang++ OPENSSL_ROOT=$W/openssl-$a
  if [ ! -f "$OPENSSL_ROOT/lib/libcrypto.a" ]; then
    rm -rf ssl-$a; cp -r openssl-src ssl-$a
    (cd ssl-$a; ./Configure $ssl threads no-deprecated no-shared no-makedepend no-static-engine no-stdio no-posix-io no-ui-console no-zlib no-zlib-dynamic -fno-strict-aliasing -fvisibility=hidden -O3 -fPIC --prefix="$OPENSSL_ROOT" --libdir=lib; make -j8; make install_sw) >ssl-$a.log 2>&1
  fi
  # libtorrent builds these two in its source folder, for whichever chip came first
  [ "$(cat last-arch 2>/dev/null)" = $a ] || { rm -rf lt/deps/libdatachannel/deps/usrsctp/build-release lt/deps/libdatachannel/deps/libjuice/build-openssl-release; echo $a >last-arch; }
  (cd lt4j/swig; nice "$BOOST_ROOT/b2" -j${J:-6} --user-config=config/android-$a-config.jam variant=release toolset=$ts target-os=android location=bin/$a) >b2-$a.log 2>&1 \
    || { grep -E "error:|\.\.\.failed|fatal" b2-$a.log | head -40; exit 1; }
  mkdir -p "$HERE/../src/main/jniLibs/$abi"
  "$B/llvm-strip" --strip-unneeded -x -g -o "$HERE/../src/main/jniLibs/$abi/libtorrent4j.so" lt4j/swig/bin/$a/libtorrent4j.so
  ls -l "$HERE/../src/main/jniLibs/$abi/libtorrent4j.so"
done
