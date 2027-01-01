# GLM-OCR optional preview (Win x64)

Kiritori normally uses Windows OCR. PaddleOCR remains the light, higher-accuracy option.
GLM-OCR is an independent optional package for text-only re-recognition from the history
context menu. GPU uses Vulkan; CPU is an explicitly selected slower mode. It is not
automatically selected, downloaded at startup, or substituted for another OCR engine. It is not
included in the portable EXE or Store package.

## Local inference and safety

- An exact, pinned 1.495 GB ZIP contains llama.cpp and the Q8 decoder + vision projector.
  Settings > Additional modules downloads and installs only on explicit Install after size and source confirmation; offline ZIP import remains. Reinstallation preserves the old
  package if verification/promotion fails. Missing, additional, or modified assets fail closed.
- Every request verifies and locks the installed executable, DLLs and model files.
  Launch the local server as a bounded, below-normal priority process under a kill-on-close
  job object. Explicit local model paths, loopback only, random bearer key and owning-PID
  verification; no SDK, cloud mode, model download, proxy or remote URL; logs disabled.
  No temporary screenshot file. 4 MP image cap, 1024 generated-token cap, 120 s local
  request deadline; truncated results are rejected. Do not enable automatic CPU fallback.
- The user sees the transcript before applying or copying it; only explicit Use result
  replaces previous history text. Closing the preview, missing module, errors and stale
  selection retain the existing OCR. No generated word boxes or alignment with another
  engine. Whitespace and punctuation are not guessed/corrected; only CRLF normalization.
- GPU/CPU benchmark (8 synthetic 960x210 light/dark mixed Japanese/English screenshots):
  Q8 1.79% CER excluding spaces, median warm RTX 4060 355.5 ms, i5-13400F 2-thread
  CPU 10087.5 ms. Model-load, digest checks and process lifetime add cold latency.
  Backslash/yen ambiguity, extra blank lines, and Markdown fences on code occurred. A completely blank image generated a horizontal rule in a held-out run; the wrapper now rejects exactly uniform images before inference. This is not exact-copy accuracy
  or a guarantee on arbitrary material. Review warnings are intentionally visible.

## Reproducible package

Use the published upstream files exactly:
- https://github.com/ggml-org/llama.cpp/releases/tag/b13853 (Windows Vulkan x64 archive,
  SHA pinned in package.py).
- https://huggingface.co/ggml-org/GLM-OCR-GGUF/tree/65a42de1148dbed2297e922b5dbc7d9b70c36578
  (decoder and projector, exact hashes in package.py).
- GLM-OCR model card, revision 2e85a62840ccac27daa451df36c736c4636b8628 (states MIT);
  upstream SDK repository license at 0288f96bb9e78cb439883eaa725eeae90bd177c5 (Apache 2.0;
  SDK not used), llama.cpp license at release commit 12994e6f6b5456ad374b9f48846cbfe493cbae04.
  OpenMP notice bundled with runtime. License source hashes are also pinned.
- The exact upstream conversion card documents its source model and conversion tool.
  The complete MIT license and model-specific attribution are included in preview.2;
  the upstream revision has no separate copyright notice or year, so the SPDX template
  is reproduced without inventing an owner/year. The upstream model card remains unchanged.

Place upstream files in the input directory under the exact names listed in package.py.
Run python tools/glm-ocr-module/package.py INPUT_DIR OUTPUT_ZIP PIN_JSON 1.0.0-preview.2 with Python 3.11+.
The repository's notices/ directory contains the exact model attribution, complete SPDX MIT
text and upstream GGUF model card. Their hashes are verified before packaging. To reproduce
the older unpublished package only, pass 1.0.0-preview.1 explicitly; no old ZIP is overwritten.
The produced pin is compiled into the app. No external manifest or user-supplied hashes.
The preview archive is local-only; commercial redistribution, upstream license/notice
inventory, Store acceptance, signed distribution, wider held-out accuracy, and GPU
contention with active capture must be reviewed before any public release.

## User-initiated release download (prepared; unpublished)

Release tag: ocr-glm-v1.0.0-preview.2

Asset: Kiritori-GLM-OCR-Q8-1.0.0-preview.2-win-x64.zip

Exact size: 1495310593 bytes

SHA-256: b23167570c606bdf6c104fe179133cb6b3d3587443d73f00e036865fe958e1b2

Expected HTTPS endpoint: https://github.com/mmiyaji/Kiritori-win/releases/download/ocr-glm-v1.0.0-preview.2/Kiritori-GLM-OCR-Q8-1.0.0-preview.2-win-x64.zip

The application pins tag, asset, size, archive SHA and every extracted file. Install confirms size/source, streams through the shared FFmpeg release downloader with approved HTTPS redirect hosts and bounded bytes/deadline, reports progress, verifies, extracts and activates atomically. Cancellation before activation or failed verification retains the prior installation and removes owned staging/partial archive. Offline ZIP import remains. No download at startup. This endpoint is intentionally not published; 404 means the preview asset is unavailable, not a reason to fetch arbitrary URLs. Only publish after authorization and release/license review, then verify downloaded bytes, actual install, cancel/reinstall and independent clean-machine runtime. Never change an already published asset without a new version and pin.

## Version upgrades and old files

The module version is independent from Kiritori CalVer. Use a strictly newer semantic package version (preview.N is ordered before its final version). After building a new exact ZIP and pin, run python tools/promote-ocr-pin.py glm NEW_PIN_JSON EXACT_ZIP. The initial preview1 filename is grandfathered; later assets use the full module version before -win-x64.zip. The tool verifies archive and all file hashes and retains each previous pin under Services/Ocr/History. Do not hand-replace the active pin or publish a changed ZIP at an existing tag. The current app shows Update when it finds a known older generation. Only after a verified new installation commits are exactly verified historical directories retired and removed; explicit uninstall also removes verified old packages. Unknown/altered/locked folders are retained safely (owned partially deleted retired generations can be retried). No cleanup runs on app startup, so a failed application update can still restore the old binary and use its old module.
