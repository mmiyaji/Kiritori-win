"""Produce an exact pinned offline GLM-OCR preview ZIP, only from verified upstream assets."""
import hashlib, json, pathlib, sys, zipfile, shutil, re
src=pathlib.Path(sys.argv[1]); out=pathlib.Path(sys.argv[2]); pin=pathlib.Path(sys.argv[3])
version=sys.argv[4] if len(sys.argv)>4 else "1.0.0-preview.2"
if out.exists() or pin.exists(): raise FileExistsError("Choose new output ZIP and pin paths")
if not re.fullmatch(r"(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)(?:-preview\.([1-9][0-9]*))?",version):raise ValueError("Invalid package version")
def digest(p):
    with p.open("rb") as f: return hashlib.file_digest(f,"sha256").hexdigest()
expected={
"llama-vulkan.zip":"d63358389797f32ee21f137f131d933cbb24a2b3dfc6536dcbc1e5b08a830ff3",
"GLM-OCR-Q8_0.gguf":"45bc244a6446aff850521dc41f18bc8d7105ad5f0c2c8c28af04e7cc4f4d50b1",
"mmproj-GLM-OCR-Q8_0.gguf":"9c4b58e33e316ed142eb5dcb41abec3844d3e6e5dc361ffb782c3fa9d175141f",
"GLM-OCR-LICENSE":"7cfe2db2477ee1e98b57ea1d8655aa8c39416022bab61aa4303e09af05495797",
"GLM-OCR-model-card.md":"172334449c3df98650bc9a42781c254c64c9d466b440e2ca8ce31f99829212b2",
"llama-LICENSE":"94f29bbed6a22c35b992c5c6ebf0e7c92f13b836b90f36f461c9cf2f0f1d010d",
}
for name, sha in expected.items():
    if digest(src/name)!=sha: raise ValueError("Unexpected source: "+name)
runtime=src/"module-runtime"
runtime.mkdir(exist_ok=True)
extracted=set()
with zipfile.ZipFile(src/"llama-vulkan.zip") as z:
    allowed={"ggml-base.dll","ggml.dll","ggml-vulkan.dll","libomp.dll","llama-common.dll","llama.dll","mtmd.dll","llama-server.exe","llama-server-impl.dll","LICENSE-LLVM-OpenMP"}
    for n in z.namelist():
        name=pathlib.PurePosixPath(n).name
        if name in allowed or (name.startswith("ggml-cpu-") and name.endswith(".dll")):
            if name in extracted: raise ValueError("Duplicate runtime file: "+name)
            extracted.add(name)
            with z.open(n) as a,(runtime/name).open("wb") as b:shutil.copyfileobj(a,b)
    if not allowed.issubset(extracted): raise ValueError("Missing runtime file")
files={name:runtime/name for name in extracted if name!="LICENSE-LLVM-OpenMP"}
files["licenses/LLVM-OpenMP.txt"]=runtime/"LICENSE-LLVM-OpenMP"
files.update({f"models/{n}":src/n for n in expected if n.endswith(".gguf")})
files.update({"licenses/GLM-OCR-SDK-Apache-2.0.txt":src/"GLM-OCR-LICENSE","licenses/GLM-OCR-model-card.md":src/"GLM-OCR-model-card.md","licenses/llama.cpp-MIT.txt":src/"llama-LICENSE"})
if version!="1.0.0-preview.1":
    notice_root=pathlib.Path(__file__).resolve().parent/"notices"
    notice_expected={
        "GLM-OCR-GGUF-model-card.md":"1cc36c11b1123837af16a1ba3a45d1fee170f581859df125eec7390a90475fac",
        "GLM-OCR-model-MIT.txt":"b05785f9f18e6716bab63424b11454513b9943a222595b70411009202fc592b5",
        "GLM-OCR-model-NOTICE.txt":"7b4f4a8beee8edcfbd583ca70e55625dae99e9244a6470c5f4abb481f4a09912",
    }
    for name, sha in notice_expected.items():
        p=notice_root/name
        if digest(p)!=sha: raise ValueError("Unexpected notice: "+name)
        files["licenses/"+name]=p
manifest=[]
with zipfile.ZipFile(out,"x",compression=zipfile.ZIP_STORED,allowZip64=True) as z:
    for name,p in sorted(files.items()):
        size=p.stat().st_size; info=zipfile.ZipInfo(name,date_time=(2026,12,31,0,0,0)); info.file_size=size; info.compress_type=zipfile.ZIP_STORED
        with p.open("rb") as a,z.open(info,"w",force_zip64=size>=2**31) as b:shutil.copyfileobj(a,b)
        manifest.append({"name":name,"size":size,"sha256":digest(p)})
with pin.open("x",encoding="utf-8") as f:
    json.dump({"version":version,"protocol":1,"archiveSha256":digest(out),"archiveSize":out.stat().st_size,"files":manifest},f,indent=2);f.write("\n")
print(out.stat().st_size,digest(out))

