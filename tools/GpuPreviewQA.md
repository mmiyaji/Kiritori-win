# Experimental direct GPU preview validation

This work is restricted to `feature/gpu-preview-experimental`. The default rendering path is unchanged. Set `KIRITORI_EXPERIMENTAL_GPU_PREVIEW=1` only for an isolated test process; do not enable it for ordinary users or the public release during the prototype.

## Compare actual app paths

Build an isolated Release x64 candidate. Run the two modes of `GpuPreviewAppProbe.cs` on the dedicated interactive test desktop (not a user's active desktop). Compile as a .NET Framework x64 console app, references System.Drawing, System.Windows.Forms and System.Configuration; copy the candidate app config under the probe's executable name. Arguments: candidate EXE, `baseline` or `direct`, fresh output directory, `--dedicated-test-desktop`.

Both modes use the same synthetic WGC source, physical region, display and 60-fps cap. The process CPU measurement includes the synthetic source and screen observations in both modes. Visible color transitions sampled on screen are observations, not an exact displayed FPS; report them separately from WGC/GPU presented events. Never infer end-to-end visible cadence solely from GDI Paint or DXGI Present counts.

Required behavior: visible static final color, GPU-direct no per-frame CPU bitmap or explicit readback, exact retained snapshot, hover and HUD visibility, resize with no new source frame, pause preserves displayed frame, recording preparation obtains fresh current CPU seed. Verify opt-out and fallback for unsupported effects, presentation/device errors and recording. Verify source exclusion with actual WGC, not only BitBlt. Real physical mixed-DPI, HDR, topology/device-change and long-running multi-preview tests remain release gates even if the prototype passes.

## 2026-12-31 experimental evidence

Exact candidate SHA-256 `4D187A9F2891D230163B1D49F2E0E1D5666C8B1AB51A92FC9EAD3E27B98C21B5`, Release x64, 291 unit tests passed. The dedicated Windows QA desktop ran actual WGC source and actual Kiritori window, same 800×450 crop, 60 fps configured, four-second moving synthetic workload. Source and preview rectangles are explicitly non-overlapping in this visible comparison; privacy exclusion was disabled only for the synthetic visible-pixel observation. The earlier self-capture fixture was rejected and corrected, not a production regression. Separate WGC overlap/exclusion proof used actual captured crop in both presenter implementations.

| Metric | WGC + CPU bitmap / GDI | WGC + GPU direct |
| --- | ---: | ---: |
| Wall time (ms) | 4020.40 | 4016.02 |
| Process CPU time (ms, including synthetic source and observer) | 828.13 | 406.25 |
| CPU bitmap deliveries during measurement | 138 | 0 |
| Explicit direct GPU readbacks during measurement | 0 | 0 |
| Observed visible changes / samples (common pixel sampling) | 113 / 127 | 112 / 142 |
| Accepted GPU presents (not display scanout FPS) | n/a | 192 |

This is a single ~4-second measurement on one test PC, not a general performance guarantee. CPU time was approximately 51% lower, with nearly identical common observed visible change counts; source update counts differed slightly (125 vs 138), so do not assert exact display cadence or equal source throughput. Other standalone A/B (880×495 at 30 fps cap) measured 19.0% versus 12.1% CPU, p95 worker 4.30 ms vs 1.44 ms, but common visible transitions were lower on direct mode in that trial. Headless 4K texture copy (~0.53 ms vs ~22.8 ms CPU readback/bitmap/GDI) is not end-to-end. Future tests should use common frame sequence observation or PresentMon and longer repeated runs, not compare GDI Paint with DXGI Present counts as equivalent.

Actual app results: visible static color, hover/HUD, half-size resize, exact retained snapshot, paused image, CPU fallback with fresh recording seed all passed. No continuous CPU readback in direct idle preview; one startup image and explicit snapshots/fallback are intentional. Two GPU crops (pending newest/last presented), two composition buffers and optional snapshot/overlay resources use additional GPU memory. Recording/effects/nonopaque or unsupported configurations conservatively fall back to CPU and remain on CPU for that preview session in this prototype; normal direct snapshot/export can retain GPU mode. Hardware H.264 encoding is a separate future capability, not delivered here; the verified minimal managed FFmpeg module is unchanged.

Experimental acceptance only. Keep default rendering unchanged. Before public release consider repeated open/close and prolonged multi-preview resource tests, physical mixed-DPI and hot-plug/HDR/device-loss tests, presentation pacing on 60/144/240 Hz, and opt-in UX/automatic safe reentry after recording.

Independent reviews: two source-level handoff findings were corrected and rechecked (latest pending source vs frozen presented image, generation/identity after awaited handoff). Actual Opus 5.5 focused review GO for opt-in experimental, no P0/P1/P2. Default-off exact GUI regression 23/23 and hidden recording regression 15/15 passed. Opt-in hidden seam verifies exact pending-vs-displayed handoff without additional source callbacks, rejected late generation, valid retired image and stale startup rejection. Nonblocking performance caveat: a large-window hover fade can allocate/upload full-viewport overlay bitmaps; consider small dirty-region or GPU-rendered vector overlays before release. Brief CPU handoff compositor detach may expose a black repaint gap; verify and improve in release refinement.

Lifetime A/B on the same exact GPU2 candidate: `GpuPreviewLifetimeProbe.cs`, arguments candidate EXE, `baseline` or `direct`, `--dedicated-test-desktop` (see source for exact invocation), two warmups + ten actual preview windows per mode; 5s settle/GC. Both modes released all tested native worker/presenter/device/session/pool/staging/overlay references, detached old callbacks, and had zero live retired-window/backend weak references. Direct: private memory +0.48 MiB, GDI/USER/threads delta 0, total handles +30. Baseline: private memory +0.89 MiB, GDI 0/USER +1, total handles +36 (ALPC Port +30, Event +4, IoCompletion +1, Thread +1). Both accumulate exactly three ALPC Port handles per WGC open/close, stable at idle after settle. This is an inherited per-session lifetime issue shared by WGC CPU and direct rendering, not additional DComp-specific growth in this fixture. Its root cause is not established; do not claim leak-free and investigate before public release. Separate long-duration multi-window tests remain required.

Portable EXE size: 4,934,656 bytes vs stable 4,898,816 (+35,840 bytes, ~0.73%); no new distributed dependency or FFmpeg changes.

## 2026-12-31 mainline integration

The next-version main worktree now enables direct rendering by default for eligible WGC previews. Set KIRITORI_EXPERIMENTAL_GPU_PREVIEW=0 for the CPU compatibility A/B. The earlier evidence above describes the experimental candidate, not this default-on build. The ordinary CPU/GDI paths and automatic failure fallback remain available. Release gates are unchanged, especially the shared WGC ALPC growth, mixed DPI and long-running multi-window coverage.

Mainline exact candidate SHA256 15D5A60F2E0C52BF416989BDA6F4BD35E103FC637465B1AC3E3BA5AF3EB84BA9; dedicated Stampede only Intel Iris Xe Graphics (driver 32.0.101.7088, no discrete GPU). Test run 20261231-210332 passed. Baseline and automatic direct WGC each passed visible output, trailing static frame, resize, pause, exact snapshot and CPU recording preparation; 10 actual open/close cycles + two warmups per mode; no matching native/.NET application crash events. CPU time 812.50→515.63 ms over ~4s, CPU bitmap deliveries 129→0. Common observed visible transitions 112→99, so improved CPU use does not establish smoother presentation. Private memory +0.91/+0.98 MiB; shared WGC ALPC growth +30 per ten cycles remains unresolved in both paths. No public release.
