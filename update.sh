#!/usr/bin/env bash
# Apply the newest Cosmos/Gen3 ZIP to the directory from which this script was invoked.
set -euo pipefail
exec python3 - "$@" <<'PY'
import os, re, shutil, stat, sys, tempfile, zipfile
from pathlib import Path

def log(message, status=None, stream=sys.stdout):
    # True-colour orange; bright cyan-blue, red, green and white.
    colours = {'FAIL': '\033[91m', 'WARN': '\033[38;2;255;165;0m', 'PASS': '\033[92m'}
    if stream.isatty() and 'NO_COLOR' not in os.environ:
        prefix = '\033[94m[UPDATE]\033[97m '
        body = colours.get(status, '\033[97m') + ((status + ': ') if status else '') + message
        print(prefix + body + '\033[0m', file=stream, flush=True)
    else:
        print('[UPDATE] ' + ((status + ': ') if status else '') + message, file=stream, flush=True)

def build_gen3(root, logs, iso):
    import hashlib, json, struct, subprocess, time, xml.etree.ElementTree as ET
    from xml.sax.saxutils import escape, quoteattr
    host = ['Cosmos.Build.API','Cosmos.Build.Common','Cosmos.Build.Asm','Cosmos.Build.CC','Cosmos.Build.Ilc','Cosmos.Build.Patcher','Cosmos.Build.Analyzer.Patcher.Package','Cosmos.Patcher','Cosmos.Tools']
    neutral = host + ['Cosmos.Build.Analyzer.Patcher','Cosmos.Build.Analyzer.Patcher.CodeFixes','Cosmos.Kernel.SourceGenerators']
    native = ['Cosmos.Kernel.Native.'+x for x in ['X64','ARM64','MultiArch']]
    independent = ['Cosmos.Kernel.'+x for x in ['Drivers','Debug','Boot.Limine','SourceGenerators','Core.X64','Core.ARM64','HAL.X64','HAL.ARM64']]
    multi = ['Cosmos.Kernel.'+x for x in ['Core','HAL','System','Plugs']] + ['Cosmos.Kernel']
    final = ['Cosmos.Sdk','Cosmos.Build.Templates']
    ids = [p.replace('Cosmos.Build.Analyzer.Patcher.Package','Cosmos.Build.Analyzer.Patcher') for p in host+native+independent+multi+final]
    tools = ['Cosmos.Build.'+x for x in ['Common','Asm','CC','Ilc','Patcher']]
    start = time.monotonic(); logfile = logs/'Update-Build.txt'; logfile.write_text('', encoding='utf-8')
    globalfile = root/'global.json'; cfg = root/'NuGet.Config'; original_global = globalfile.read_bytes(); original_cfg = cfg.read_bytes() if cfg.exists() else None
    dev_cfg = root/'examples/DevKernel/NuGet.Config'; original_dev_cfg = dev_cfg.read_bytes() if dev_cfg.exists() else None
    config = json.loads(original_global.decode('utf-8-sig')); version = config['msbuild-sdks']['Cosmos.Sdk']
    if not re.fullmatch(r'\d+(?:\.\d+){2,3}(?:-[A-Za-z0-9.-]+)?',version): raise ValueError('Invalid Cosmos SDK version')
    artifacts = root/'artifacts/linux'
    feed = artifacts/'package/release'; feed.mkdir(parents=True,exist_ok=True)
    state = artifacts/'updater'; state.mkdir(parents=True,exist_ok=True)
    cache = state/'nuget'; cache.mkdir(exist_ok=True); stamp = state/'packages.json'; staging = state/'package-staging'
    env = dict(os.environ, NUGET_PACKAGES=str(cache), VersionPrefix=version)
    for key in ('Platform','PlatformTarget','RuntimeIdentifier','CosmosArch','TargetArchitecture'): env.pop(key,None)
    def run(args, capture=False):
        if args[0] == 'dotnet' and args[1] in ('build','pack','restore','publish'):
            args = [*args, '-p:ArtifactsPath='+str(artifacts)]
        with logfile.open('a',encoding='utf-8') as f:
            f.write('\n> '+repr(args)+'\n'); f.flush()
            if capture:
                p = subprocess.run(args, cwd=root, env=env, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True)
                f.write(p.stdout)
                if p.returncode: raise RuntimeError(f'{args[0]} exited {p.returncode}; see {logfile}')
                return p.stdout.strip()
            p = subprocess.run(args,cwd=root,env=env,stdout=f,stderr=subprocess.STDOUT)
            if p.returncode: raise RuntimeError(f'{args[0]} exited {p.returncode}; see {logfile}')
    def set_feed(path):
        patterns = ''.join('<package pattern='+quoteattr(x)+'/>' for x in ids)
        cfg.write_text('<?xml version="1.0" encoding="utf-8"?><configuration><packageSources><clear/><add key="local-packages" value='+quoteattr(str(path))+'/><add key="nuget.org" value="https://api.nuget.org/v3/index.json"/></packageSources><packageSourceMapping><clear/><packageSource key="local-packages">'+patterns+'</packageSource><packageSource key="nuget.org"><package pattern="*"/></packageSource></packageSourceMapping></configuration>',encoding='utf-8')
    def clear_local_cache():
        for p in ids:
            d=cache/p.lower()/version.lower()
            if d.exists(): shutil.rmtree(d)
    def project(p): return str(root/'src'/p/(p+'.csproj'))
    def check_packages(path):
        try:
            for p in ids:
                with zipfile.ZipFile(path/f'{p}.{version}.nupkg') as z:
                    if not any(n.endswith('.nuspec') for n in z.namelist()): return False
                    if p in tools:
                        matches=[n for n in z.namelist() if n.startswith('tasks/') and n.endswith('/'+p+'.dll')]
                        if not matches: return False
                        for n in matches:
                            b=z.read(n); pe=struct.unpack_from('<I',b,60)[0]; machine,sections=struct.unpack_from('<HH',b,pe+4); opt=pe+24
                            if b[pe:pe+4]!=b'PE\0\0' or machine!=0x14c or struct.unpack_from('<H',b,opt)[0]!=0x10b: return False
                            cli=struct.unpack_from('<I',b,opt+96+14*8)[0]; sect=opt+struct.unpack_from('<H',b,pe+20)[0]; flags=None
                            for i in range(sections):
                                size,va,rawsize,raw=struct.unpack_from('<IIII',b,sect+i*40+8)
                                if va<=cli<va+max(size,rawsize): flags=struct.unpack_from('<I',b,raw+cli-va+16)[0]; break
                            if flags is None or not flags&1 or flags&0x20002: return False
                    if p in multi:
                        for arch in ('x64','arm64'):
                            for tfm in tfms:
                                if f'runtimes/linux-{arch}/lib/{tfm}/{p}.dll' not in z.namelist(): return False
            return True
        except (OSError,ValueError,zipfile.BadZipFile,struct.error): return False
    # Back up configuration to survive an interrupted process; do not touch global NuGet settings.
    backup=Path(tempfile.mkdtemp(prefix='config-',dir=logs)); (backup/'global.json').write_bytes(original_global)
    if original_cfg is not None: (backup/'NuGet.Config').write_bytes(original_cfg)
    if original_dev_cfg is not None: (backup/'DevKernel.NuGet.Config').write_bytes(original_dev_cfg)
    try:
        sdk=run(['dotnet','--version'],True).splitlines()[-1]
        tfms=re.search(r'<CosmosKernelTargetFrameworks>([^<]+)</CosmosKernelTargetFrameworks>',(root/'Directory.Build.props').read_text(encoding='utf-8-sig')).group(1).split(';')
        required=max(int(re.match(r'net(\d+)',x).group(1)) for x in tfms)
        if int(sdk.split('.')[0])<required:
            candidates=[line.split()[0] for line in run(['dotnet','--list-sdks'],True).splitlines() if re.match(r'^\d+\.\d+\.\d+ ',line) and int(line.split('.')[0])==required]
            if not candidates: raise RuntimeError(f'.NET {required} SDK required; install it and retry')
            sdk=max(candidates,key=lambda x:tuple(map(int,x.split('.')))); config['sdk'].update(version=sdk,rollForward='disable'); globalfile.write_text(json.dumps(config,indent=2)+'\n',encoding='utf-8'); log(f'Using .NET {sdk} temporarily for multi-framework packages.','WARN')
        if not (root/'dotnet/runtime/src/coreclr/tools/Common/Internal/Runtime/MetadataBlob.cs').exists() or not (root/'src/Cosmos.Kernel.Native.MultiArch/ACPI/uacpi/LICENSE').exists():
            log('Checking dependency submodules'); run(['git','submodule','update','--init','--recursive','--depth','1'])
        # Preserve existing source formatting, insert explicit host-only local properties if absent.
        for p in neutral:
            path=Path(project(p)); raw=path.read_bytes(); text=raw.decode('utf-8-sig')
            m=re.search(r'<Project\b[^>]*>',text)
            if not m: raise ValueError(f'Invalid project {path}')
            opening=m.group(); a=re.search(r'TreatAsLocalProperty="([^"]*)"',opening)
            props=(a.group(1).split(';') if a else [])
            for k in ('PlatformTarget','Prefer32Bit'):
                if k not in props: props.append(k)
            attr='TreatAsLocalProperty="'+';'.join(filter(None,props))+'"'
            newopening=opening[:a.start()]+attr+opening[a.end():] if a else opening[:-1]+' '+attr+'>'
            text=text[:m.start()]+newopening+text[m.end():]
            if not re.search(r'<PlatformTarget>AnyCPU</PlatformTarget>\s*<Prefer32Bit>false</Prefer32Bit>',text):
                pos=text.rfind('</Project>'); text=text[:pos]+'  <PropertyGroup>\n    <!-- Host-side tools must not inherit the kernel architecture. -->\n    <PlatformTarget>AnyCPU</PlatformTarget>\n    <Prefer32Bit>false</Prefer32Bit>\n  </PropertyGroup>\n'+text[pos:]
            updated=(b'\xef\xbb\xbf' if raw.startswith(b'\xef\xbb\xbf') else b'')+text.encode('utf-8')
            if updated!=raw:
                ET.fromstring(updated); dest=backup/'source'/path.relative_to(root); dest.parent.mkdir(parents=True,exist_ok=True); dest.write_bytes(raw); path.write_bytes(updated); log(f'Corrected host project {p}')
        # Redirect hard-coded packaging paths without replacing other source edits.
        for relative, old, new in (
            ('src/Directory.MultiArch.targets', '$(_RepoRoot)artifacts/multiarch/', '$(ArtifactsPath)/multiarch/'),
            ('src/Cosmos.Build.Common/Cosmos.Build.Common.csproj', r'..\..\artifacts\limine\*', '$(ArtifactsPath)/limine/*'),
        ):
            path = root/relative; raw = path.read_bytes(); text = raw.decode('utf-8-sig')
            if old in text:
                updated = raw.replace(old.encode(), new.encode()); ET.fromstring(updated)
                dest = backup/'source'/relative; dest.parent.mkdir(parents=True,exist_ok=True)
                if not dest.exists(): dest.write_bytes(raw)
                path.write_bytes(updated)
            elif new not in text: raise RuntimeError(f'Unexpected packaging path in {relative}; refusing to overwrite source.')
        ignore = root/'.gitignore'
        raw = ignore.read_bytes() if ignore.exists() else b''
        missing = [x for x in (b'/output-windows-x64/',b'/output-linux-x64/') if x not in raw.splitlines()]
        if missing:
            if ignore.exists(): (backup/'gitignore.original').write_bytes(raw)
            ignore.write_bytes(raw + b'\n' + b'\n'.join(missing) + b'\n')
        # Fingerprint maintained source and submodule revisions, not generated build output.
        h=hashlib.sha256(); h.update((version+'|'+sdk+'|'+','.join(tfms)+'|updater-v3-linux').encode())
        files=run(['git','ls-files','--cached','--others','--exclude-standard','--','src','Directory.Build.props','Directory.Build.targets','Directory.Packages.props','HostTaskArchitecture.targets','.gitmodules'],True).splitlines()
        for name in sorted(set(files)):
            path=root/name
            if path.is_file() and not path.is_symlink(): h.update(name.encode()); h.update(hashlib.sha256(path.read_bytes()).digest())
        h.update(run(['git','submodule','status','--recursive'],True).encode()); fingerprint=h.hexdigest()
        def package_hashes(path): return {p:hashlib.sha256((path/f'{p}.{version}.nupkg').read_bytes()).hexdigest() for p in ids}
        valid=check_packages(feed)
        try: recorded=json.loads(stamp.read_text()); valid=valid and recorded=={'source':fingerprint,'packages':package_hashes(feed)}
        except (OSError,ValueError): valid=False
        if not valid:
            log('Packages missing, stale, or invalid; rebuilding all 27 packages.','WARN')
            stamp.unlink(missing_ok=True)
            if staging.exists(): shutil.rmtree(staging)
            staging.mkdir(); set_feed(staging); clear_local_cache(); run(['dotnet','build-server','shutdown'])
            if not (artifacts/'limine/limine-bios.sys').exists():
                limine=artifacts/'limine'
                if limine.exists(): raise RuntimeError('Incomplete artifacts/limine; move it aside and retry')
                run(['git','clone','https://github.com/Limine-Bootloader/Limine.git','--branch=v10.x-binary','--depth=1',str(limine)])
                shutil.rmtree(limine/'.git',ignore_errors=True)
            anycpu=['-p:Platform=AnyCPU','-p:PlatformTarget=AnyCPU','-p:Prefer32Bit=false']
            base=['-c','Release','-p:GeneratePackageOnBuild=false',f'-p:VersionPrefix={version}']
            def build_pack(p, flags=(), build=True):
                if build: run(['dotnet','build',project(p),*base,*flags,'--no-incremental'])
                run(['dotnet','pack',project(p),*base,*flags,*(['--no-build'] if build else []),'-o',str(staging)])
                log(p,'PASS')
            for p in host: build_pack(p,anycpu)
            for p in native: build_pack(p,anycpu,False)
            for p in independent: build_pack(p,anycpu)
            for arch in ('x64','arm64'):
                log(f'Building kernel libraries for {arch}')
                for p in multi:
                    for tfm in tfms:
                        for suffix in (f'release_{tfm}_linux-{arch}',f'release_{tfm}'):
                            (artifacts/'bin'/p/suffix/(p+'.dll')).unlink(missing_ok=True)
                run(['dotnet','build',project('Cosmos.Kernel'),*base,'-r','linux-'+arch,'-p:CosmosArch='+arch,'-p:Platform=AnyCPU','-p:PlatformTarget='+('ARM64' if arch=='arm64' else 'x64'),'--no-incremental'])
                for p in multi:
                    for tfm in tfms:
                        source=artifacts/'bin'/p/f'release_{tfm}_linux-{arch}'/(p+'.dll')
                        if not source.is_file(): source=artifacts/'bin'/p/f'release_{tfm}'/(p+'.dll')
                        if not source.is_file(): raise RuntimeError(f'Missing architecture-specific output: {source}')
                        dest=artifacts/'multiarch'/p/arch/tfm; dest.mkdir(parents=True,exist_ok=True); shutil.copy2(source,dest/source.name)
            for p in multi:
                run(['dotnet','pack',project(p),*base,'-p:NoBuild=true','-o',str(staging)]); log(p,'PASS')
            for p in final: build_pack(p,anycpu,build=(p!='Cosmos.Sdk'))
            if not check_packages(staging): raise RuntimeError('Package inventory or host architecture verification failed; see '+str(logfile))
            for p in ids: os.replace(staging/f'{p}.{version}.nupkg',feed/f'{p}.{version}.nupkg')
            stamp.write_text(json.dumps({'source':fingerprint,'packages':package_hashes(feed)},indent=2)); clear_local_cache()
        set_feed(feed); dev_cfg.write_bytes(cfg.read_bytes())
        def sdk_complete(path):
            with zipfile.ZipFile(path) as z:
                return {'Sdk/Sdk.props','Sdk/Sdk.targets'}.issubset(z.namelist())
        sdk_package=feed/f'Cosmos.Sdk.{version}.nupkg'
        if not sdk_complete(sdk_package):
            log('SDK package missing import files; rebuilding only Cosmos.Sdk.','WARN')
            repair=Path(tempfile.mkdtemp(prefix='sdk-repair-',dir=state))
            run(['dotnet','pack',project('Cosmos.Sdk'),'-c','Release',f'-p:VersionPrefix={version}','-p:Platform=AnyCPU','-p:PlatformTarget=AnyCPU','-p:GeneratePackageOnBuild=false','-o',str(repair)])
            new_sdk=repair/sdk_package.name
            if not sdk_complete(new_sdk): raise RuntimeError('Repacked Cosmos.Sdk still lacks Sdk.props or Sdk.targets')
            shutil.copy2(sdk_package,backup/'Cosmos.Sdk.original.nupkg'); os.replace(new_sdk,sdk_package)
            stamp.write_text(json.dumps({'source':fingerprint,'packages':package_hashes(feed)},indent=2))
        run(['dotnet','build-server','shutdown']); clear_local_cache(); log(f'{len(ids)} required packages verified, including five AnyCPU task DLLs.','PASS')
        # Unix targets invoke cosmos.patcher by command name. Packing a dotnet
        # tool is not the same as installing its executable shim. Keep it
        # isolated from Windows and from any global/user-installed version.
        patcher_package = feed/f'Cosmos.Patcher.{version}.nupkg'
        patcher_hash = hashlib.sha256(patcher_package.read_bytes()).hexdigest()
        patcher_dir = state/'tools'
        patcher_exe = patcher_dir/'cosmos.patcher'
        patcher_stamp = patcher_dir/'.cosmos-patcher.sha256'
        try:
            patcher_ready = (patcher_exe.is_file() and os.access(patcher_exe, os.X_OK)
                             and patcher_stamp.read_text().strip() == patcher_hash)
        except OSError:
            patcher_ready = False
        if not patcher_ready:
            log(f'Installing local Linux Cosmos.Patcher {version}')
            if patcher_dir.is_symlink():
                raise RuntimeError(f'Refusing to replace symlink: {patcher_dir}')
            if patcher_dir.exists(): shutil.rmtree(patcher_dir)
            patcher_dir.mkdir()
            run(['dotnet','tool','install','Cosmos.Patcher','--tool-path',str(patcher_dir),
                 '--version',version,'--configfile',str(cfg)])
        if not patcher_exe.is_file() or not os.access(patcher_exe, os.X_OK):
            raise RuntimeError(f'Linux patcher installation did not produce an executable: {patcher_exe}')
        # Use the exact installed shim for the smoke test and prepend its
        # directory to child-process PATH, including MSBuild's shell commands.
        env['PATH'] = str(patcher_dir) + os.pathsep + env.get('PATH', os.defpath)
        try:
            run([str(patcher_exe),'--help'])
        except RuntimeError:
            patcher_stamp.unlink(missing_ok=True)
            raise RuntimeError(f'Linux Cosmos.Patcher could not start; see {logfile}')
        patcher_stamp.write_text(patcher_hash+'\n',encoding='ascii')
        log(f'Linux Cosmos.Patcher verified: {patcher_exe}','PASS')

        run(['dotnet','restore',str(root/'examples/DevKernel/DevKernel.csproj'),'--force','--disable-build-servers','-r','linux-x64','-p:CosmosArch=x64','-p:DefineConstants=ARCH_X64','-p:Platform=AnyCPU','-p:PlatformTarget=AnyCPU'])
        sdk_imports=cache/'cosmos.sdk'/version/'Sdk'
        for name in ('Sdk.props','Sdk.targets'):
            if not (sdk_imports/name).is_file(): raise RuntimeError(f'SDK restore did not extract {name} into {sdk_imports}; see {logfile}')
        log('SDK package and cached imports verified.','PASS')
        if iso.exists(): iso.replace(iso.with_suffix('.iso.previous'))
        run(['dotnet','publish',str(root/'examples/DevKernel/DevKernel.csproj'),'--no-restore','-c','Debug','-r','linux-x64','-p:CosmosArch=x64','-p:DefineConstants=ARCH_X64','-p:Platform=AnyCPU','-p:PlatformTarget=AnyCPU','-p:UseSharedCompilation=false','-m:1','-nr:false','--disable-build-servers','-o',str(iso.parent),'-bl:'+str(logs/'Update-Build.binlog')])
        if not iso.is_file() or not iso.stat().st_size: raise RuntimeError(f'New ISO not found: {iso}')
        log(f'Build completed in {time.monotonic()-start:.1f}s. ISO: {iso}','PASS')
    finally:
        globalfile.write_bytes(original_global)
        if original_cfg is None: cfg.unlink(missing_ok=True)
        else: cfg.write_bytes(original_cfg)
        if original_dev_cfg is None: dev_cfg.unlink(missing_ok=True)
        else: dev_cfg.write_bytes(original_dev_cfg)

def action(command):
    import subprocess
    import time
    root = Path.cwd().resolve()
    logs = root / 'Logs' / 'Linux'
    logs.mkdir(parents=True,exist_ok=True)
    iso = root / 'output-linux-x64' / 'DevKernel.iso'
    if command == 'run':
        if not iso.is_file():
            raise ValueError(f'ISO not found: {iso}. Run ./update.sh build first.')
        override = os.environ.get('QEMU_PATH')
        if override:
            candidate = Path(override).expanduser().resolve()
            if not candidate.is_file() or not os.access(candidate, os.X_OK):
                raise ValueError('QEMU_PATH must point to an executable qemu-system-x86_64 binary.')
            qemu = str(candidate)
        else:
            candidates = [Path.home()/'.cosmos/tools/qemu'/sub/'qemu-system-x86_64' for sub in ('', 'bin')]
            candidates += [root/'tools/qemu'/sub/'qemu-system-x86_64' for sub in ('', 'bin')]
            qemu = next((str(p) for p in candidates if p.is_file() and os.access(p, os.X_OK)), None)
            qemu = qemu or shutil.which('qemu-system-x86_64')
        if not qemu:
            raise ValueError('QEMU not found in the Cosmos tool bundle or PATH. Install QEMU or set QEMU_PATH to its executable.')
        log(f'QEMU: {qemu}')
        qemu_dir = Path(qemu).resolve().parent
        override_firmware = os.environ.get('QEMU_FIRMWARE_PATH')
        firmware_candidates = ([Path(override_firmware).expanduser()] if override_firmware else
            [qemu_dir.parent/'share/qemu', qemu_dir/'share/qemu', qemu_dir/'share', qemu_dir])
        firmware = next((p.resolve() for p in firmware_candidates if (p/'bios-256k.bin').is_file()), None)
        firmware_args = []
        if firmware:
            log(f'Firmware: {firmware}')
            firmware_args = ['-L', str(firmware)]
        elif override_firmware or any(base in qemu_dir.parents or base == qemu_dir for base in (Path.home()/'.cosmos/tools/qemu', root/'tools/qemu')):
            raise ValueError('QEMU firmware bios-256k.bin not found. Repair the QEMU bundle or set QEMU_FIRMWARE_PATH to the directory containing it.')
        else:
            log('Using QEMU default firmware search path.', 'WARN')
        log(f'Running {iso}')
        subprocess.run([qemu, *firmware_args, '-M', 'q35', '-cpu', 'max', '-m', '1024', '-smp', str(os.cpu_count() or 1), '-cdrom', str(iso), '-boot', 'd', '-serial', 'file:' + str(logs / 'last-serial.log'), '-no-reboot', '-no-shutdown'], check=True)
        log('QEMU exited successfully.', 'PASS')
        return
    project = root / 'examples/DevKernel/DevKernel.csproj'
    if not project.is_file(): raise ValueError(f'Gen3 project not found: {project}')
    build_gen3(root, logs, iso)


def commit_gen3(message=None):
    import datetime, subprocess, uuid
    root = Path.cwd().resolve()
    git_base = ['git', '-C', str(root), '-c', 'core.autocrlf=false',
                '-c', 'rebase.updateRefs=false', '-c', 'rebase.autoStash=false']
    def git(*args):
        return subprocess.check_output([*git_base, *args], text=True, encoding='utf-8', errors='replace').rstrip('\n')
    def git_code(*args):
        return subprocess.run([*git_base, *args]).returncode
    def ancestor(older, newer):
        code = git_code('merge-base','--is-ancestor',older,newer)
        if code not in (0,1): raise RuntimeError('Cannot compare local and remote Git history.')
        return code == 0
    if Path(git('rev-parse','--show-toplevel')).resolve() != root:
        raise ValueError('Run commit from the repository root.')
    for operation in ('rebase-merge','rebase-apply','MERGE_HEAD','CHERRY_PICK_HEAD','REVERT_HEAD','sequencer','BISECT_START'):
        location = Path(git('rev-parse','--git-path',operation))
        if (root/location).exists():
            raise RuntimeError(f'Git operation already in progress ({operation}); finish or abort it before committing.')
    branch = git('symbolic-ref','--short','HEAD')
    git('remote','get-url','--push','origin')
    def fetch_remote():
        ref = f'refs/heads/{branch}'
        log(f"Checking remote branch '{branch}'...")
        code = git_code('ls-remote','--exit-code','--heads','origin',ref)
        if code == 2:
            log('Remote branch does not yet exist; a normal push will create it.', 'WARN')
            return None
        if code: raise RuntimeError('Cannot query origin; no commit or rebase attempted.')
        git('fetch','--no-tags','origin',ref)
        return git('rev-parse','--verify','FETCH_HEAD^{commit}')
    def push_current_branch():
        # Refresh after committing in case origin changed during staging.
        remote = fetch_remote()
        if remote and not ancestor(remote,'HEAD'):
            before = git('rev-parse','HEAD')
            if git_code('merge-base',before,remote):
                raise RuntimeError('No common history found; fetch missing history or inspect the branch manually.')
            stash = None
            if git('status','--porcelain','--untracked-files=no'):
                old = subprocess.run([*git_base,'rev-parse','--verify','--quiet','refs/stash'],capture_output=True,text=True).stdout.strip()
                git('stash','push','-m','Gen3 updater: preserve excluded local changes')
                stash = git('rev-parse','--verify','refs/stash')
                if stash == old: raise RuntimeError('Tracked changes could not be stashed; no rebase attempted.')
                log(f'Preserved local settings in stash {stash[:12]}.')
            try:
                if git('status','--porcelain','--untracked-files=no'):
                    raise RuntimeError('Tracked changes remain (possibly a dirty submodule); no rebase attempted.')
                if ancestor(before,remote):
                    log('Fast-forwarding to the remote branch.')
                    result = git_code('merge','--ff-only',remote)
                else:
                    log('Branches diverged; rebasing local commits on the fetched remote.', 'WARN')
                    result = git_code('rebase','--no-autostash','--rebase-merges','--no-fork-point',remote)
                if result: raise RuntimeError('Git synchronisation stopped. Resolve or abort the operation before retrying.')
            except Exception:
                if stash: log(f'Local settings remain safe in stash {stash}. Restore after resolving or aborting.', 'WARN')
                raise
            if stash:
                if git_code('stash','apply',stash):
                    raise RuntimeError(f'Local settings could not be restored cleanly. Stash {stash} retained; resolve before pushing.')
                if git('rev-parse','--verify','refs/stash') == stash: git('stash','drop','stash@{0}')
                else: log(f'Stash stack changed; retained {stash} to avoid dropping another entry.', 'WARN')
                log('Restored local settings.', 'PASS')
            log('Git history synchronised.', 'PASS')
        log(f"Pushing current branch '{branch}' to origin...")
        result = git_code('push','--set-upstream','origin',f'HEAD:refs/heads/{branch}')
        if result:
            raise ValueError('Git push failed. Local commits are retained; rerun commit to retry after checking the error. No force push was attempted.')
        log(f"Pushed current branch '{branch}' to origin.", 'PASS')
    if message is not None and (not message.strip() or '\n' in message or '\r' in message):
        raise ValueError('Supply a non-empty, single-line commit subject.')
    scope = ['src','examples','tests','docs','.devcontainer','.github','setup','update.bat','update.sh','Directory.Build.props','Directory.Build.targets','Directory.Packages.props','HostTaskArchitecture.targets','NuGet.Config','cosmos.slnx','Makefile','.gitignore','.gitattributes','.gitmodules','.editorconfig','README.md','CONTRIBUTING.md','LICENSE']
    exclude = [':(exclude,glob)**/'+pattern for pattern in ('bin/**','obj/**','artifacts/**','Logs/**','output-*/**','*.iso','*.nupkg','*.binlog','*.log','*.zip','*.bak','*.img','*.dll','*.exe','global.json','.env*')]
    def validate_staged_scope():
        # Compare Git's own pathspec-filtered name list. Disable rename detection
        # so both sides of a rename must be within the allowed scope.
        all_names = set(git('diff','--cached','--name-only','--no-renames').splitlines())
        allowed = set(git('diff','--cached','--name-only','--no-renames','--',*scope,*exclude).splitlines())
        blocked = sorted(all_names - allowed)
        if blocked:
            log('Staged files outside the maintained scope or matching exclusions:', 'WARN')
            for name in blocked: log(name)
            raise ValueError('Protected staged files require manual review. Nothing was unstaged or committed. Run git restore --staged -- <file> for files you wish to exclude.')
        return all_names
    pending = validate_staged_scope()
    if pending:
        log('Existing staged changes detected. Review before approving:', 'WARN')
        for line in git('diff','--cached','--name-status','--no-renames').splitlines(): log(line)
        for line in git('diff','--cached','--stat').splitlines(): log(line)
        unstaged = git('diff','--name-status','--no-renames','--',*scope,*exclude)
        if unstaged:
            log('Maintained working-tree changes not yet staged:', 'WARN')
            for line in unstaged.splitlines(): log(line)
        untracked = git('ls-files','--others','--exclude-standard','--',*scope,*exclude)
        if untracked:
            log('New maintained files to be staged:', 'WARN')
            for line in untracked.splitlines(): log(line)
        log('Approval stages current maintained files, including any newer edits to staged paths, then commits and pushes. Excluded local files remain untouched.', 'WARN')
        log('Proceed? Type Y to approve; any other answer cancels.')
        try:
            # The Python payload uses stdin for its source. Read the real
            # terminal separately, and never default to yes.
            with open('/dev/tty','r',encoding='utf-8') as terminal:
                answer = terminal.readline().strip()
        except OSError:
            raise ValueError('No interactive terminal available. Existing staging retained; review and unstage manually or rerun in a terminal.')
        if answer.lower() != 'y':
            raise ValueError('Commit cancelled. Existing staged changes retained.')
        log('Existing staging approved for refresh and commit.', 'PASS')
    fetch_remote()
    # Append only the required rules, leaving existing repository rules intact.
    attributes = root/'.gitattributes'
    if attributes.is_symlink(): raise RuntimeError('Refusing to modify symlink .gitattributes')
    raw = attributes.read_bytes() if attributes.exists() else b''
    rules = b'*.sh text eol=lf\n*.bat text eol=crlf\n*.cmd text eol=crlf\n'
    if not raw.replace(b'\r\n',b'\n').endswith(rules):
        attributes.write_bytes(raw + (b'\n' if raw and not raw.endswith(b'\n') else b'') + rules)
    paths = [name for name in scope if (root/name).exists() or git('ls-files','--',name)]
    if paths: git('add','-A','--',*paths,*exclude)
    for script in ('update.bat','update.sh'):
        if (root/script).is_file(): git('add','-f','--',script)
    if (root/'update.sh').is_file(): git('update-index','--chmod=+x','update.sh')
    names = sorted(validate_staged_scope())
    if not names:
        log('No maintained changes to commit; checking remote publication.', 'WARN'); push_current_branch(); return
    status = git('diff','--cached','--name-status','--no-renames')
    summary = git('diff','--cached','--stat')
    if message is None:
        areas = sorted({name.split('/')[1] if name.startswith('src/') else name.split('/')[0] for name in names})
        message = ('Improve Gen3 Git synchronisation and cross-platform line endings' if '.gitattributes' in names and set(names)&{'update.bat','update.sh'} else 'Update Gen3 build, run and GitHub release automation') if set(names)&{'update.bat','update.sh'} else 'Update '+', '.join(areas[:3])
        if len(areas)>3: message += ' and related files'
    now = datetime.datetime.now(datetime.timezone.utc)
    relative = Path('docs/release') / (now.strftime('%Y%m%d-%H%M%S-%f')+'-'+uuid.uuid4().hex[:8]+'.md')
    (root/relative).parent.mkdir(parents=True,exist_ok=True)
    (root/relative).write_text(f'# {message}\n\nBranch: {branch}\nUTC: {now.isoformat()}\n\n## Changes\n\n```text\n{status}\n```\n\n## Diff summary\n\n```text\n{summary}\n```\n\n## Verification\n\nThis commit records the staged source changes. No build or boot tests were executed by the commit command. Review the build and serial logs separately.\n\n## Scope\n\nGenerated outputs and local SDK pins are excluded. The release description is included in this commit.\n',encoding='utf-8')
    git('add','-f','--',relative.as_posix())
    log(f'Branch: {branch}'); log(f'Commit: {message}')
    for line in summary.splitlines(): log(line)
    log(f'Description: {relative.as_posix()}')
    for line in git('commit','-m',message,'-m',f'Release description: {relative.as_posix()}').splitlines(): log(line)
    log(f"Committed {git('rev-parse','--short','HEAD')} locally.", 'PASS')
    push_current_branch()

lock = None
try:
    root = Path.cwd().resolve()
    if (root/'global.json').is_file() and (root/'src').is_dir():
        candidate = root/'artifacts'/'.updater-lock'
        candidate.parent.mkdir(exist_ok=True)
        try: candidate.mkdir()
        except FileExistsError: raise RuntimeError(f'Another updater is active, or a stale lock exists: {candidate}. Do not remove while an updater is running.')
        lock = candidate
    if len(sys.argv) in (2,3) and sys.argv[1].lower() == 'commit':
        commit_gen3(sys.argv[2] if len(sys.argv)==3 else None)
        sys.exit(0)
    if len(sys.argv) == 2 and sys.argv[1].lower() in ('build', 'run'):
        action(sys.argv[1].lower())
        sys.exit(0)
    if len(sys.argv) > 2:
        raise ValueError('Usage: update.sh [build|run|commit [message]|path-to-update.zip]')
    root = Path.cwd().resolve()
    if len(sys.argv) == 2:
        archive = Path(sys.argv[1]).expanduser().resolve(strict=True)
    else:
        downloads = os.environ.get('COSMOS_DOWNLOADS')
        if not downloads and ('WSL_DISTRO_NAME' in os.environ or 'microsoft' in os.uname().release.lower()):
            import subprocess
            try:
                profile = subprocess.check_output(['cmd.exe','/d','/c','echo %USERPROFILE%'], text=True, stderr=subprocess.DEVNULL, cwd='/mnt/c').strip()
                home = Path(subprocess.check_output(['wslpath','-u',profile],text=True).strip())
                downloads = next((str(d) for d in (home/'Documents/Downloads',home/'Downloads') if d.is_dir()),None)
            except (OSError, subprocess.CalledProcessError): pass
        if not downloads:
            import subprocess
            try:
                downloads = subprocess.check_output(['xdg-user-dir', 'DOWNLOAD'], text=True, stderr=subprocess.DEVNULL).strip()
            except (OSError, subprocess.CalledProcessError):
                downloads = str(Path.home() / 'Downloads')
        candidates = [p for p in Path(downloads).expanduser().iterdir() if p.is_file() and not p.is_symlink() and re.match(r'^(Cosmos|Gen3)(?:[-_. ]|$)', p.stem, re.I) and p.suffix.lower() == '.zip']
        if not candidates:
            raise ValueError(f'No Cosmos/Gen3 update ZIP found in {downloads}')
        archive = max(candidates, key=lambda p: (p.stat().st_mtime_ns, p.name)).resolve()
    log(f'ZIP: {archive}')
    log(f'Destination: {root}')
    with zipfile.ZipFile(archive) as z, tempfile.TemporaryDirectory(prefix='cosmos-update-') as temp:
        stage = Path(temp)
        entries = []
        seen = set()
        for info in z.infolist():
            name = info.filename.replace('\\', '/')
            parts = name.rstrip('/').split('/')
            if not parts or any(not p or p in ('.', '..') or p.lower() == '.git' or ':' in p or p.endswith((' ', '.')) or any(ord(c)<32 for c in p) for p in parts):
                raise ValueError(f'Unsafe archive path: {name}')
            if any(re.fullmatch(r'(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(?:\..*)?', p, re.I) for p in parts):
                raise ValueError(f'Reserved filename: {name}')
            mode = (info.external_attr >> 16) & 0xffff
            if stat.S_IFMT(mode) not in (0, stat.S_IFREG, stat.S_IFDIR):
                raise ValueError(f'Unsupported archive entry: {name}')
            key = '/'.join(parts).casefold()
            if key in seen: raise ValueError(f'Duplicate archive path: {name}')
            seen.add(key)
            relative = Path(*parts)
            dest = root / relative
            for p in [dest, *dest.parents]:
                if p == root: break
                if p.is_symlink(): raise ValueError(f'Symlink destination: {p}')
                if p != dest and p.exists() and not p.is_dir(): raise ValueError(f'Parent is not a directory: {p}')
            is_dir = info.is_dir() or name.endswith('/')
            if dest == archive: raise ValueError('Archive would overwrite itself')
            if dest.exists() and dest.is_dir() != is_dir: raise ValueError(f'File/directory conflict: {dest}')
            entries.append((info, relative, is_dir, mode))
        # Stage and validate all ZIP data before modifying the destination.
        for info, relative, is_dir, mode in entries:
            target = stage / relative
            if is_dir: target.mkdir(parents=True, exist_ok=True); continue
            target.parent.mkdir(parents=True, exist_ok=True)
            with z.open(info) as source, target.open('xb') as output:
                shutil.copyfileobj(source, output)
            if mode & 0o111: target.chmod(0o755)
        count = 0
        for _, relative, is_dir, _ in entries:
            target = root / relative
            if is_dir: target.mkdir(parents=True, exist_ok=True); continue
            target.parent.mkdir(parents=True, exist_ok=True)
            # Replace rather than writing through an existing hard link.
            with tempfile.NamedTemporaryFile(dir=target.parent, prefix='.cosmos-update-', delete=False) as f:
                tmp = Path(f.name)
            try:
                shutil.copy2(stage / relative, tmp)
                os.replace(tmp, target)
            finally:
                if tmp.exists(): tmp.unlink()
            count += 1
    log(f'Applied {count} files successfully.', 'PASS')
except Exception as exc:
    log(str(exc), 'FAIL', sys.stderr)
    sys.exit(1)
finally:
    if lock is not None: lock.rmdir()
PY
