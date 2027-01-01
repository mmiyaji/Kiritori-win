"""Promote a verified OCR package pin, preserving older embedded pins for safe cleanup.
No network, no release publication, no arbitrary install paths.
Usage: python tools/promote-ocr-pin.py paddle|glm NEW_PIN_JSON EXACT_ZIP
"""
from pathlib import Path, PurePosixPath
import argparse, hashlib, json, re, zipfile

PATTERN = re.compile(r"(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)(?:-preview\.([1-9]\d*))?\Z", re.ASCII)
SHA = re.compile(r"[a-fA-F0-9]{64}\Z")
PREFIXES = {"paddle": "Kiritori-OCR-PP-OCRv6-Small-", "glm": "Kiritori-GLM-OCR-Q8-"}
PINS = {"paddle": "OcrModulePin.json", "glm": "GlmOcrModulePin.json"}

def order(v):
    m = PATTERN.fullmatch(v)
    if m is None or len(v)>64: raise ValueError("Noncanonical version")
    fields=tuple(map(int, m.groups()[:3]))
    preview=int(m.group(4)) if m.group(4) is not None else None
    if any(n>2147483647 for n in fields) or (preview is not None and preview>2147483647):
        raise ValueError("Version component overflow")
    return (*fields, preview is None, preview or 0)

def digest(path):
    with path.open("rb") as f: return hashlib.file_digest(f,"sha256").hexdigest()

def verify(pin, archive, engine):
    v=pin["version"]
    order(v)
    token="preview1" if v=="1.0.0-preview.1" else v
    if archive.name != PREFIXES[engine]+token+"-win-x64.zip":
        raise ValueError("Versioned ZIP name mismatch")
    if pin["protocol"]!=1 or pin["archiveSize"]!=archive.stat().st_size or not SHA.fullmatch(pin["archiveSha256"]) or digest(archive).lower()!=pin["archiveSha256"].lower():
        raise ValueError("Pinned archive identity mismatch")
    manifest={}
    for f in pin["files"]:
        name=f["name"]; p=PurePosixPath(name)
        if p.is_absolute() or any(x in {"",".",".."} for x in name.split("/")) or "\\" in name or ":" in name or f["size"]<=0 or not SHA.fullmatch(f["sha256"]) or name.lower() in (k.lower() for k in manifest):
            raise ValueError("Invalid pinned entry")
        manifest[name]=f
    with zipfile.ZipFile(archive) as z:
        if len(z.infolist())!=len(manifest) or set(z.namelist())!=set(manifest):
            raise ValueError("Archive entries do not match pin")
        for info in z.infolist():
            f=manifest[info.filename]
            if info.file_size!=f["size"]: raise ValueError("Wrong entry size")
            with z.open(info) as entry:
                if hashlib.file_digest(entry,"sha256").hexdigest().lower()!=f["sha256"].lower():
                    raise ValueError("Wrong entry digest")

def promote(root, engine, pin_path, archive):
    source=root/PINS[engine]
    previous=json.loads(source.read_text(encoding="utf-8-sig"))
    new=json.loads(pin_path.read_text(encoding="utf-8-sig"))
    verify(new,archive,engine)
    if new==previous:
        print("Pin unchanged; nothing to promote"); return
    if order(new["version"])<=order(previous["version"]):
        raise ValueError("Any changed package requires a strictly newer version")
    history=root/"History"/engine
    history.mkdir(parents=True,exist_ok=True)
    # Preserve the exact earlier pin before replacing it. No installed files
    # are touched. Keep a copy of the new pin too for future version promotion.
    for pin in (previous,new):
        if not SHA.fullmatch(pin["archiveSha256"]): raise ValueError("Invalid history digest")
        dest=history/(pin["archiveSha256"].lower()+".json")
        if dest.exists():
            if json.loads(dest.read_text(encoding="utf-8-sig"))!=pin: raise ValueError("Conflicting history pin")
        else:
            with dest.open("x",encoding="utf-8") as f: json.dump(pin,f,indent=2);f.write("\n")
    stage=source.with_suffix(".json.promote")
    with stage.open("x",encoding="utf-8") as f: json.dump(new,f,indent=2);f.write("\n")
    stage.replace(source)
    print("Promoted",engine,new["version"],"without publishing")

if __name__=="__main__":
    ap=argparse.ArgumentParser()
    ap.add_argument("engine",choices=PINS);ap.add_argument("pin",type=Path);ap.add_argument("archive",type=Path)
    a=ap.parse_args()
    promote(Path(__file__).resolve().parents[1]/"Kiritori"/"Services"/"Ocr",a.engine,a.pin,a.archive)
