"""Match main-app symbols to the trimmed Release modules. No upload by default."""

import argparse
import json
import os
from pathlib import Path
import platform
import subprocess


project = Path(__file__).resolve().parents[1] / 'src' / 'TinyClips.Mobile'


def debug_id(cli, path, kind, binary=False):
    result = subprocess.run([cli, 'debug-files', 'check', '--json', path], stdout=subprocess.PIPE)
    if not result.stdout:
        raise SystemExit(f'Cannot inspect {path}.')
    info = json.loads(result.stdout)
    # A stripped PE still has a debug ID, but check exits 1 because it is not itself uploadable.
    if not (binary and result.returncode == 1 and info['problem'] == 'missing debug or unwind information'):
        result.check_returncode()
    if info['type'] != kind or (not binary and not info['is_usable']) or len(info['variants']) != 1:
        raise SystemExit(f'Unexpected {kind} debug information: {path}')
    identifier = info['variants'][0]['debug_id']
    if not identifier or identifier.startswith('00000000-0000-0000-0000-000000000000'):
        raise SystemExit(f'Missing debug ID: {path}')
    return identifier


def verified_symbols(cli, target, simulator):
    output = project / 'bin' / 'Release' / target
    linked = project / 'obj' / 'Release' / target
    if target.endswith('-android'):
        modules = [linked / 'afterlink' / abi for abi in ('arm64-v8a', 'x86_64')]
        pdbs = output
    else:
        rid = 'iossimulator-arm64' if simulator else 'ios-arm64'
        app = output / rid / 'TinyClips.Mobile.app'
        modules = [app]
        pdbs = linked / rid / 'postprocessed-assemblies'
        dsym = output / rid / 'TinyClips.Mobile.app.dSYM' / 'Contents' / 'Resources' / 'DWARF' / 'TinyClips.Mobile'
        identifier = debug_id(cli, dsym, 'dsym')
        if debug_id(cli, app / 'TinyClips.Mobile', 'dsym', binary=True) != identifier:
            raise SystemExit('App dSYM does not match the packaged executable.')
        yield dsym, identifier

    for name in ('TinyClips.Mobile', 'TinyClips.Photo', 'TinyClips.Editing'):
        pdb = pdbs / (name + '.pdb')
        identifier = debug_id(cli, pdb, 'portablepdb')
        for folder in modules:
            assembly = folder / (name + '.dll')
            if debug_id(cli, assembly, 'pe', binary=True) != identifier:
                raise SystemExit(f'{pdb.name} does not match {assembly}.')
        yield pdb, identifier


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('platform', choices=['ios', 'android', 'simulator'])
    parser.add_argument('--upload', action='store_true')
    args = parser.parse_args()
    token = os.environ.pop('SENTRY_AUTH_TOKEN', '')
    simulator = args.platform == 'simulator'
    if args.upload and (simulator or not token):
        parser.error('Upload requires a device build and SENTRY_AUTH_TOKEN.')
    target = 'net11.0-' + ('ios' if simulator else args.platform)
    package = subprocess.check_output(['dotnet', 'msbuild', project, '-p:TargetFramework=' + target,
                                       '-getProperty:SentryPackage'], text=True).strip()
    cli = Path(package) / 'tools' / f'sentry-cli-{platform.system()}-{platform.machine()}'
    symbols = list(verified_symbols(cli, target, simulator))
    for path, identifier in symbols:
        print(f'{path.name}: {identifier}')
    if args.upload:
        ids = [arg for _, identifier in symbols for arg in ('--id', identifier)]
        subprocess.run([cli, 'debug-files', 'upload', '--org', 'refractored-llc', '--project', 'tiny-clips-' + args.platform,
                        '--type', 'portablepdb', '--type', 'dsym', '--no-sources', '--wait', '--require-all', *ids,
                        *(path for path, _ in symbols)], env={**os.environ, 'SENTRY_AUTH_TOKEN': token}, check=True)


if __name__ == '__main__':
    main()
