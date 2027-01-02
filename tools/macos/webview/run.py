"""One local origin and app identity for the lifetime of the three probe processes."""
import base64
import json
import os
from pathlib import Path
import platform
from http.client import HTTPConnection
import plistlib
import re
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import subprocess
import sys
import tempfile
import threading
import uuid

here = Path(__file__).resolve().parent


class Fixture(BaseHTTPRequestHandler):
    def log_message(self, *args):
        pass

    def do_GET(self):
        if self.path == '/empty-response' and self.headers.get('Host') == f'127.0.0.1:{self.server.server_port}':
            self.server.dropped = True
            self.close_connection = True
            return
        if self.path != '/home' or self.headers.get('Host') != f'127.0.0.1:{self.server.server_port}':
            self.send_error(404)
            return
        self.server.served = True
        self.send_response(200)
        self.send_header('Content-Type', 'text/html')
        self.send_header('Content-Length', str(len(self.server.page)))
        self.send_header('Cache-Control', 'no-store')
        self.send_header('Content-Security-Policy', "default-src 'none'; style-src 'unsafe-inline'; media-src data:; frame-src 'self'")
        self.end_headers()
        self.wfile.write(self.server.page)


def page(movie):
    return (b'<!doctype html><title>S5 Home</title><body style="background:#202832;color:#eee;'
            b'font:18px system-ui;text-align:center"><p>Home WebView / local H.264</p>'
            b'<video width="320" height="180" playsinline preload="auto" src="data:video/mp4;base64,'
            + base64.b64encode(movie) + b'"></video>')


def run(work, output, report):
    data = work / 'data'
    folder = data / 'browser_data_avalonia_home'
    folder.mkdir(parents=True)
    os.environ['CCP_USERDATA_DIR'] = str(data)
    contents = work / 'S5.app/Contents'
    app = contents / 'MacOS'
    report['stage'] = 'build'
    subprocess.run(['dotnet', 'build', here / 'Probe.csproj', '-c', 'Release', '-o', app,
                    '--artifacts-path', work / 'obj', '--disable-build-servers'],
                   check=True, timeout=120)
    packages = json.loads((app / 'Probe.deps.json').read_text(encoding='utf-8-sig'))['libraries']
    expected = ['Avalonia/12.2.1', 'Avalonia.Controls.WebView/12.1.1']
    if not all(name in packages for name in expected):
        raise ValueError('Unexpected resolved packages')
    report['resolved'] = expected
    bundle = 'org.ccp.s5.x' + uuid.uuid4().hex
    (contents / 'Info.plist').write_bytes(plistlib.dumps(dict(CFBundleIdentifier=bundle,
        CFBundleExecutable='Probe', CFBundleName='S5', CFBundlePackageType='APPL')))
    report['stage'] = 'video-fixture'
    movie = work / 'fixture.mp4'
    subprocess.run(['xcode-select', '-p'], check=True, stdout=subprocess.DEVNULL, timeout=5)
    subprocess.run(['xcrun', 'swift', here / 'fixture.swift', movie], check=True, timeout=45)
    if movie.stat().st_size < 128 or b'avc1' not in movie.read_bytes():
        raise ValueError('H.264 fixture')
    home = work / 'home'
    (home / 'Library').mkdir(parents=True)
    env = {k: os.environ[k] for k in ('PATH', 'DOTNET_ROOT', 'DOTNET_ROOT_ARM64') if k in os.environ}
    env.update(HOME=str(home), CFFIXED_USER_HOME=str(home), TMPDIR=str(work), CCP_USERDATA_DIR=str(data))
    report['stage'] = 'loopback'
    with ThreadingHTTPServer(('127.0.0.1', 0), Fixture) as server:
        server.page = page(movie.read_bytes())
        threading.Thread(target=server.serve_forever, daemon=True).start()
        check = HTTPConnection('127.0.0.1', server.server_port, timeout=3)
        check.request('GET', '/home')
        if check.getresponse().read() != server.page:
            raise RuntimeError('Fixture mismatch')
        check.close()
        for phase in ('write', 'restart', 'emptyFolder'):
            report['stage'] = phase
            if phase == 'emptyFolder':
                folder.rename(data / 'saved')
                folder.mkdir()
            server.served = False
            server.dropped = False
            result = work / (phase + '.json')
            with subprocess.Popen([app / 'Probe', str(server.server_port), phase, bundle],
                                  cwd=work, env=env) as process:
                try:
                    code = process.wait(47 if phase == 'write' else 32)
                except subprocess.TimeoutExpired:
                    process.kill()
                    code = 124
            if result.exists():
                leg = report[phase] = json.loads(result.read_text())
                if process.pid != leg['pid']:
                    raise ValueError('PID mismatch')
            if code or not result.exists():
                report['exitCode'] = code
                raise RuntimeError(f'{phase} exited {code}')
            if leg.get('navigation') and not server.served:
                raise RuntimeError('No fixture request')
            if phase == 'write' and leg.get('script'):
                print('Mac navigation failure control', 'requested', server.dropped, 'forwarded',
                      leg.get('failureForwarded'), 'named', leg.get('failureNamedOnce'), flush=True)
                if (not server.dropped or not leg.get('failureForwarded') or not leg.get('failureNamedOnce')
                        or not leg.get('watchAfterFailure') or leg.get('processTerminated') is not False):
                    raise RuntimeError('Native failure signal')
            leg['folderUsed'] = any(folder.iterdir())
            if leg.get('capture'):
                png = work / 'window.png'
                if png.read_bytes()[:8] != b'\x89PNG\r\n\x1a\n':
                    raise ValueError('PNG')
                name = f"{report['sha']}-{process.pid}.png"
                (output / name).write_bytes(png.read_bytes())
                leg['capture'] = name
            if not leg.get('script'):
                break
        server.shutdown()
    seed = report['write']
    if seed.get('before') == 'absent' and seed.get('after') == 'seed':
        restart = report.get('restart', {}).get('before')
        control = report.get('emptyFolder', {}).get('before')
        if restart in ('seed', 'absent'):
            report['persisted'] = restart == 'seed'
        if restart == 'seed' and control in ('seed', 'absent'):
            report['followedFolder'] = control == 'absent' and seed['folderUsed']
    report['stage'] = 'measured'


def main():
    output = Path(sys.argv[1]) / 'webview'
    output.mkdir(parents=True, exist_ok=True)
    report = dict(stage='preflight', os=platform.system(), architecture=platform.machine())
    try:
        sha = subprocess.check_output(['git', 'rev-parse', 'HEAD'], text=True, timeout=5).strip()
        if not re.fullmatch('[0-9a-f]{40}', sha):
            raise ValueError('SHA')
        report['sha'] = sha
        if platform.system() != 'Darwin' or platform.machine() != 'arm64':
            raise RuntimeError('Requires Apple silicon macOS')
        report['os'] = 'macOS ' + platform.mac_ver()[0]
        if int(platform.mac_ver()[0].split('.')[0]) < 15:
            raise RuntimeError('Requires macOS 15+')
        with tempfile.TemporaryDirectory(prefix='s5-') as tmp:
            run(Path(tmp).resolve(), output, report)
    except Exception as error:
        report['harnessError'] = type(error).__name__
        if isinstance(error, subprocess.CalledProcessError):
            report['exitCode'] = error.returncode
        print(f"WebView {report['stage']} failed ({type(error).__name__})", file=sys.stderr)
        sys.exit(1)
    finally:
        (output / 'result.json').write_text(json.dumps(report, indent=2) + '\n')


if __name__ == '__main__':
    main()
