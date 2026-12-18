"""Local review only. Report locations and counts, never print matched data."""
from pathlib import Path
from collections import Counter
import subprocess as sp
import re,sys,zipfile

def git(*args):
    return sp.check_output(["git",*args])
patterns = {
 "user-path": rb"(?i)[a-z]:[\\/]+(?:users|documents and settings)[\\/]+(?!public[\\/]|default[\\/])[^\\/\s]+",
 "local-data": rb"(?i)[a-z]:[\\/]+openAiProjects[\\/]|testData[\\/]+[^\s]*\.pdf",
 "identifier": rb"(?<![A-Za-z0-9])[A-Z][12][0-9]{8}(?![A-Za-z0-9])",
 "private-key": rb"-----BEGIN (?:[A-Z0-9 ]+ )?PRIVATE KEY-----",
 "token": rb"(?:gh[pousr]_[a-zA-Z0-9]{30,}|github_pat_\w{35,}|AKIA[0-9A-Z]{16}|AIza[0-9A-Za-z_-]{35}|\bsk-[\w-]{28,})",
 "credential": rb"""(?i)(?:api[_-]?key|password|secret|access[_-]?token)\s*[:=]\s*['"][^'"\r\n]{8,}['"]|https?://[^/\s:@]+:[^/\s@]+@""",
}
rules={k:re.compile(v) for k,v in patterns.items()}
disallowed=re.compile(r'(?i)(^|/)(?:\.git|tmp|testdata|output|BlinkView-current|\.env|.*\.(?:pfx|p12|pem|dmp|log|bak|ini|dat|pdf|cbz))(/|$)')
def scan(path,data,report):
    if disallowed.search(path) and path not in ('BlinkView/links.ini','links.ini'):
        report('unexpected-path')
    if path in ('BlinkView/links.ini','links.ini') and any(s.strip() and not s.lstrip().startswith(b'#') for s in data.splitlines()):
        report('custom-links')
    # Eight bullets are the password list's display mask.
    data=data.replace((':"'+'•'*8+'"').encode(),b'')
    if b'\x00' in data[:8192]:
        # Extract individual ASCII and UTF-16LE strings without joining NUL-separated resources.
        ascii_strings=re.findall(rb'[ -~]{8,}',data)
        utf16_strings=re.findall(rb'(?:[ -~]\x00){8,}',data)
        data=b'\n'.join(ascii_strings+[s[::2] for s in utf16_strings])
    for name,rule in rules.items():
        if rule.search(data) or rule.search(path.encode()):
            report(name)
def archive(file):
    issues=[]
    with zipfile.ZipFile(file) as z:
        paths=set()
        for i in z.infolist():
            if i.is_dir():continue
            name=i.filename
            if name.casefold() in paths or '..' in name.split('/') or name.startswith('/') or ':' in name or '\\' in name:
                raise ValueError("duplicate or invalid path")
            paths.add(name.casefold())
            if name.startswith('BlinkView/'):name=name[len('BlinkView/'):]
            scan(name,z.read(i),lambda reason:issues.append((reason,name)))
    print(Path(file).name,len(paths),'files',len(issues),'review flags')
    for reason,path in issues:print(reason,path)
    return not issues
def history():
    current=set(git('ls-tree','-r','--format=%(objectname)','HEAD').splitlines())
    objs={line.split(b' ',1)[0]:line.partition(b' ')[2].decode('utf-8','replace') for line in git('-c','core.quotePath=false','rev-list','--objects','--all').splitlines()}
    p=sp.Popen(['git','cat-file','--batch'],stdin=sp.PIPE,stdout=sp.PIPE)
    counts=Counter()
    hits=Counter()
    review=set()
    locations=Counter()
    for oid,path in objs.items():
        p.stdin.write(oid+b'\n')
        p.stdin.flush()
        _,kind,size=p.stdout.readline().split()
        data=p.stdout.read(int(size))
        assert p.stdout.read(1)==b'\n'
        counts[kind.decode()]+=1
        if kind==b'tree':continue
        if kind==b'blob' and b'\x00' in data[:8192]:counts['binary']+=1
        def flag(reason):
            hits[reason]+=1
            locations[(reason,path if path else kind.decode())]+=1
            if oid in current:review.add((reason,path))
        scan(path,data,flag)
    p.stdin.close()
    assert p.wait()==0
    print(dict(counts),'author/committer email count',len(set(git('log','--all','--format=%ae%n%ce').splitlines())))
    print('all refs, unique objects per category',dict(hits),'HEAD flags',len(review))
    for (reason,path),n in locations.most_common(20):print(reason,n,path)
if __name__=='__main__':
    if len(sys.argv)==1:history()
    else:sys.exit(int(not all([archive(x) for x in sys.argv[1:]])))
