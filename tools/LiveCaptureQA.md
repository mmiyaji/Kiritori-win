# Live capture regression checks

Use a fresh isolated Release x64 build. Do not use the installed app or its user configuration.

- `Kiritori.Tests/LiveCaptureTimingTests.cs`: deterministic capture deadlines, producer/consumer demand, exact pixel comparison, monitor identity and GIF round-trip.
- `LiveFpsActualProbe.cs`: synthetic 160×120 source, real GDI and WGC backends, actual callback and distinct paint rates; paused/resumed and off-grid pixel change.
- `Kiritori.Tests/GifPublicationTests.cs`: existing-file preservation, two competing writers, exact decoded colors, and cancellation before/while encoding; no partial publication.
- `LiveCaptureFailureProbe.cs`: exact EXE, synthetic no-fresh-frame rejection, GDI failure grace, MP4 stop clock under a deliberately delayed backend, and a sampled WGC-style final frame with independent MP4 decode; arguments are candidate EXE, verified FFmpeg, and a fresh output MP4 path. No desktop capture.
- `LiveWgcTrailingProbe.cs`: real WGC required, final changed pixels after burst then static, recording seed freshness, paused/resumed and lower preview rate while recording; moving-scene watermark must allow startup. Pass the exact candidate EXE; use a dedicated interactive test desktop.
- `Test-LiveCaptureStability.ps1`: synthetic ownership/budget/race checks, close-to-save, repeated recording, tracked delayed stop and explicit abandonment. `Test-LiveFrameEffects.ps1`: real GIF/MP4 decode, frame effects and sizing; use fresh scratch output and verified FFmpeg.
- `GifTrailingInputProbe.cs`: exact EXE, hidden one-slot replacement, memory reservation, timer/stop final frame and decoded color/duration; arguments are candidate EXE and fresh scratch output directory.
- `LiveGifActualProbe.cs`: synthetic source, real menu startup, 5/10 FPS display and 30 FPS GIF, pause while recording, independent GDI+ GIF decode and queue ownership, including a deliberately sampled-out final WGC change followed by no more frame delivery.
- `LiveRecordingCfrProbe.cs`: reflection against exact built EXE, synthetic frames, 10/30/60 FPS, startup/stall/stop duration, blocking/slow encoder child, output preservation. Supply the verified FFmpeg executable, new output folder, and candidate EXE in that order. Independently verify with ffprobe and decoded pixels.
- `Test-FfmpegRecording.ps1`: existing fault/EOF/partial-write and cleanup regression coverage. Use the managed module's verified encoder and a local independent decoder.
- `GifExactBenchmark.cs`: exact built EXE, synthetic input directory containing scene subdirectories (static, region, scroll, motion, subpixel), and a new output directory. Each scene contains orig*.png frames with 100 ms duration.

Compile C# probes as standalone x64 .NET Framework console programs (C# 7.3, references to System.Drawing, System.Windows.Forms and System.Configuration where used). Use separate isolated user-config identity for each probe. GUI probes must be run only on a dedicated interactive test desktop. Do not run against an active user's desktop. WGC availability and physical display refresh impose real capture-rate limits; report measured source / paint FPS separately rather than treating a 60 FPS cap as a promise.
