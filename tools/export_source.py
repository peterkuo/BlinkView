"""Build a history-free public source ZIP from reviewed tracked paths only."""
from pathlib import Path
import argparse
import stat
import zipfile
from audit_release import git, archive

def export(output, tree):
    root=git("rev-parse","--verify",tree+"^{tree}").decode().strip()
    entries={}
    for row in git("ls-tree","-rz",root).split(b"\0"):
        if not row:continue
        meta,path=row.split(b"\t",1)
        entries[path.decode()]=meta.split()
    names=git("show",root+":tools/public_files.txt").decode("utf-8-sig").splitlines()
    if not names or len(names)!=len(set(n.casefold() for n in names)):
        raise ValueError("empty or duplicate manifest")
    for required in ("BlinkView/TestSmoke.cmd", "tools/test_smoke.ps1", "tools/Review1470/Smoke.cs",
                     "tools/ReaderDesktop.cs", "BlinkView/Restore-Nvidia.ps1", "BlinkView/NVIDIA-COMPONENTS.json",
                     "BlinkView/licenses/NVIDIA-CUDA-12.9.1.txt"):
        if required not in names:
            raise ValueError("missing build input: "+required)
    for name in names:
        leaf = name.replace("\\", "/").rsplit("/", 1)[-1].lower()
        if leaf.endswith(".dll") and leaf.startswith(("nv", "cudart", "cublas", "cufft", "cusparse")):
            raise ValueError("NVIDIA DLLs cannot be included in public source: "+name)
        if entries[name][0] not in (b"100644",b"100755"):
            raise ValueError("unexpected file mode: "+name)
    import subprocess
    with subprocess.Popen(["git","cat-file","--batch"],stdin=subprocess.PIPE,stdout=subprocess.PIPE) as proc:
        with zipfile.ZipFile(output,"x") as dest:
            for name in names:
                oid=entries[name][2]
                proc.stdin.write(oid+b"\n")
                proc.stdin.flush()
                obj,kind,size=proc.stdout.readline().split()
                data=proc.stdout.read(int(size))
                if obj!=oid or kind!=b"blob" or len(data)!=int(size) or proc.stdout.read(1)!=b"\n":
                    raise ValueError("invalid Git blob")
                item=zipfile.ZipInfo(name)
                item.create_system=3
                item.external_attr=(stat.S_IFREG|0o644)<<16
                dest.writestr(item,data,compress_type=zipfile.ZIP_DEFLATED)
        proc.stdin.close()
        if proc.wait():raise RuntimeError("git cat-file failed")
    if not archive(output):raise SystemExit("Do not distribute this snapshot. Review the flags.")
    print("Verified source from tree",root)
if __name__=="__main__":
    p=argparse.ArgumentParser()
    p.add_argument("output",type=Path)
    p.add_argument("--tree",default="HEAD")
    args=p.parse_args()
    export(args.output,args.tree)
