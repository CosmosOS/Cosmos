#!/usr/bin/env python3
"""Static validation only: verifies project graph and migrated foundation sources."""
from pathlib import Path
import re
import sys
import xml.etree.ElementTree as ET

ROOT = Path(__file__).resolve().parents[1]
PROJECTS = [
    'src/Cosmos.Kernel.Contracts/Cosmos.Kernel.Contracts.csproj',
    'src/Cosmos.BCL/Cosmos.BCL.csproj',
    'src/Cosmos.Kernel.Plugs/Cosmos.Kernel.Plugs.csproj',
    'src/Cosmos.Kernel.System/Cosmos.Kernel.System.csproj',
]

def main() -> int:
    failures = []
    for relative in PROJECTS:
        project = ROOT / relative
        try:
            doc = ET.parse(project)
            for node in doc.iter('ProjectReference'):
                target = (project.parent / node.attrib['Include'].replace('\\', '/')).resolve()
                if not target.is_file():
                    failures.append(f'Missing project reference: {project} -> {target}')
        except (OSError, ET.ParseError) as exc:
            failures.append(f'Invalid project: {project}: {exc}')
    for relative in ['cosmos.slnx', 'Packages.slnx']:
        solution = ROOT / relative
        try:
            xml = ET.parse(solution)
            paths = [x.attrib['Path'].replace('\\', '/') for x in xml.iter('Project')]
            for project in PROJECTS[:2]:
                if project not in paths:
                    failures.append(f'{relative} missing {project}')
        except (OSError, ET.ParseError) as exc:
            failures.append(f'Invalid solution XML: {solution}: {exc}')
    bcl = ROOT / 'src/Cosmos.BCL'
    forbidden = re.compile(r'using\s+Cosmos\.Kernel\.(Core|HAL|System|Drivers)|using\s+Cosmos\.Build|\[Plug\b')
    for f in bcl.rglob('*.cs'):
        if forbidden.search(f.read_text(encoding='utf-8')):
            failures.append(f'BCL has privileged/plug dependency: {f}')
    plug = (ROOT / 'src/Cosmos.Kernel.Plugs/System/Numerics/BitOperationsPlug.cs').read_text(encoding='utf-8')
    if 'BitOperationsSoftware.Log2' not in plug:
        failures.append('BitOperations compatibility plug does not delegate to Cosmos.BCL')
    host = (ROOT / 'src/Cosmos.Kernel.System/Kernel.cs').read_text(encoding='utf-8')
    if 'new MonolithicDriverHost().Start();' not in host:
        failures.append('Kernel startup not routed via MonolithicDriverHost')
    for x in failures:
        print('FAIL', x)
    if failures:
        return 1
    print('PASS: static foundation checks (no compilation or runtime claims).')
    return 0

if __name__ == '__main__':
    sys.exit(main())
