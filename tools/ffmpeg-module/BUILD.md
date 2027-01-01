# Kiritori FFmpeg 9.1.0-r1, Windows x64 recorder module

This is a purpose-built FFmpeg executable for Kiritori's local screen-recording flow, not a general media toolkit. It uses upstream FFmpeg 9.1 (2026-11-20) and VideoLAN x264 commit `0480cb05fa188d37ae87e8f4fd8f1aea3711f7ee` (observed master on 2026-12-29). No source patches or extra media libraries are used. The FFmpeg release source was verified against the official release-signing key fingerprint on [FFmpeg's download page](https://ffmpeg.org/download.html); x264 is an exact archive of the official Git commit (unsigned commit, SHA-256 pinned). Toolchain binaries were downloaded using Debian archive signature verification and individually pinned SHA-256.

## Build from this corresponding source bundle

Use a clean x86-64 Debian 13 Linux environment with `bash`, `gcc` host tools, `make`, `pkg-config`, `git`, `gnupg`, `xz`, `dpkg-deb`, `apt-get`, and the official Debian archive keyring. This does not install anything on the host; the script extracts the pinned cross-toolchain `.deb` files locally. No WSL is required.

```
bash verify-sources.sh
bash prepare-toolchain.sh
bash build-minimal.sh
```

The included source tarballs are the exact input bytes used. If the Debian mirror later retires an exact toolchain version, place the separately retained locked `.deb` files in `apt/debs/` and run `bash prepare-toolchain.sh --offline`; every SHA-256 is verified before extraction. `SOURCE_DATE_EPOCH`, compiler, source versions, enabled codecs and protocols are pinned. Kit configuration contains only file/pipe protocols; network and auto-detected library support are disabled, no third-party codec library except x264. Production (`bash build-minimal.sh production`, default) permits only raw video input, H.264/GIF encoding and MP4/GIF output. No container demuxers or external-media decoders, input devices, or H.264 decoding are enabled. A separate diagnostic verifier (`bash build-minimal.sh diagnostic`, or exact original recipe `bash build-diagnostic-original.sh`) adds the H.264/GIF/MOV decoder and BMP output used to test only self-generated recordings. Kiritori never installs or runs the verifier in production. Stack protection and PE ASLR/NX flags are explicit. `ffmpeg.exe` is a separate program and not an Authenticode-signed Microsoft Store package. Source signature verification is not binary code signing.

The separate binary ZIP contains `ffmpeg.exe` and `LICENSE.txt` (GNU GPLv3). FFmpeg is configured `--enable-gpl --enable-version3 --enable-libx264`; FFmpeg and x264 source archives, their original license files, exact build recipes, input/version/hash locks, and toolchain/runtime copyright information are supplied here. Toolchain package source references identify GCC/MinGW/binutils/NASM build inputs. This is a technical source and licensing record, not legal advice or a warranty against vulnerabilities. Publish the complete corresponding source alongside each binary release, keep the source accessible, never replace an existing published artifact under its old digest, and continue upstream security monitoring.

Before activation in Kiritori, verify exact ZIP size and SHA-256, each payload hash, Windows x64 PE, actual version/build configuration, libx264, local protocol list, Windows H.264 recording/decoding and rollback. Use a new module revision for any changed bytes. Do not distribute this artifact until these gates pass and publication is authorized.

## Security scope (2026-12-29)
FFmpeg 9.1 is the latest stable release as of the build date, not an assertion of zero vulnerabilities. [Debian's FFmpeg tracker](https://security-tracker.debian.org/tracker/source-package/ffmpeg) identifies current issues. The Whisper filter is disabled (CVE-2026-156418), AV1 and arbitrary media decoders and container demuxers are disabled in production, and recording processes each receive only Kiritori's 8-bit BGRA frames (no shared decoder across users; CVE-2026-137076). The x264 CLI and AAC input/decoding are disabled (CVE-2025-25467 concerns a crafted AAC input and is rated unimportant by Debian). FFmpeg 9.1 includes fixes such as CVE-2026-135735. These facts reduce reachability, not a guarantee of absence of defects. Continue tracking official stable releases/security advisories and update the pinned package after verification.
