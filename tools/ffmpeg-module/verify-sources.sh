#!/usr/bin/env bash
set -euo pipefail
r="$(cd "$(dirname "$0")" && pwd)"
cd "$r/sources"
printf '%s  %s\n' \
  1a4d394ae63d190a526cd052eb4415c156b5c5e2df37efab41a7de0b8fde2433 ffmpeg-9.1.tar.xz \
  8c0bf6017492434e11766c6cc841b30e4a6b31e896eaf813de0acd05757fd50e ffmpeg-9.1.tar.xz.asc \
  397b3becedcd5a98769967ff1ff8501ddc89f8368b8f766e4701377d7dbaabe5 ffmpeg-devel.asc \
  63a6c741823eae68ff84649c7795bda6a1c1cf7da93298e701b78562accb816b x264-0480cb05fa188d37ae87e8f4fd8f1aea3711f7ee.tar.xz | sha256sum -c -
temp="$(mktemp -d)"
trap 'rm -rf -- "$temp"' EXIT
chmod 700 "$temp"
gpg --batch --yes --dearmor --output "$temp/release.gpg" ffmpeg-devel.asc
if command -v gpgv >/dev/null; then
  gpgv --keyring "$temp/release.gpg" --status-fd 1 ffmpeg-9.1.tar.xz.asc ffmpeg-9.1.tar.xz > "$temp/status"
else
  gpg --homedir "$temp" --batch --no-autostart --no-auto-check-trustdb --trust-model always --no-default-keyring --keyring "$temp/release.gpg" \
    --status-fd 1 --verify ffmpeg-9.1.tar.xz.asc ffmpeg-9.1.tar.xz > "$temp/status"
fi
grep -q '^\[GNUPG:\] VALIDSIG FCF986EA15E6E293A5644F10B4322F04D67658D8 ' "$temp/status"
printf 'FFmpeg release source signature and pinned x264 source archive verified.\n'
