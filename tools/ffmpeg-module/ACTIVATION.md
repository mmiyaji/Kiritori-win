# Safe FFmpeg candidate activation checklist

Release ffmpeg-9.1.0-r1 was published on 2026-12-29 with explicit approval:
https://github.com/mmiyaji/Kiritori-win/releases/tag/ffmpeg-9.1.0-r1.
All five public assets were SHA-256 verified, the public HTTPS install and
recorder suite passed, and the embedded default was switched. The old pin is
retired for runtime selection. The latest application release is unchanged.
The following checklist remains the procedure for future module revisions.

1. Verify the three exact asset sizes and SHA-256 hashes from
   ffmpeg-candidate.json and SHA256SUMS.txt. Publish the production ZIP, the
   complete corresponding source tar.xz, and the diagnostic verifier ZIP
   together under the new module-only tag. Never overwrite published bytes.
   The verifier is for synthetic QA only. It must never be installed by the app.
2. Download each asset from its public release URL. Verify the digests again
   and ensure the corresponding-source link is publicly accessible.
3. Copy ffmpeg-candidate.json to Kiritori/ThirdPartyManifests/ffmpeg.json and
   ffmpeg-retired-8.0.0-r1.json to the same directory; update the FFmpeg
   third-party catalog version to "9.1 (package 1)" with GPL-3.0-or-later.
4. Build Release/x64 and run tools/Test-FfmpegModule.ps1 with AssemblyPath
   set to that exact build. Do not use -OfflineCandidate or
   -AllowLegacyValidation in CI/public release. Verify the optional module
   install, old pin retirement, exact selected binary, H.264/GIF output,
   interruption/rollback, and source/verifier URLs.
5. Update the app release only after its independent approval and remaining
   packaging checks. Keep legacy pin metadata for state migration and uninstall,
   never as an executable fallback.

The old legacy pin labels an 8.0 snapshot, not the 8.0.3 stable release.
This candidate is built from verified upstream source. The upstream FFmpeg
release signature and source SHA, x264 commit/archive SHA, exact build recipe,
enabled components and binary hashes are recorded in the source bundle.
