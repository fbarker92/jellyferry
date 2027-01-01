# Jellyferry

A Jellyfin 12 plugin that shows your debrid library as normal movies and shows, and ferries every
stream through your Jellyfin server. The debrid service sees only the server, and clients never
receive an API key or a direct link.

**Status: early development.** Playback and library sync work. You can browse for
titles, hide them and fix wrong matches as an administrator, and a status page helps with setup. It works with
Real-Debrid, TorBox, AllDebrid and Premiumize. Testing with a real Real-Debrid account has been limited, and the other
three have only been tested against a fake server built from their documentation.

## Before you use it

- All video passes through your server, so it uses your bandwidth twice: down and up.
- Real-Debrid's terms say an account is for personal use by its holder only. Streaming to other
  people may count as account sharing, even though it all comes from one IP address. Check the terms of other
  services too.
- AllDebrid does not serve the addresses of data centres and VPNs, so it may not work on a rented server.

## Install

You need Jellyfin 12.4 or later and a paid account at Real-Debrid, TorBox, AllDebrid or Premiumize. Try it on a server you can afford to
restart.

1. In Jellyfin, open **Dashboard > Plugins** and add this plugin repository:
   ```
   https://raw.githubusercontent.com/fbarker92/jellyferry/main/manifest.json
   ```
2. Install **Jellyferry** from the plugin list, then restart Jellyfin.
3. Open **Dashboard > Jellyferry status** and follow the steps there: choose your debrid service and enter its API key, create a library
   for movies and one for shows, and let it sync. The titles then appear in Jellyfin.

To use libraries you already have, add Jellyferry's `Movies` and `Shows` folders to them under **Dashboard > Libraries**
instead. The page shows where the folders are. A movie you already own then shows up twice, unless you group the two
yourself. The two anime folders are optional, see below. Sync runs every hour and after every start of Jellyfin.

## When something does not work

**Dashboard > Jellyferry status** shows, to administrators only:

- whether each debrid service accepts your key, and until when the account is premium
- whether the last sync finished, and why not
- whether each of your release sources answers. The test searches for one old film in the public domain
- what is playing, from which service, for whom, and how fast
- Jellyferry's own messages since Jellyfin started

**Copy for a bug report** copies the state and the messages. API keys, addresses and links are taken out, but names of
files and folders are not, so read it before you share it. Do not share Jellyfin's own log: it holds signed links.

## Use several accounts

You can set up one account for each service on the status page. The one you choose with **Use first** plays your videos
and receives new titles.

- **The same file in two accounts** is one version in Jellyfin. If the first service fails, even in the middle of a
  video, the stream goes on from the other one. After five minutes, Jellyferry tries the first one again. Files count
  as the same if their name and exact size match. What only one account has cannot be replaced by another.
- **New titles** go to the next account when the first is down, or has reached a limit. A release that a service
  refuses is not sent to another one.
- **If one service cannot be read**, its titles stay as they are, and the others still sync.
- **If you remove an account**, the titles that only it had leave your library after two syncs. Nothing is deleted at
  the service.

Premiumize keeps files without their torrents, so each folder or file at the top of your cloud counts as one release.

## How sync works

- The first sync asks Real-Debrid and AllDebrid about each torrent once, about two per second. Later syncs only ask
  about new ones. TorBox and Premiumize send everything in one list.
- Several versions of a movie or episode become one title with a version picker.
- A title is removed only after two complete syncs in a row, at least 15 minutes apart, without its torrent. If the service is down or
  sends an incomplete list, nothing is removed.
- Titles come from the release names. You can correct wrong ones, see below.
- Jellyfin reads a video's details the first time someone plays it, so that first start is slower.
- The folders hold small `.strm` files and a note. Each `.strm` file contains a signed link that works only on the server
  itself. Sync never changes other files in there.

## Browse for titles

**Dashboard > Jellyferry** lists popular movies and shows and lets you search. Pick a title and press
**Add**. Jellyferry takes the release with the most seeders in your default resolution and adds it to your
debrid account. If there is none, it takes the next lower resolution. If the service refuses a release or
cannot fetch it, the next one follows, up to five. Cinema recordings and 3D are left out. The title appears in
your library once the service has it. To pick one yourself, press **Choose a release**.

If you set a **Preferred language** in the settings, **Add** takes releases in other languages only when there is
nothing else. It goes by the release name, so it can be wrong. When a video has several audio tracks, Jellyfin picks
one: each user sets **Preferred audio language** under **Playback** in their own Jellyfin settings, and unticks
**Play default audio track regardless of language**.

Jellyferry comes with no release sources. To connect your own, put their addresses in its settings, one per line:

- a Torznab address with its API key, from an indexer or a local indexer manager
- the `manifest.json` address of a Stremio-style add-on, without a debrid service set up in it

Add only what you have the right to. Titles and posters come from Cinemeta, Stremio's public catalogue:
your server sends it your searches, and your browser loads the posters from its image server. Release
sources see only your server.

## Let others add titles

Only administrators can add titles at first. To let others do it, choose them in the settings under **Who can add
titles**, each with a limit for any 24 hours, or none. They then get an **Add titles** button next to the search in
Jellyfin's web client. It may take a reload to appear. Native apps have no such button, but play what was added.

- Every press of **Add** or **Try another** that adds something counts as one, also for a whole season. Titles that were
  there already and failed attempts are not counted.
- Users see only what they added themselves. Administrators see everything, with the name of the user.
- Users never see your API key, links or the addresses of your sources. They cannot change settings, move or hide
  titles, add a title you have hidden, or use **Change source**.
- The catalogue is not filtered by Jellyfin's parental controls or library access. Keep that in mind before you choose
  a child's account.

Debrid accounts are usually meant for one person. Check the terms before you share yours.

### A library for each user

Tick **Own library** next to a user, and what they add from then on goes to their own folders instead of everyone's.
Then open the status page: it creates the libraries for these folders and lists who else can see them. Jellyfin shows a
new library to everyone who may see all libraries, so press **Show it only to …** to change that. Administrators always
see everything.

- What was in the account before stays where it was. If two users add the same title, each has it in their own library.
- Anime is not kept apart in these libraries. If you hide a title, it is hidden for everyone.
- If you untick it again, the titles move to everyone's folders, so everyone can see them.

### A limit on streams

Under **Streams at the same time**, set how many devices a user may play debrid titles on at once. At the limit,
Jellyfin's web client says that the title cannot be played due to rate limits. This is meant for a household, not as
protection: an app that does not ask the server before it plays gets past it, and so can two devices that start at the same moment.

## Subtitles

Subtitles inside a video work as in any other file. If a release has separate subtitle files (`.srt`, `.ass`, `.ssa` or
`.vtt`), Jellyferry fetches up to eight the first time the title plays and puts them next to it. The viewer's subtitle
language comes first, then your preferred language, then English. They are deleted together with the title.

Real-Debrid only keeps the files that were chosen when a release was added. **Ask Real-Debrid for subtitle files too**
does that for new releases. It is off by default and not tested with a real account: Real-Debrid may pack several files
into an archive, which cannot be played.

## Choose what is shown

The settings offer two modes. **Everything in the account** is the default. With **Only what I pick**, Jellyfin
shows the titles you added on the browse page and those you choose to show. New titles from elsewhere start hidden.

**Your titles** on the browse page lists the whole account. **Hide** takes a title out of Jellyfin at the next sync
and **Show** brings it back. Your torrents are never deleted. In our tests, watched status survived both.

## Fix a wrong match

If a title is wrong, press **Fix match** next to it under **Your titles**. Search for the right title, or type it with
its year, then save. If you leave all files ticked, releases that turn up later with the same wrong name are corrected
too. You can also tick only some files, and change their season and episode. **Undo fix** goes back to what the names say.

Files whose names say too little are counted above the list. **Sort them** lets you give them a title.

This corrects which title Jellyferry sees. If Jellyfin shows the wrong poster for a right title, use **Identify** in
Jellyfin.

## Resolution per device

The settings hold one default resolution, and you can set another for a device or a user. A device's setting wins
over the user's. **Add** then adds one release for each resolution in use, and every device plays its own version
first. More resolutions mean more torrents in your debrid account. Titles you added before keep the versions
they have, and if a title is also there as an ordinary file, its order stays as Jellyfin has it.

## Change the source

If a release is bad, open the menu of the movie, episode or season and choose **Change source**. While a video
plays, the same entry is in the player's settings menu (the gear). You can switch to another version in your
library, or use a new release: the video goes on while the service fetches it, then changes over at the same spot.
A release you choose this way plays first from then on, among those of the same resolution. The old one stays.

This works for administrators in Jellyfin's web client and in apps that are built on it. Native apps, such as the one for
Android TV, have their own menus that a plugin cannot change. There, stop the video and pick another version on the
title's page. Jellyferry adds the entry as your server sends the web page, so no files of Jellyfin are changed. You
can turn it off in the settings.

## Keep anime apart

There are two folders for anime, and you decide in Jellyfin how they are shown:

- **Two libraries:** add `Anime` as a **Shows** library and `Anime Movies` as a **Movies** library. One of them is
  fine too.
- **One library:** add both folders to one library of the type **Mixed Movies and Shows**.

The next sync moves your anime there. Until a folder is in a library, its anime stays with your other titles.

Jellyferry counts a title as anime if it is animation and Japan is its first country. To find out, it looks up
your titles in Cinemeta, but only once an anime folder is in a library. A title that Cinemeta does not know, or
that could be either of two titles, counts as anime if its file is named the way fan-subtitled anime is.

To decide yourself, choose the library when you add a release, or later under **Your titles** on the
browse page. Your choice always wins, and applies to all episodes and versions of the title.

## The cloud on posters

Titles that stream from a debrid service get a small cloud in the bottom left corner of their posters and episode
pictures. Your server draws it as it sends the picture, so your artwork files stay as they are. A title that you
also own as a file shows the cloud only if the streamed version is its main one. You can turn the cloud off in
the settings.

## Develop

You need Docker only; the .NET 10 SDK runs in a container.

```sh
dev/dotnet.sh test    # tests, against a fake debrid server
dev/up.sh             # Jellyfin 12.4 at http://localhost:8096, login in dev/dev.env
```

To release a version, raise it in `Directory.Build.props`, describe it in `CHANGELOG.md`, and push a tag like `v1.2.3` on
`main`. GitHub Actions then runs the tests, installs the package on a clean Jellyfin and updates another from the
version before, publishes the release and adds it to `manifest.json`. `dev/release.py` and `dev/install-test.py` do the
same steps on your computer.

To reach the test server from a phone or TV, run `JELLYFERRY_BIND=0.0.0.0 dev/up.sh`. The login is
public, so do this only on a network you trust.

| Folder | Contents |
|---|---|
| `src/Jellyferry.Core` | Debrid providers, library sync, browsing, URL signing and relay. No Jellyfin code. |
| `src/Jellyfin.Plugin.Jellyferry` | The thin Jellyfin layer: settings, sync task, endpoints, and hiding the relay from clients. |
| `tests/Jellyferry.FakeDebrid` | Fake debrid server, with the APIs of all four services, for tests and local use. |

## Licence

GPL-3.0
