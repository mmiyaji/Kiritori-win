from pathlib import Path
import hashlib, json, zipfile, shutil, subprocess, os
r=Path(__file__).resolve().parent
out=r/'release-candidate';out.mkdir(exist_ok=True)
base='ffmpeg-9.1.0-r1'
release_url='https://github.com/mmiyaji/Kiritori-win/releases/download/ffmpeg-9.1.0-r1/'
def sha(path):return hashlib.sha256(path.read_bytes()).hexdigest().upper()
def pack(payload,name):
    z=out/name
    with zipfile.ZipFile(z,'w',compression=zipfile.ZIP_DEFLATED,compresslevel=9) as f:
        for n in ('ffmpeg.exe','LICENSE.txt'):
            info=zipfile.ZipInfo(n,(2026,11,20,0,0,0));info.compress_type=zipfile.ZIP_DEFLATED;info.external_attr=0o100644 << 16
            f.writestr(info,(payload/n).read_bytes(),compress_type=zipfile.ZIP_DEFLATED,compresslevel=9)
    return {'url':release_url+name,'sha256':sha(z),'size':z.stat().st_size,'files':{n:{'size':(payload/n).stat().st_size,'sha256':sha(payload/n)} for n in ('ffmpeg.exe','LICENSE.txt')}}
prod=pack(r/'payload-production',base+'-win-x64.zip')
ver=pack(r/'payload',base+'-verifier-win-x64.zip')
# Validate generated production component set before recording it.
components={}
for f in ['config.h','config_components.h']:
    for ln in (r/'build-production/ffmpeg-9.1'/f).read_text().splitlines():
        sp=ln.split()
        if len(sp)==3 and sp[0]=='#define' and sp[1].startswith('CONFIG_') and sp[2] in {'0','1'}: components[sp[1]]=int(sp[2])
for key in ('CONFIG_NETWORK','CONFIG_AVDEVICE','CONFIG_MOV_DEMUXER','CONFIG_H264_DECODER','CONFIG_GIF_DECODER','CONFIG_HTTP_PROTOCOL','CONFIG_TCP_PROTOCOL','CONFIG_WHISPER_FILTER'):
    assert components.get(key,0)==0,key
for key in ('CONFIG_RAWVIDEO_DEMUXER','CONFIG_RAWVIDEO_DECODER','CONFIG_LIBX264_ENCODER','CONFIG_GIF_ENCODER','CONFIG_MP4_MUXER','CONFIG_GIF_MUXER','CONFIG_FILE_PROTOCOL','CONFIG_PIPE_PROTOCOL'):
    assert components.get(key)==1,key
for suffix,expect in [('_PROTOCOL',{'CONFIG_FILE_PROTOCOL','CONFIG_PIPE_PROTOCOL'}),('_DEMUXER',{'CONFIG_RAWVIDEO_DEMUXER'}),('_DECODER',{'CONFIG_RAWVIDEO_DECODER'}),('_ENCODER',{'CONFIG_LIBX264_ENCODER','CONFIG_GIF_ENCODER'})]:
    actual={k for k,v in components.items() if v==1 and k.endswith(suffix) and k != 'CONFIG_FRAME_THREAD_ENCODER'}
    assert actual==expect,(suffix,actual,expect)
(r/'production-enabled-components.json').write_text(json.dumps({k:v for k,v in components.items() if v==1 or k=='CONFIG_NETWORK'},indent=2)+'\n')
objdump=r/'toolchain/usr/bin/x86_64-w64-mingw32-objdump'
pe=subprocess.check_output([objdump,'-p',r/'payload-production/ffmpeg.exe'],text=True)
pe_lines='\n'.join(l for l in pe.splitlines() if any(k in l for k in ('DllCharacteristics','DLL Name','HIGH_ENTROPY_VA','DYNAMIC_BASE','NX_COMPAT')))+'\n'
for flag in ('DYNAMIC_BASE','NX_COMPAT','HIGH_ENTROPY_VA'):assert flag in pe_lines
(r/'production-pe-proof.txt').write_text(pe_lines)
(r/'binary-build-receipt.json').write_text(json.dumps({'production':prod,'verifier':ver,'productionPolicy':{'network':False,'protocols':['file','pipe'],'demuxers':['rawvideo'],'decoders':['rawvideo'],'encoders':['libx264','gif']}},indent=2)+'\n')
# Source bundle is exact source, recipes, input locks, public licenses and build receipts; no .git or keys of the user.
kit=r/'source-kit'
if kit.exists(): raise SystemExit('source-kit already exists; preserve previous proof')
(kit/'sources').mkdir(parents=True)
for n in ('ffmpeg-9.1.tar.xz','ffmpeg-9.1.tar.xz.asc','ffmpeg-devel.asc','x264-0480cb05fa188d37ae87e8f4fd8f1aea3711f7ee.tar.xz','ffmpeg-9.1.signature.txt'):
    shutil.copy2(r/'sources'/n,kit/'sources'/n)
for n in ('BUILD.md','build-minimal.sh','build-diagnostic-original.sh','prepare-toolchain.sh','verify-sources.sh','sources.lock.json','toolchain-debs.sha256','toolchain-source-metadata.txt','production-enabled-components.json','production-pe-proof.txt','diagnostic-enabled-components.txt','diagnostic-pe-proof.txt','binary-build-receipt.json'):
    shutil.copy2(r/n,kit/n)
shutil.copytree(r/'licenses',kit/'licenses')
shutil.copy2(r/'apt/lists/deb.debian.org_debian_dists_trixie_InRelease',kit/'debian-trixie-InRelease')
source=out/(base+'-source.tar.xz')
subprocess.run(['tar','--sort=name','--mtime=@1795133900','--owner=0','--group=0','--numeric-owner','-cJf',source,'-C',kit,'.'],check=True)
src={'url':release_url+source.name,'sha256':sha(source),'size':source.stat().st_size}
manifest={'id':'ffmpeg','displayName':'FFmpeg (Kiritori)','version':'9.1.0','kind':'tool','download':{k:prod[k] for k in ('url','sha256','size')},'install':{'targetDir':'bin/ffmpeg','files':['ffmpeg.exe','LICENSE.txt'],'fileSha256':{n:v['sha256'] for n,v in prod['files'].items()},'fileSizes':{n:v['size'] for n,v in prod['files'].items()}},'description':'Minimal Windows x64 MP4/GIF recording tool built from verified upstream source. Local raw video only; network disabled.','requires':{'osMin':'10.0.17763','appMin':'1.8.0','architecture':'x64','encoders':['libx264','gif'],'networkDisabled':True,'protocols':['file','pipe'],'demuxers':['rawvideo'],'decoders':['rawvideo']},'upstreamBuild':'9.1','packageRevision':1,'license':'GPL-3.0-or-later','source':src,'verification':{'download':{k:ver[k] for k in ('url','sha256','size')},'fileSha256':{n:v['sha256'] for n,v in ver['files'].items()},'fileSizes':{n:v['size'] for n,v in ver['files'].items()}}}
(out/'ffmpeg-candidate.json').write_text(json.dumps(manifest,indent=2)+'\n')
with open(out/'SHA256SUMS.txt','w') as f:
    for p in sorted(out.glob('*.zip'))+[source,out/'ffmpeg-candidate.json']:f.write(f'{sha(p)}  {p.name}\n')
print(json.dumps({'production':prod,'verifier':ver,'source':src},indent=2));print(pe_lines)
