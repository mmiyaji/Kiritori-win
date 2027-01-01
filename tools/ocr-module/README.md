# Optional PaddleOCR preview module

The main WinForms app remains independent of the native OCR runtime. PP-OCRv6 Small is a separate x64 Native AOT process with CPU-only ONNX inference (two threads), private stdin/stdout pipes, no temporary screenshot file, no requests to external services, bounded PNG input and JSON output. The default Windows OCR and its language options are unchanged. In Settings → Extensions, choose Install (or import the pinned ZIP offline); in the History item context menu select “Run with PaddleOCR”. This is an explicit alternative, not a silent generative text correction.

## Preview package inputs

Build with MSVC and .NET SDK 10.0.116 / Native AOT runtime 10.0.16 (Windows x64). The NuGet graph is pinned in packages.lock.json. RapidOcrNet 4.2.0, ONNX Runtime 1.29.0, SkiaSharp 3.119.1, Clipper2 2.0.0.

    dotnet restore -r win-x64 -p:PublishAot=true --locked-mode
    dotnet publish -c Release -r win-x64 --no-restore -p:PublishAot=true -p:StripSymbols=true -o <new-staging-directory>

Use only these runtime payload files: Kiritori.Ocr.Worker.exe, onnxruntime.dll, onnxruntime_providers_shared.dll, libSkiaSharp.dll. Do not distribute the PDB, static import libraries, unused v5 detection/Latin models or unselected variants.

Model files from RapidOCR official registry:
https://github.com/RapidAI/RapidOCR/blob/main/python/rapidocr/default_models.yaml
https://www.modelscope.cn/models/RapidAI/RapidOCR/resolve/v3.10.0/

| Path inside module | Upstream path | SHA-256 |
| --- | --- | --- |
| models/v5/ch_PP-LCNet_x0_25_textline_ori_cls_mobile.onnx | RapidOcrNet 4.2.0 packaged model | 54379ae5174d026780215fc748a7f31910dee36818e63d49e17dc598ecc82df7 |
| models/v6/PP-OCRv6_det_small.onnx | onnx/PP-OCRv6/det/PP-OCRv6_det_small.onnx | 090f04abcd9d9a7498bc4ebf677e4cb9bdce1fe4197ddb7e529f1ef44e1ff94f |
| models/v6/PP-OCRv6_rec_small.onnx | onnx/PP-OCRv6/rec/PP-OCRv6_rec_small.onnx | 6f327246b50388f3c176ae304bd95767ea6dc0c9ae92153ef8cbe210b3c14884 |
| models/v6/ppocrv6_small_dict.txt | paddle/PP-OCRv6/rec/PP-OCRv6_rec_small/ppocrv6_dict.txt | b5f2bfe2bdd9448429e3e82b51c789775d9b42f2403d082b00662eb77e401c5d |

Use exact source paths and file inventory in Kiritori/Services/Ocr/OcrModulePin.json. Include licenses/notices for the models, RapidOcrNet, ONNX Runtime, SkiaSharp, Clipper2 and .NET AOT. Package hash is a compiled-in trust anchor; do not accept user-supplied hashes, PATH executables, arbitrary scripts, or a remote manifest. Build artifacts must be reviewed, and changing the pin requires rebuilding the main app. A new preview package must have a new package revision. No startup download. Explicit Install is supported only against the version-pinned publication URL below.

Preview1 local candidate: ZIP 40,074,253 bytes, installed files 63,799,150 bytes, SHA256 6c2e79255dff5eba0078e5041456f0a549aee994f115322818ef66aa65f6fef9. Build program intentionally ignores the legacy language selection for explicit PaddleOCR because this model recognizes mixed scripts; it does not assert an image language. Line geometry is not equivalent to word boxes, so the module does not expose fake per-word selections.

## Validation

Synthetic 960×210 mixed Japanese/English UI rows, 11/13/17/21px, light/dark. Native Windows default is much faster but produced more substitutions on this fixture. V5 mobile was faster than V6 Small, but misread the ampersand in the URL in all eight fixtures. V6 Small with short-side cap 320 read the URL correctly on all eight, but still made errors (including real backslash/yen ambiguity, kana and missing spaces); do not silently fix or claim exact copy. V6 Tiny is not supported for Japanese by the RapidOCR model route registry. Tesseract Fast 5.2.0 wrapper is benchmark-only, not included. No LLM or cloud dependency.

The optional module is a preview, not yet a published or store-reviewed package. Gates: expand larger and real screenshot corpus, language-specific typography, vertical text, columns/code, module license review, long-run GPU/CPU concurrent load, native vulnerability and clean-machine checks, signed public asset publishing. Do not infer absolute accuracy from this small corpus.

Measured synthetic character-error rate (whitespace excluded, 8 images, 5 lines each; Japanese Windows recognizer, Tesseract jpn+eng). Independent line/space/layout quality still matters, so these values are only a quick screening result.

| Engine | Character error rate | Median recognition | Exact URL |
| --- | ---: | ---: | ---: |
| Windows OCR | 18.15% | 50 ms | 0/8 |
| Tesseract Fast | 13.99% | 122 ms | 1/8 |
| PP-OCRv5 mobile | 5.26% | 214 ms | 0/8 |
| PP-OCRv6 Small (320/2048) | 3.57% | 498 ms | 8/8 |

Times exclude model initialization/worker startup except the first Windows sample; the actual native AOT separate process and file-pin checking took ~0.99s for the 17px light fixture on Vash. The 8 fixtures are not an exhaustive benchmark. The test program explicitly measured Tesseract GetText(), which performs recognition lazily.

To package the verified staging folder reproducibly:
    python package.py <payload> <new.zip> --version 1.0.0-preview.1

It emits the archive and a proposed pin next to it, not into the app. It reproduced preview1's exact archive digest using the original staged files.

## User-initiated release download (prepared; unpublished)

Release tag: ocr-paddle-v1.0.0-preview.1

Asset: Kiritori-OCR-PP-OCRv6-Small-preview1-win-x64.zip

Exact size: 40074253 bytes

SHA-256: 6c2e79255dff5eba0078e5041456f0a549aee994f115322818ef66aa65f6fef9

Expected HTTPS endpoint: https://github.com/mmiyaji/Kiritori-win/releases/download/ocr-paddle-v1.0.0-preview.1/Kiritori-OCR-PP-OCRv6-Small-preview1-win-x64.zip

The application pins tag, asset, size, archive SHA and every extracted file. Install confirms size/source, streams through the shared FFmpeg release downloader with approved HTTPS redirect hosts and bounded bytes/deadline, reports progress, verifies, extracts and activates atomically. Cancellation before activation or failed verification retains the prior installation and removes owned staging/partial archive. Offline ZIP import remains. No download at startup. This endpoint is intentionally not published; 404 means the preview asset is unavailable, not a reason to fetch arbitrary URLs. Only publish after authorization and release/license review, then verify downloaded bytes, actual install, cancel/reinstall and independent clean-machine runtime. Never change an already published asset without a new version and pin.

## Version upgrades and old files

The module version is independent from Kiritori CalVer. Use a strictly newer semantic package version (preview.N is ordered before its final version). After building a new exact ZIP and pin, run python tools/promote-ocr-pin.py paddle NEW_PIN_JSON EXACT_ZIP. The initial preview1 filename is grandfathered; later assets use the full module version before -win-x64.zip. The tool verifies archive and all file hashes and retains each previous pin under Services/Ocr/History. Do not hand-replace the active pin or publish a changed ZIP at an existing tag. The current app shows Update when it finds a known older generation. Only after a verified new installation commits are exactly verified historical directories retired and removed; explicit uninstall also removes verified old packages. Unknown/altered/locked folders are retained safely (owned partially deleted retired generations can be retried). No cleanup runs on app startup, so a failed application update can still restore the old binary and use its old module.
