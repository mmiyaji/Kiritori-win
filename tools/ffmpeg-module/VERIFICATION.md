# FFmpeg 9.1.0-r1 candidate verification (2026-12-29)

- Source signature verified with FFmpeg's published signing fingerprint; x264 from exact official unsigned Git commit with SHA-256 pin; Debian signed archive cross compiler and NASM locked.
- Fresh offline rebuild from the retained corresponding-source archive and the seven locked toolchain .deb inputs completed successfully. The production executable and GPLv3 license file were byte-identical to the initial build.
- Production binary SHA-256 (both independent build directories): E83C24B15471D59DB768837B8C80FDCAFED39E50AACFA0153D6A4B211527F0B6.
- Archived toolchain inputs SHA-256: 9D69D07EC5223EC34BC49F0638CE2298E4385918FCF5F051E859E27655961330.
- Actual Windows x64 stable and beta Release builds: 0 warnings/errors; both candidate module proofs 20/20 and actual H.264/GIF recordings, synthetic decoder validation and recorder fault suite passed. Legacy pinned compatibility build likewise 20/20 and actual recording proof.
- Unit tests: 132/132; live mosaic/sepia/grayscale, physical DPI 175% and odd-size tests: all five passed. Default release gate blocks the old unresolved provenance pin.
- Windows Defender real-time protection enabled, but targeted scan was unable to complete (0x80508023 on this PC); do not claim a clean scan or zero vulnerabilities.
- Published module-only release https://github.com/mmiyaji/Kiritori-win/releases/tag/ffmpeg-9.1.0-r1. All five public assets matched pre-publication digests; actual unauthenticated HTTPS install, 20/20 transactions and recorder suite passed. Next-app embedded active manifest switched; installed application and latest app release unchanged.
