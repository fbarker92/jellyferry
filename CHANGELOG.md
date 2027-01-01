# Changelog

Each section becomes the notes of its release. Jellyfin shows the first paragraph in its plugin list. Older versions are
described under [Releases](https://github.com/fbarker92/jellyferry/releases).

## 0.12.0

Chosen users can have a library of their own for what they add, and a limit on how many devices they stream to at once. Subtitle files in a release now appear in Jellyfin. Tested only against a fake debrid server.

**Early development: this release has been tested only against a fake debrid server and made-up releases, not with a real debrid account.**

- **Own libraries:** tick **Own library** next to a user under **Who can add titles** in the settings. What they add from then on goes to folders of their own. The status page creates the libraries for these and shows who else can see them.
- **Streams at the same time:** set how many devices a user may play debrid titles on at once.
- **Subtitles:** the first time a title plays, Jellyferry puts up to eight subtitle files of its release next to it. Real-Debrid keeps these files only if they were chosen when the release was added. A setting, off by default, asks for them in new releases.

**Updating:** update the plugin and restart Jellyfin. Your settings and library stay.

Needs Jellyfin 12.4 or later. Follow the [install steps](https://github.com/fbarker92/jellyferry#install).
