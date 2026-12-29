# WGA Raid Hub Sync

A small Windows tray app that carries data between World of Warcraft and the
[WGA Raid Hub](https://github.com/katogaming88/WGA-Raid-Hub) site. The game
can't reach the internet, so Sync does that part:

- **Into the game:** writes the team's loot priority data as a small data
  addon, which the in-game addon reads at login. This replaces pasting an
  import string with `/rcpl import`.
- **Out of the game:** after you log out, uploads what the in-game addon
  saved (vault, crests, bonus rolls) and RCLootCouncil's loot history.

## Install

Sync runs on Windows 10 or 11. You don't need anything else installed.

1. **Download it:** [WGA-Raid-Hub-Sync-Setup.exe](https://github.com/katogaming88/WGA-Raid-Hub-Sync/releases/latest/download/WGA-Raid-Hub-Sync-Setup.exe),
   always the newest version.
2. **Run it.** Sync installs for your Windows user (no administrator
   password) and opens. It's in the Start menu, and in Windows Settings >
   Apps, where you can uninstall it.

Sync checks for a new version when it starts and every hour. When there is
one, **Update available** shows in the sidebar. **Update now** there (or in the
tray menu) installs it and reopens Sync; your settings and the link to Raid Hub
stay. You can also run the newest setup by hand: quit Sync first. Uninstalling
removes the app and its start-with-Windows entry; your settings stay in
`%LOCALAPPDATA%\WGA Raid Hub Sync`.

### "Windows protected your PC"

The first time you run the setup, Windows will probably show a screen saying
**Windows protected your PC**, with only a **Don't run** button.

That's expected. Windows shows it for any app it hasn't seen many people run,
unless the app is signed with a paid certificate. Sync is new and not signed
yet. It's the app built from this repo, by the same people as Raid Hub.

To open it:

1. Click **More info**.

   <img src="docs/install/1-more-info.png" alt="Windows protected your PC, with More info marked" width="400">

2. Click **Run anyway**.

   <img src="docs/install/2-run-anyway.png" alt="The same screen after More info, with Run anyway marked" width="400">

3. Some PCs then say **The app you're trying to install isn't a
   Microsoft-verified app**. Click **Install anyway**.

   <img src="docs/install/3-install-anyway.png" alt="The app isn't a Microsoft-verified app, with Install anyway marked" width="400">

Windows remembers your choice, so you only do this once for each version.
(The pictures above show an older file name; the screens are the same.)

### After it opens

1. On **Overview**, choose **Link to Raid Hub**. The site opens in your
   browser; press **Approve** there.
2. On **Teams**, tick the teams you sync for.
3. Sync looks for your World of Warcraft folder. If it can't find it, choose
   it yourself. Then on **Game accounts**, tick the accounts to sync.

Closing the window quits Sync, and it only sends and updates data while it's
running. To keep it going, choose **Keep running in the tray** under "When I
close the window" in Settings.

It works alongside two other pieces:

| Piece | What it is |
|---|---|
| [WGA Raid Hub](https://github.com/katogaming88/WGA-Raid-Hub) | The website and its database |
| [WGA Raid Hub Addon](https://github.com/katogaming88/RCLootCouncil_PriorityLoot) | The in-game addon every raider installs |
| WGA Raid Hub Sync (this repo) | Run by team officers, at least one per team |

Raiders only install the addon. Any loot officer on a team can run Sync. One
officer is enough, because the addon shares the team's weekly data with
guildmates.

## Status

Early. Sync opens a window (Overview, Teams, Game accounts, Uploads,
Activity), and closing it quits Sync unless you choose to keep it running in
the tray. It finds your World of Warcraft folder (or lets you
choose it), and lists each game account with the characters you have linked on Raid Hub (or,
with none there, the ones played most recently) so you can tick
which ones to sync. The Settings page, at the foot of the sidebar, sets whether Sync starts with Windows,
whether it starts minimized to the tray, and what closing the window does.

**Link to Raid Hub** (on Overview) opens the site's link page in your browser.
Press Approve there and Sync keeps a device key for this computer, encrypted
with Windows' own protection in `device.key` beside `settings.json`. Teams
lists the teams where you're on the loot council, read fresh from the site, so
you can tick which to sync. Unlink (under Settings) forgets the key; if the
site stops accepting it, Sync says so and offers to link again.

**Priority data in the game.** For the team you choose (the game holds one
team's priority data at a time), Sync fetches the priority data from Raid Hub
and writes it as a small addon, `Interface\AddOns\WGA_RaidHub_Data`, which
the main addon reads at your next login or `/reload`, in place of copying the
export and running `/rcpl import`. It checks on start, when you change the
pick, every 30 minutes, and when you press Write now. It only ever
overwrites a file it wrote itself (each carries a marker, and the data file
a revision and a hash), writes to a temporary file and swaps it in, does
nothing when the data hasn't changed (except to refresh the file's time once
it is 12 hours old, so the game's "priority data is N days old" note stays
honest), and keeps the last good copy when Raid Hub can't be reached. The Uploads page shows what the last check did.

**Saved data from the game.** For each game account you tick, Sync watches
the addon's saved file (`WTF\Account\<account>\SavedVariables`). The game
writes it when you log out or `/reload`; once it has stopped changing for ten
seconds, Sync reads it and sends the characters in it to Raid Hub (your own,
and the copies guildmates shared with you). If Raid Hub can't be reached the
file stays where it is and Sync tries again after a minute, two, five, then
every fifteen. A file that is too big to send waits for the game to save it
again. Sync only reads the file; it never changes it. The Uploads page shows
what the last check did for each account.

**Activity** lists the last 50 things Sync did, newest first, with the time:
priority data written into the game, uploads that brought Raid Hub something
new, and anything that failed, with the reason. Trouble that repeats stays one
line with its latest time. The list is kept in
`settings.json`, so it's still there after a restart. Checks that found nothing
new aren't listed, unless you pressed Write now or the last try failed.

## Building

Needs Windows and the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).

```
dotnet build
dotnet test
dotnet run --project src/Sync
```

Sync keeps what you picked in `%LOCALAPPDATA%\WGA Raid Hub Sync\settings.json`.

To try linking against a local Raid Hub, set `WGA_SYNC_SITE_URL` (the new
app, for example `http://localhost:5174`) and `WGA_SYNC_API_URL` (the `sync`
function, for example `http://127.0.0.1:54321/functions/v1/sync`) before
`dotnet run`.

See [CONTRIBUTING.md](CONTRIBUTING.md) for branches, pull requests and
releases.
