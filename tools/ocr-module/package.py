"""Pack a reviewed local payload; do not update application trust anchors automatically."""
import argparse
import hashlib
import json
import pathlib
import zipfile

REQUIRED = {
    "Kiritori.Ocr.Worker.exe", "onnxruntime.dll", "onnxruntime_providers_shared.dll", "libSkiaSharp.dll",
    "licenses/Apache-2.0.txt", "licenses/Clipper2-LICENSE.txt", "licenses/DotNet-LICENSE.TXT",
    "licenses/DotNet-THIRD-PARTY-NOTICES.TXT", "licenses/NOTICE.txt",
    "licenses/ONNX-LICENSE.txt", "licenses/ONNX-ThirdPartyNotices.txt",
    "licenses/RapidOcrNet-NOTICE.md", "licenses/SkiaSharp-LICENSE.txt",
}
MODELS = {
    "models/v5/ch_PP-LCNet_x0_25_textline_ori_cls_mobile.onnx": "54379ae5174d026780215fc748a7f31910dee36818e63d49e17dc598ecc82df7",
    "models/v6/PP-OCRv6_det_small.onnx": "090f04abcd9d9a7498bc4ebf677e4cb9bdce1fe4197ddb7e529f1ef44e1ff94f",
    "models/v6/PP-OCRv6_rec_small.onnx": "6f327246b50388f3c176ae304bd95767ea6dc0c9ae92153ef8cbe210b3c14884",
    "models/v6/ppocrv6_small_dict.txt": "b5f2bfe2bdd9448429e3e82b51c789775d9b42f2403d082b00662eb77e401c5d",
}


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("payload", type=pathlib.Path)
    parser.add_argument("archive", type=pathlib.Path)
    parser.add_argument("--version", required=True)
    args = parser.parse_args()
    root = args.payload.resolve(strict=True)
    actual = {p.relative_to(root).as_posix() for p in root.rglob("*") if p.is_file()}
    expected = REQUIRED | set(MODELS)
    if actual != expected:
        raise ValueError(f"Payload inventory mismatch: extra={actual - expected}; missing={expected - actual}")
    contents = {}
    for name in sorted(expected):
        file = root / name
        if file.resolve(strict=True) != file or file.is_symlink():
            raise ValueError("Linked payload file rejected")
        data = file.read_bytes()
        digest = hashlib.sha256(data).hexdigest()
        if name in MODELS and digest != MODELS[name]:
            raise ValueError(f"Model checksum mismatch: {name}")
        if not data:
            raise ValueError(f"Empty payload: {name}")
        contents[name] = (data, digest)
    if args.archive.exists() or args.archive.with_suffix(".pin.json").exists():
        raise FileExistsError("Use a new output path")
    with zipfile.ZipFile(args.archive, "x", zipfile.ZIP_DEFLATED, compresslevel=6) as archive:
        for name, (data, _) in contents.items():
            item = zipfile.ZipInfo(name, (2026, 12, 31, 0, 0, 0))
            item.compress_type = zipfile.ZIP_DEFLATED
            archive.writestr(item, data)
    data = args.archive.read_bytes()
    manifest = {"version": args.version, "protocol": 1,
                "archiveSha256": hashlib.sha256(data).hexdigest(), "archiveSize": len(data),
                "files": [{"name": name, "size": len(data), "sha256": digest}
                          for name, (data, digest) in contents.items()]}
    args.archive.with_suffix(".pin.json").write_text(json.dumps(manifest, indent=2) + "\n", encoding="utf-8")
    print(manifest["archiveSha256"])


if __name__ == "__main__":
    main()
