#!/usr/bin/env python3
"""Installs a package on clean Jellyfin servers, the way a user does: from a plugin repository.

  install-test.py VERSION ZIP

One server gets the new version at once. The other gets the newest published version first and then
updates with Jellyfin's own update task. Both must run the new version and keep the settings.
"""
import functools
import http.server
import json
import pathlib
import secrets
import subprocess
import sys
import tempfile
import threading
import time
import urllib.error
import urllib.request

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent))
import release  # noqa: E402

IMAGE = 'jellyfin/jellyfin:12.4'
GUID = '47844dce-eb19-4a07-9506-778f3e18094b'


class Server:
    """A Jellyfin server in a container that is removed at the end."""

    def __init__(self, repository):
        self.name = 'jellyferry-install-' + secrets.token_hex(4)
        self.login = ('tester', secrets.token_urlsafe(16))
        self.token = None
        self.docker('run', '-d', '--name', self.name, '--add-host', 'host.docker.internal:host-gateway', '-p', '127.0.0.1::8096', IMAGE)
        self.wait()
        self.wait_for(lambda: self.call('GET', '/Startup/User'))
        self.call('POST', '/Startup/Configuration', {'UICulture': 'en-US', 'MetadataCountryCode': 'US', 'PreferredMetadataLanguage': 'en'})
        self.call('POST', '/Startup/User', {'Name': self.login[0], 'Password': self.login[1]})
        self.call('POST', '/Startup/Complete')
        self.sign_in()
        self.call('POST', '/Repositories', [{'Name': 'Jellyferry', 'Url': repository, 'Enabled': True}])

    @staticmethod
    def docker(*arguments):
        return subprocess.run(['docker', *arguments], check=True, capture_output=True, text=True).stdout.strip()

    def call(self, method, path, body=None):
        header = 'MediaBrowser Client="test", Device="test", DeviceId="test", Version="1"' + (f', Token="{self.token}"' if self.token else '')
        data = json.dumps(body).encode() if body is not None else b'' if method == 'POST' else None
        request = urllib.request.Request(self.url + path, data, {'Authorization': header, 'Content-Type': 'application/json'}, method=method)
        with urllib.request.urlopen(request, timeout=60) as response:
            content = response.read()
        return json.loads(content) if content else None

    def wait_for(self, check, seconds=180):
        end = time.time() + seconds
        while True:
            try:
                if (found := check()):
                    return found
            except (OSError, ValueError):
                pass
            if time.time() > end:
                sys.exit(f'{self.name} did not get ready in time. Its last messages:\n' + subprocess.run(['docker', 'logs', '--tail', '40', self.name], capture_output=True, text=True).stdout)
            time.sleep(1)

    def wait(self):
        # The port can be another one after a restart.
        self.url = 'http://' + self.docker('port', self.name, '8096/tcp').splitlines()[0]
        self.wait_for(lambda: 'Version' in self.call('GET', '/System/Info/Public'))

    def sign_in(self):
        self.token = None
        self.token = self.wait_for(lambda: self.call('POST', '/Users/AuthenticateByName', {'Username': self.login[0], 'Pw': self.login[1]}))['AccessToken']

    def restart(self):
        self.docker('restart', self.name)
        self.wait()
        self.sign_in()

    def plugins(self):
        return {p['Version']: p['Status'] for p in self.call('GET', '/Plugins') if p['Name'] == 'Jellyferry'}

    def expect(self, version):
        """The new version runs after a restart, and its own endpoint answers."""
        self.wait_for(lambda: version in self.plugins())
        self.restart()
        plugins = self.wait_for(self.plugins)
        status = self.wait_for(lambda: self.call('GET', '/Jellyferry/Status'))
        if plugins.get(version) != 'Active' or status['Version'] + '.0' != version:
            sys.exit(f'Expected {version} to run, but found {plugins}.')

    def remove(self):
        subprocess.run(['docker', 'rm', '-f', '-v', self.name], capture_output=True)


def test(version, package, folder, port):
    base = f'http://host.docker.internal:{port}'
    published = release.load()
    with_new = release.load()
    with_new[0]['versions'] = [v for v in with_new[0]['versions'] if v['version'] != version + '.0']
    previous = with_new[0]['versions'][0]['version']
    with_new[0]['versions'].insert(0, {
        'version': version + '.0', 'changelog': 'Test', 'targetAbi': release.TARGET_ABI, 'sourceUrl': f'{base}/{package.name}',
        'checksum': release.hashlib.md5(package.read_bytes()).hexdigest(), 'timestamp': '2100-01-01T00:00:00Z'})
    published[0]['versions'] = with_new[0]['versions'][1:]
    (folder / package.name).write_bytes(package.read_bytes())
    offer = folder / 'manifest.json'
    install = f'/Packages/Installed/Jellyferry?assemblyGuid={GUID}'

    offer.write_text(json.dumps(with_new))
    server = Server(base + '/manifest.json')
    try:
        server.call('POST', install)
        server.expect(version + '.0')
        print(f'Clean install of {version} works.')
    finally:
        server.remove()

    offer.write_text(json.dumps(published))
    server = Server(base + '/manifest.json')
    try:
        server.call('POST', install)
        server.expect(previous)
        settings = server.call('GET', f'/Plugins/{GUID}/Configuration')
        settings.update(MaxConnections=7, PreferredLanguage='sv')
        server.call('POST', f'/Plugins/{GUID}/Configuration', settings)
        offer.write_text(json.dumps(with_new))
        task = next(t['Id'] for t in server.call('GET', '/ScheduledTasks') if t['Key'] == 'PluginUpdates')
        server.call('POST', '/ScheduledTasks/Running/' + task)
        server.expect(version + '.0')
        kept = server.call('GET', f'/Plugins/{GUID}/Configuration')
        lost = [k for k, v in settings.items() if kept.get(k) != v]
        if lost:
            sys.exit('The update changed these settings: ' + ', '.join(lost))
        print(f'Update from {previous} to {version} works and keeps the settings.')
    finally:
        server.remove()


if __name__ == '__main__':
    if len(sys.argv) != 3:
        sys.exit(__doc__)
    with tempfile.TemporaryDirectory() as temporary:
        class Quiet(http.server.SimpleHTTPRequestHandler):
            def log_message(self, *arguments):
                pass

        web = http.server.ThreadingHTTPServer(('0.0.0.0', 0), functools.partial(Quiet, directory=temporary))
        threading.Thread(target=web.serve_forever, daemon=True).start()
        test(sys.argv[1], pathlib.Path(sys.argv[2]), pathlib.Path(temporary), web.server_port)
