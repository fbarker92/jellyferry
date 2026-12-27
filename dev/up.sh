#!/bin/sh
# Builds the plugin, starts the local test server and creates two .strm test movies.
set -eu
cd "$(dirname "$0")"
. ./dev.env
mkdir -p run/config run/cache run/library run/plugin run/fake run/media

./dotnet.sh publish src/Jellyfin.Plugin.Jellyferry -c Release -o dev/run/publish
cp run/publish/Jellyfin.Plugin.Jellyferry.dll run/publish/Jellyferry.Core.dll run/plugin/
./dotnet.sh publish tests/Jellyferry.FakeDebrid -c Release -o dev/run/fake

ffmpeg() {
  docker run --rm --entrypoint /usr/lib/jellyfin-ffmpeg/ffmpeg -v "$PWD/run/media:/media" jellyfin/jellyfin:12.4 \
    -v error -y -f lavfi -i testsrc2=s=1280x720:r=24:d=300 -f lavfi -i sine=440:d=300 "$@"
}
[ -f "run/media/Direct Test (2020).mp4" ] || ffmpeg -c:v libx264 -preset veryfast -b:v 3M -g 48 -pix_fmt yuv420p -c:a aac "/media/Direct Test (2020).mp4"
[ -f "run/media/Transcode Test (2021).mkv" ] || ffmpeg -c:v mpeg2video -b:v 6M -g 24 -c:a ac3 "/media/Transcode Test (2021).mkv"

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
post "$url/Plugins/$plugin/Configuration" -d '{"RealDebridApiKey":"fake-key"}'

for pair in "0:Direct Test (2020)" "1:Transcode Test (2021)"; do
  name=${pair#*:}
  mkdir -p "run/library/$name"
  curl -fsS -H "Authorization: $auth" "$url/Jellyferry/Files/rd-FAKE000${pair%%:*}-2/Strm" > "run/library/$name/$name.strm"
done
curl -fsS -H "Authorization: $auth" "$url/Library/VirtualFolders" | grep -q Movies ||
  post "$url/Library/VirtualFolders?name=Movies&collectionType=movies&paths=/library&refreshLibrary=false" -d '{"LibraryOptions":{"EnableInternetProviders":false}}'
post "$url/Library/Refresh"
echo "Ready: $url (login in dev/dev.env)"
