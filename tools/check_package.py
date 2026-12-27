"""Is a finished package what it says? python check_package.py <x.nupkg> [--repo <its git folder>]: every DLL of the package's own name must carry the package's version, and with --repo the commit that is checked out, with nothing uncommitted.
(2026-12-24: a version given as -p:Version= went to the referenced project too, and a DLL built before it was packed as it was. Found by Anakin and Geordi.)"""
import hashlib, re, subprocess, sys, zipfile
pkg = sys.argv[1]; repo = sys.argv[sys.argv.index('--repo') + 1] if '--repo' in sys.argv else None; z = zipfile.ZipFile(pkg); spec = z.read(next(n for n in z.namelist() if n.endswith('.nuspec'))).decode('utf-8-sig')
name, version = re.search(r'<id>(.*?)</id>', spec)[1], re.search(r'<version>(.*?)</version>', spec)[1]; commit = (re.search(r'commit="(\w+)"', spec) or [None, None])[1]; bad = []
def said(b):
    k = 'ProductVersion'.encode('utf-16-le'); i = b.rfind(k); s = b[i + len(k):i + len(k) + 400].decode('utf-16-le', 'ignore').lstrip('\0'); return s.split('\0')[0]
dlls = [n for n in z.namelist() if n.lower().endswith('/' + name.lower() + '.dll')]
if not dlls: bad.append('no DLL of its own name')
for n in dlls:
    v = said(z.read(n)); own, _, at = v.partition('+'); print(f'  {n}: {v}')
    if own != version: bad.append(f'{n} says {own}')
    if commit and at and not commit.startswith(at) and not at.startswith(commit): bad.append(f'{n} was built from {at[:8]}, the package names {commit[:8]}')
for other, wants in set(re.findall(r'<dependency id="(SpawnDev[^"]*)" version="([^"]*)"', spec)):      # the same mistake, seen from the other side: 2026-12-27 a package wanted a SpawnDev.PatchStreams of its own version
    print(f'  needs {other} {wants}')
    if wants == version: bad.append(f'it wants {other} {wants}: is that its own version, given with -p:Version=?')
icon = (re.search(r'<icon>(.*?)</icon>', spec) or [None, None])[1]; pic = hashlib.sha256(z.read(icon.replace('\\', '/'))).hexdigest()[:12] if icon else 'none'
if pic != 'f3ee4b27be5f': bad.append(f'the icon is {pic}, SpawnDev\'s current one is f3ee4b27be5f')
if repo:
    git = lambda *a: subprocess.run(['git', '-C', repo, *a], capture_output=True, text=True).stdout.strip(); head = git('rev-parse', 'HEAD')
    if commit != head: bad.append(f'the package names commit {str(commit)[:8]}, checked out is {head[:8]}')
    if git('status', '--porcelain', '-uno'): bad.append('there are uncommitted changes')
print(f'{name} {version}:', 'NOT RIGHT: ' + '; '.join(bad) if bad else 'right'); sys.exit(1 if bad else 0)
