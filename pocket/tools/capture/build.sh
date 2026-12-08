#!/usr/bin/env bash
# Builds the two helper programs Savefile Pocket ships next to the app:
#
#   <out>/gpu-screen-recorder, <out>/gsr-kms-server   the recorder behind background clipping
#   <out>/ffmpeg                                      trims, thumbnails and saving clips
#
# Both link FFmpeg and x264 statically, so at run time they need only what every handheld's
# game session already has: glibc, X11, Wayland, libdrm, libva, PulseAudio (PipeWire's), libcap.
# Portal capture and per-app audio are left out (they need PipeWire's dev headers and are not
# used: Game Mode has no portal, and clips record the default output and input).
#
#   tools/capture/build.sh <out dir>
#
# GSR_SRC=<folder> builds the recorder from a checked-out source tree instead of the pinned tarball.
# Needs: gcc/g++, meson, ninja, nasm, pkg-config, curl, git and the dev packages in ci-deps.sh.
set -euo pipefail
OUT=$(mkdir -p "$1" && cd "$1" && pwd)
HERE=$(cd "$(dirname "$0")" && pwd)
# shellcheck source=versions.env
. "$HERE/versions.env"
WORK=${CAPTURE_WORK:-$(mktemp -d)}
SRC="$WORK/src"; PREFIX="$WORK/prefix"; BUILD="$WORK/build"
mkdir -p "$SRC" "$PREFIX" "$BUILD"
JOBS=$(getconf _NPROCESSORS_ONLN)
log() { printf '\n=== %s\n' "$*"; }
step() { if [ -f "$BUILD/.done-$1" ]; then log "$1 (already built)"; return 1; fi; log "$1"; }
fin() { touch "$BUILD/.done-$1"; }
export PKG_CONFIG_PATH="$PREFIX/lib/pkgconfig"
# Our own headers first: the build machine's Vulkan headers may be older than the recorder needs.
export CFLAGS="-O2 -I$PREFIX/include" CXXFLAGS="-O2 -I$PREFIX/include"

fetch_git() {  # <name> "<repo> <tag>"
  local name=$1 repo=${2% *} tag=${2#* }
  [ -d "$SRC/$name/.git" ] || git clone -q --depth 1 --branch "$tag" "$repo" "$SRC/$name"
}
fetch_tar() {  # <name> "<url> <sha256 or ->"
  local name=$1 url=${2% *} sha=${2#* }
  [ -d "$SRC/$name" ] && return 0
  local file="$SRC/$name.tar"
  curl -fsSL --retry 3 -o "$file" "$url"
  local got; got=$(sha256sum "$file" | cut -d' ' -f1)
  if [ "$sha" = "-" ]; then
    echo "note: $name is not pinned by checksum yet; this download is sha256 $got"
  elif [ "$got" != "$sha" ]; then
    echo "checksum mismatch for $url: got $got" >&2; exit 1
  fi
  mkdir -p "$SRC/$name" && tar -xf "$file" -C "$SRC/$name"
  # Some snapshots unpack into one folder, some straight into the current one.
  if [ "$(find "$SRC/$name" -mindepth 1 -maxdepth 1 | wc -l)" = 1 ] && [ -d "$(find "$SRC/$name" -mindepth 1 -maxdepth 1)" ]; then
    local inner; inner=$(find "$SRC/$name" -mindepth 1 -maxdepth 1)
    mv "$inner" "$SRC/$name.x" && rmdir "$SRC/$name" && mv "$SRC/$name.x" "$SRC/$name"
  fi
}

if step x264; then
  fetch_git x264 "$X264_GIT"
  (cd "$SRC/x264" && ./configure --prefix="$PREFIX" --enable-static --enable-pic --disable-cli --disable-opencl >/dev/null \
    && make -j"$JOBS" >/dev/null && make install >/dev/null)
  fin x264
fi

if step vulkan-headers; then
  # Headers only (Vulkan Video types); the programs still use the system's libvulkan.so.1 at run time.
  fetch_git vulkan-headers "$VULKAN_HEADERS_GIT"
  mkdir -p "$PREFIX/include"
  cp -r "$SRC/vulkan-headers/include/vulkan" "$SRC/vulkan-headers/include/vk_video" "$PREFIX/include/"
  fin vulkan-headers
fi

if step nv-codec-headers; then
  fetch_git nv-codec-headers "$NV_CODEC_HEADERS_GIT"
  make -C "$SRC/nv-codec-headers" PREFIX="$PREFIX" install >/dev/null
  fin nv-codec-headers
fi

if step ffmpeg; then
  fetch_git ffmpeg "$FFMPEG_GIT"
  mkdir -p "$BUILD/ffmpeg" && cd "$BUILD/ffmpeg"
  # Decoders, demuxers and filters stay at FFmpeg's defaults (clips from other tools open too);
  # encoders are only what clipping and trimming use.
  "$SRC/ffmpeg/configure" --prefix="$PREFIX" --pkg-config-flags=--static \
    --enable-gpl --enable-version3 --enable-static --disable-shared --enable-pic \
    --disable-doc --disable-ffplay --disable-ffprobe --disable-debug --disable-autodetect \
    --enable-libx264 --enable-vaapi --enable-libdrm --enable-ffnvcodec --enable-nvenc --enable-zlib \
    --disable-encoders \
    --enable-encoder=libx264,h264_vaapi,hevc_vaapi,av1_vaapi,vp8_vaapi,vp9_vaapi,h264_nvenc,hevc_nvenc,av1_nvenc,aac,libopus,opus,flac,pcm_s16le,png,mjpeg \
    --disable-muxers --enable-muxer=mp4,mov,matroska,flv,image2,mjpeg,null,wav,rawvideo,segment \
    --disable-protocols --enable-protocol=file,pipe \
    --disable-indevs --disable-outdevs \
    --extra-cflags="-I$PREFIX/include" --extra-ldflags="-L$PREFIX/lib" >"$BUILD/ffmpeg-configure.log"
  make -j"$JOBS" >/dev/null
  make install >/dev/null
  fin ffmpeg
fi

if step gpu-screen-recorder; then
  if [ -n "${GSR_SRC:-}" ]; then
    rm -rf "$SRC/gsr" && cp -r "$GSR_SRC" "$SRC/gsr"
  else
    fetch_tar gsr "$GSR_TAR"
  fi
  printf '#!/bin/sh\nexec pkg-config --static "$@"\n' > "$WORK/pkg-config-static" && chmod +x "$WORK/pkg-config-static"
  printf "[binaries]\npkg-config = '%s'\n" "$WORK/pkg-config-static" > "$WORK/native-static.txt"
  rm -rf "$BUILD/gsr"
  meson setup "$BUILD/gsr" "$SRC/gsr" --native-file "$WORK/native-static.txt" --buildtype=release --prefix="$PREFIX" \
    -Dsystemd=false -Dcapabilities=false -Dnvidia_suspend_fix=false -Dportal=false -Dapp_audio=false -Dstrip=true >"$BUILD/gsr-meson.log"
  ninja -C "$BUILD/gsr" >"$BUILD/gsr-ninja.log" 2>&1 || { grep -E "error|undefined|FAILED" "$BUILD/gsr-ninja.log" | head -40; exit 1; }
  fin gpu-screen-recorder
fi

install -m755 "$BUILD/gsr/gpu-screen-recorder" "$BUILD/gsr/gsr-kms-server" "$PREFIX/bin/ffmpeg" "$OUT/"
strip "$OUT/gpu-screen-recorder" "$OUT/gsr-kms-server" "$OUT/ffmpeg"
cp "$HERE/NOTICE.txt" "$OUT/capture-NOTICE.txt"
{
  echo "GSR_VERSION=$GSR_VERSION"
  echo "FFMPEG=${FFMPEG_GIT#* }"
} > "$OUT/capture-versions.env"
log "done"
ls -la "$OUT"
