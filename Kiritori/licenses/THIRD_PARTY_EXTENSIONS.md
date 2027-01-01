# Optional FFmpeg package

The historical release asset `v1.4.0/ffmpeg-8.0.3.zip` is **not** upstream
FFmpeg 8.0.3. Its exact digest-verified executable reports
`n8.0-3-g08a81b090b-20250906` (base 8.0, three-commit snapshot), package
revision 1. It is Windows x64, static, and reports `--enable-gpl`,
`--enable-version3`, and `--enable-libx264`. `-L` explicitly states
GPL version 3 or later; the archive contains GPLv3 LICENSE.txt.

Archive length: 62681277 bytes; SHA-256:
F1A5A4005687A18FAB9ACF830725EE9EA02EACBFFDEB7EDC7DEA3794AE762026

Executable SHA-256: 4222FB40A41DAD1371884331AEB63EA0E2E297B79F1477184C7E01EAD17A171A

License SHA-256: 8CEB4B9EE5ADEDDE47B31E975C1D90C73AD27B6B165A1DCD80C7C545EB65B903

The upstream commit identified in the executable is
https://github.com/FFmpeg/FFmpeg/commit/08a81b090b2b8f8f7ec8847d1569eb2042ff1875.
This link is partial provenance, not proof of the exact binary build or
the corresponding source and build dependencies. The exact origin and
complete corresponding source for this prebuilt package have not been
established; the historical asset listing has no source archive. Resolve
distribution provenance and corresponding-source/license obligations
before redistributing a new package. This document does not certify legal
compliance.

Application releases and module versions are independent. Keep older
approved module manifests embedded for migration and uninstall. A manifest
retired for security must never be executed or silently selected as a
fallback; require the replacement before recording. Unretired compatible,
verified installations may continue until an explicit successful upgrade.
Do not use adjacent/user manifest overrides to downgrade the embedded catalog.

## Current recorder-only replacement (published 2026-12-29)

The FFmpeg 9.1 / package 9.1.0-r1 candidate is built from the official signed
source release and the pinned VideoLAN x264 commit. It accepts local raw video
and produces H.264 MP4 or GIF; networking, input devices, other container input
and arbitrary media decoding are disabled. The full FFmpeg and x264 source
archives, exact build recipe, input hashes and license information accompany
the binary as a separate corresponding-source asset. See
[build recipe and security scope](../../tools/ffmpeg-module/BUILD.md) and
[activation checklist](../../tools/ffmpeg-module/ACTIVATION.md).
The diagnostic verifier is for QA only, never installed by Kiritori.

Do not release a new app using the historical pin without addressing this
provenance gap. The default release test enforces the new source and security
profile. The package and corresponding-source assets are published at
https://github.com/mmiyaji/Kiritori-win/releases/tag/ffmpeg-9.1.0-r1
and were downloaded and hash-verified before activation as the next app
version's embedded pin. The old 8.0 snapshot manifest is retained only for
state migration and uninstall. This is not
a guarantee that the candidate has no vulnerabilities.
