#!/bin/sh
# Builds the plugin, starts the local test server and syncs a made-up debrid account into it.
set -eu
cd "$(dirname "$0")"
. ./dev.env
mkdir -p run/config run/cache run/plugin run/fake run/media

./dotnet.sh publish src/Jellyfin.Plugin.Jellyferry -c Release -o dev/run/publish
cp run/publish/Jellyfin.Plugin.Jellyferry.dll run/publish/Jellyferry.Core.dll run/plugin/
./dotnet.sh publish tests/Jellyferry.FakeDebrid -c Release -o dev/run/fake

ffmpeg() {
  docker run --rm --entrypoint /usr/lib/jellyfin-ffmpeg/ffmpeg -v "$PWD/run/media:/media" jellyfin/jellyfin:12.4 \
    -v error -y -f lavfi -i testsrc2=s=1280x720:r=24:d=300 -f lavfi -i sine=440:d=300 "$@"
}
[ -f "run/media/Direct Test (2020).mp4" ] || ffmpeg -c:v libx264 -preset veryfast -b:v 3M -g 48 -pix_fmt yuv420p -c:a aac "/media/Direct Test (2020).mp4"
[ -f "run/media/Transcode Test (2021).mkv" ] || ffmpeg -c:v mpeg2video -b:v 6M -g 24 -c:a ac3 "/media/Transcode Test (2021).mkv"

cp library.txt run/media/library.txt
docker compose up -d --force-recreate
url=http://localhost:8096
until curl -fsS "$url/System/Info/Public" 2>/dev/null | grep -q '"Version"'; do sleep 1; done

auth='MediaBrowser Client="dev", Device="dev", DeviceId="dev", Version="1"'
post() { curl -fsS -X POST -H "Authorization: $auth" -H 'Content-Type: application/json' "$@"; }
if curl -fsS "$url/System/Info/Public" | grep -q '"StartupWizardCompleted":false'; then
  until curl -fsS "$url/Startup/User" >/dev/null 2>&1; do sleep 1; done
  post "$url/Startup/Configuration" -d '{"UICulture":"en-US","MetadataCountryCode":"US","PreferredMetadataLanguage":"en"}'
  post "$url/Startup/User" -d "{\"Name\":\"$DEV_USER\",\"Password\":\"$DEV_PASSWORD\"}"
  post "$url/Startup/Complete"
fi
token=$(post "$url/Users/AuthenticateByName" -d "{\"Username\":\"$DEV_USER\",\"Pw\":\"$DEV_PASSWORD\"}" | sed 's/.*"AccessToken":"\([^"]*\)".*/\1/')
auth="$auth, Token=\"$token\""
plugin=$(sed -n 's/.*Guid.Parse("\([^"]*\)").*/\1/p' ../src/Jellyfin.Plugin.Jellyferry/Plugin.cs)
post "$url/Plugins/$plugin/Configuration" -d '{"Accounts":[{"Service":"rd","ApiKey":"fake-key"}],"ReleaseSources":["http://fakedebrid:8080/addon/manifest.json","http://fakedebrid:8080/torznab/api?apikey=source-key"]}'

root=/config/jellyferry
mkdir -p run/config/jellyferry/Movies run/config/jellyferry/Shows
add_library() {
  curl -fsS -H "Authorization: $auth" "$url/Library/VirtualFolders" | grep -q "$root/$1" ||
    post "$url/Library/VirtualFolders?name=Debrid%20$1&collectionType=$2&paths=$root/$1&refreshLibrary=false" -d '{"LibraryOptions":{"EnableInternetProviders":false}}'
}
add_library Movies movies
add_library Shows tvshows

# Jellyfin derives a task's ID from its class name, so this never changes.
post "$url/ScheduledTasks/Running/b5fa39df8ba601fd6d43f2ca85c3417a"
echo "Ready: $url (login in dev/dev.env). New titles take up to a minute to appear."
