#!/usr/bin/env bash
# Fetch exact Debian archive-signed packages into a local toolchain, no global installs.
set -euo pipefail
export LC_ALL=C
r="$(cd "$(dirname "$0")" && pwd)"
mkdir -p "$r/apt/lists/partial" "$r/apt/cache/archives/partial" "$r/apt/etc/apt.conf.d" "$r/apt/etc/sources.list.d" "$r/apt/debs" "$r/toolchain"
keyring=/usr/share/keyrings/debian-archive-keyring.gpg
test -r "$keyring" || { echo 'Use an official Debian 13 environment with debian-archive-keyring' >&2; exit 1; }
printf 'deb [signed-by=%s] https://deb.debian.org/debian trixie main\n' "$keyring" > "$r/apt/etc/sources.list"
touch "$r/apt/status"
cat > "$r/apt/local.conf" <<CONF
Dir::Etc::sourcelist "$r/apt/etc/sources.list";
Dir::Etc::sourceparts "$r/apt/etc/sources.list.d";
Dir::Etc::parts "$r/apt/etc/apt.conf.d";
Dir::State::lists "$r/apt/lists";
Dir::State::status "$r/apt/status";
Dir::Cache "$r/apt/cache";
APT::Architecture "amd64";
APT::Sandbox::User "$(id -un)";
Acquire::Retries "2";
Acquire::Languages "none";
CONF
# Both Debian archive signature verification and explicit immutable digests must pass.
cd "$r/apt/debs"
if [[ "${1:-}" != --offline ]]; then
apt-get -c "$r/apt/local.conf" update
apt-get -c "$r/apt/local.conf" download \
  gcc-mingw-w64-x86-64-posix=14.2.0-19+27+b1 gcc-mingw-w64-base=14.2.0-19+27+b1 \
  mingw-w64-x86-64-dev=12.0.0-5 mingw-w64-common=12.0.0-5 \
  binutils-mingw-w64-x86-64=2.44-3+12+b1 gcc-mingw-w64-x86-64-posix-runtime=14.2.0-19+27+b1 nasm=2.16.03-1
fi
sha256sum -c "$r/toolchain-debs.sha256"
while read -r hash file; do dpkg-deb -x "$file" "$r/toolchain"; done < "$r/toolchain-debs.sha256"
if [[ ! -e "$r/toolchain/usr/bin/x86_64-w64-mingw32-gcc" ]]; then
  ln -s x86_64-w64-mingw32-gcc-posix "$r/toolchain/usr/bin/x86_64-w64-mingw32-gcc"
fi
"$r/toolchain/usr/bin/x86_64-w64-mingw32-gcc" --version
"$r/toolchain/usr/bin/nasm" -v
