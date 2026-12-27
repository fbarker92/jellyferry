# Jellyferry

A Jellyfin 12 plugin that shows your debrid library as normal movies and shows, and ferries every
stream through your Jellyfin server. The debrid service sees only the server, and clients never
receive an API key or a direct link.

**Status: early development.** Playback works, but there is no library sync yet: you add each movie by
hand. So far it has only been tested against a fake debrid server, not a real Real-Debrid account.

## Before you use it

- All video passes through your server, so it uses your bandwidth twice: down and up.
- Real-Debrid's terms say an account is for personal use by its holder only. Streaming to other
  people may count as account sharing, even though it all comes from one IP address.

## Install

You need Jellyfin 12 and a premium Real-Debrid account. Try it on a server you can afford to restart.

1. Download `jellyferry_0.1.0.0.zip` from [Releases](https://github.com/fbarker92/jellyferry/releases).
2. In Jellyfin's `plugins` folder, create a folder named `Jellyferry_0.1.0.0` and unzip the two DLLs into
   it. The `plugins` folder is `/config/plugins` in the official Docker image and usually
   `/var/lib/jellyfin/plugins` on Linux. The user that runs Jellyfin must be able to write to the new folder.
3. Restart Jellyfin.
4. Open **Dashboard > Plugins > Jellyferry > Settings** and enter your Real-Debrid API key.

To remove it, delete that folder and restart.

## Add a movie

Create a Jellyfin API key under **Dashboard > API Keys**, then run this on any machine with `curl`:

```sh
url=http://your-server:8096
auth='Authorization: MediaBrowser Token="your-jellyfin-api-key"'

curl -H "$auth" "$url/Jellyferry/Torrents"                  # find the torrent's id
curl -H "$auth" "$url/Jellyferry/Torrents/TORRENT_ID/Files" # find the video's id, such as rd-ABC-1
curl -H "$auth" "$url/Jellyferry/Files/FILE_ID/Strm" > "Movie Name (2020).strm"
```

Put the `.strm` file in a folder that belongs to one of your movie libraries, such as
`Movie Name (2020)/Movie Name (2020).strm`, and scan the library. The file contains a signed link that
works only on the server itself. If you change Jellyfin's port or base URL, create the file again.

## Develop

You need Docker only; the .NET 10 SDK runs in a container.

```sh
dev/dotnet.sh test    # tests, against a fake debrid server
dev/up.sh             # Jellyfin 12.4 at http://localhost:8096, login in dev/dev.env
```

To reach the test server from a phone or TV, run `JELLYFERRY_BIND=0.0.0.0 dev/up.sh`. The login is
public, so do this only on a network you trust.

| Folder | Contents |
|---|---|
| `src/Jellyferry.Core` | Real-Debrid provider, URL signing and relay. No Jellyfin code. |
| `src/Jellyfin.Plugin.Jellyferry` | The thin Jellyfin layer: settings, endpoints, and hiding the relay from clients. |
| `tests/Jellyferry.FakeDebrid` | Fake Real-Debrid server for tests and local use. |

## Licence

GPL-3.0
