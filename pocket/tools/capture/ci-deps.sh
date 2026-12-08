#!/usr/bin/env bash
# Build tools and dev packages for tools/capture/build.sh on a Debian/Ubuntu machine (CI).
set -euo pipefail
SUDO=""; [ "$(id -u)" = 0 ] || SUDO=sudo
$SUDO apt-get update -q
$SUDO apt-get install -y -q --no-install-recommends build-essential meson ninja-build nasm pkg-config curl git ca-certificates \
  libx11-dev libxext-dev libxcomposite-dev libxrandr-dev libxfixes-dev libxdamage-dev libpulse-dev libva-dev libdrm-dev \
  libwayland-dev libegl-dev libcap-dev libvulkan-dev zlib1g-dev
