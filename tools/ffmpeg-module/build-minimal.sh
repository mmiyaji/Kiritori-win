#!/usr/bin/env bash
# Build Kiritori's Windows x64 MP4/GIF recorder module from locked, unmodified source.
# Run with Bash on Linux; toolchain/bin supplied by the pinned Debian package archive.
set -euo pipefail
umask 022
export LC_ALL=C TZ=UTC SOURCE_DATE_EPOCH=1795133900
r="$(cd "$(dirname "$0")" && pwd)"
export PATH="$r/toolchain/usr/bin:$PATH"
export CC=x86_64-w64-mingw32-gcc
jobs="${JOBS:-6}"
profile="${1:-production}"
case "$profile" in production|diagnostic) ;; *) echo "Unknown profile" >&2; exit 2;; esac
bash "$r/verify-sources.sh"
cd "$r/sources"
printf '%s  %s\n' 1a4d394ae63d190a526cd052eb4415c156b5c5e2df37efab41a7de0b8fde2433 ffmpeg-9.1.tar.xz 63a6c741823eae68ff84649c7795bda6a1c1cf7da93298e701b78562accb816b x264-0480cb05fa188d37ae87e8f4fd8f1aea3711f7ee.tar.xz | sha256sum -c -
mkdir -p "$r/build-$profile"
cd "$r/build-$profile"
if [[ -e ffmpeg-9.1 || -e x264-0480cb05 || -e x264-prefix ]]; then echo 'Refusing to reuse an old build directory' >&2; exit 1; fi
tar -xf ../sources/x264-0480cb05fa188d37ae87e8f4fd8f1aea3711f7ee.tar.xz
tar -xf ../sources/ffmpeg-9.1.tar.xz
cd x264-0480cb05
./configure --host=x86_64-w64-mingw32 --cross-prefix=x86_64-w64-mingw32- --prefix="$r/build-$profile/x264-prefix" \
  --enable-static --disable-cli --disable-opencl --disable-avs --disable-swscale --disable-lavf --disable-ffms --disable-gpac --disable-lsmash \
  --disable-interlaced --bit-depth=8 --chroma-format=420 --extra-cflags='-fstack-protector-strong' \
  --extra-ldflags='-static -static-libgcc -Wl,--no-insert-timestamp'
make -j"$jobs"
make install-lib-static
cd ../ffmpeg-9.1
export PKG_CONFIG_LIBDIR="$r/build-$profile/x264-prefix/lib/pkgconfig"
unset PKG_CONFIG_PATH
if [[ "$profile" == production ]]; then
  # Encoder-only application module: no container demuxers, arbitrary-file decoders, or input devices.
  features=(--disable-avdevice --enable-protocol=file,pipe --enable-demuxer=rawvideo --enable-decoder=rawvideo
    --enable-encoder=libx264,gif --enable-muxer=mp4,gif
    --enable-filter=scale,pad,format,fps,split,palettegen,paletteuse,null,trim,setpts)
else
  # Diagnostic verifier, used only by CI on synthetic recordings; not installed by Kiritori.
  features=(--enable-protocol=file,pipe --enable-demuxer=rawvideo,mov,gif --enable-indev=lavfi
    --enable-decoder=rawvideo,h264,gif,wrapped_avframe --enable-parser=h264
    --enable-encoder=libx264,gif,bmp,wrapped_avframe,rawvideo --enable-muxer=mp4,mov,gif,image2,null,rawvideo
    --enable-filter=scale,pad,format,fps,split,palettegen,paletteuse,color,null,trim,setpts)
fi
./configure --target-os=mingw32 --arch=x86_64 --cross-prefix=x86_64-w64-mingw32- \
  --cc=x86_64-w64-mingw32-gcc --enable-cross-compile --pkg-config=pkg-config --pkg-config-flags=--static \
  --disable-autodetect --disable-network --disable-everything --disable-doc --disable-debug --disable-shared --enable-static \
  --disable-ffplay --disable-ffprobe --enable-ffmpeg --enable-gpl --enable-version3 --enable-libx264 \
  "${features[@]}" \
  --extra-cflags='-fstack-protector-strong -I../x264-prefix/include' \
  --extra-ldflags='-static -static-libgcc -L../x264-prefix/lib -Wl,--dynamicbase,--nxcompat,--high-entropy-va,--no-insert-timestamp'
make -j"$jobs" ffmpeg.exe
mkdir -p "$r/payload-$profile"
cp ffmpeg.exe "$r/payload-$profile/ffmpeg.exe"
cp COPYING.GPLv3 "$r/payload-$profile/LICENSE.txt"
sha256sum "$r/payload-$profile/ffmpeg.exe" "$r/payload-$profile/LICENSE.txt"
x86_64-w64-mingw32-objdump -p "$r/payload-$profile/ffmpeg.exe" | grep -E 'DLL Name|DllCharacteristics|DYNAMIC_BASE|NX_COMPAT|HIGH_ENTROPY_VA'
