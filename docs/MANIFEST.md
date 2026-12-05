# Application catalog

Managed applications ship nothing for Multitool: no descriptor file, no special command-line flags. Like MCPHub's server catalog, Multitool keeps everything it needs to know about an application in one catalog entry, and relies on conventions every Wixely release already follows:

- releases are published on GitHub with a predictable asset name;
- the release tag is the version;
- the release carries a SHA-256 for the asset;
- the archive contains the executable, or the asset is the executable.

The built-in catalog is embedded from `src/Multitool.Engine/catalog.json`. A user catalog at `%LOCALAPPDATA%\Wixely\Multitool\catalog.json` can add entries or replace built-in ones; the interface labels its entries "user catalog".

## Entry format

```json
{
  "id": "wixely.shade",
  "name": "Shade",
  "summary": "Desktop shading and display control",
  "provider": { "kind": "github", "owner": "Wixely", "repository": "Shade" },
  "channel": "Stable",
  "artifact": "Shade-{version}-{rid}.zip",
  "executable": "{name}.exe",
  "processNames": [],
  "exitArguments": ["--exit"],
  "elevated": false,
  "startMinimized": "tray",
  "configFiles": [],
  "configLocations": ["local-app-data:Shade/settings.json", "local-app-data:Shade/automation.json"],
  "health": { "mode": "process", "timeoutSeconds": 8 },
  "installFolder": "Shade",
  "adopted": false
}
```

| Field | Default | Meaning |
| --- | --- | --- |
| `artifact` | `{name}-{rid}-{tag}.zip` | Release asset name. Tokens: `{name}`, `{tag}` as published (`v1.2.0`), `{version}` without the `v`, `{rid}` (`win-x64`), `{os}` (`win`), `{arch}` (`x64`). A `.zip` is extracted; a bare `.exe` is installed as `executable`. |
| `executable` | `{name}.exe` | The program inside the zip, found at any depth. The folder holding the shallowest match becomes the package root, so archives that nest a versioned folder work. Exactly one match is allowed at that depth, and it must be a Windows program. |
| `processNames` | executable name | Image names Multitool asks to close before an update. Only processes running from the install directory count. |
| `exitArguments` | none | Arguments that make the installed executable ask its running instance to quit, such as `--exit`. Tray applications hide when their window is closed, so this is tried first. Multitool then asks the window to close, and never force-closes an application. |
| `startMinimized` | `taskbar` | How the application is put out of the way when it starts at sign-in: `taskbar` minimises its main window, and `tray` hides it for applications whose tray icon brings it back. Shade, Bantz, and CursorGoblin use `tray`. |
| `elevated` | `false` | The application runs as administrator. Multitool cannot see its path or close it from a normal process, so a running copy blocks the update until the user closes it. Multitool never restarts it; Open shows the Windows elevation prompt. |
| `configFiles` | none | Settings files beside the executable, carried into each new version. JSON is merged: the user's values win, new keys come from the release defaults, and keys the release dropped are kept. |
| `configLocations` | none | Settings files or folders outside the install directory, with a named root: `local-app-data` or `roaming-app-data`. Backed up before every update, and restored on rollback. Name only settings, never caches, models, or recordings. |
| `health.mode` | `process` | After Multitool restarts a running app: `process` requires it to still be running after `timeoutSeconds`; `http` requires a loopback `url` to answer 2xx within `timeoutSeconds`; `none` skips the check. An app that was closed stays closed and is not checked. |
| `channel` | `Stable` | `Stable` skips releases marked as prereleases and versions with a prerelease suffix. `Prerelease` allows both. |
| `adopted` | `false` | Locks the entry in the interface until adoption checks pass. |

## Adoption

An entry is adopted once a run against its published releases passes on Windows, in an isolated folder:

1. install an older release;
2. seed its settings locations;
3. launch it, where that is safe;
4. update to the latest release while it runs — it must quit when asked, be restarted, and pass the health check;
5. confirm the previous version and a settings backup are kept;
6. change the settings and roll back — the backup must come back;
7. uninstall — the files must go and the settings must stay.

The run must leave the real profile's settings unchanged.

Results on 2026-11-26:

| Application | Result |
| --- | --- |
| Shade | Adopted. Full run including a running update (v1.2.0 to v1.2.4 via `--exit`). |
| Kino | Adopted. Not launched, because a development build was running; every other step passed. |
| MCPHub | Adopted. Not launched, because the live instance was running; every other step passed. |
| portsnuffer | Adopted. Never launched or restarted by Multitool, because it runs as administrator. |
| Bantz | Adopted. v0.5.5 is the first release with `--exit`. The running update passed from local builds; the published v0.5.3 to v0.5.5 update, rollback, and uninstall passed without launching. |
| CursorGoblin | Adopted. v1.0.6 is the first release with `--exit`. The running update passed from local builds; the published v1.0.5 to v1.0.6 update, rollback, and uninstall passed without launching. |

A copy of Bantz older than v0.5.5, or of CursorGoblin older than v1.0.6, cannot be asked to quit. If one is running, its first update through Multitool stops with "still running" and changes nothing; quit it from the tray and update again.

## Artwork

The Library and the sign-in settings show each application's own icon. Copies taken from each project's icon art are embedded in Multitool under `src/Multitool.App/Assets/apps/<id>.png`; an entry without one shows its initial instead.

## Sources

A source says where the latest download comes from. It is declarative configuration, never a script: Multitool fetches, selects, and verifies, and nothing from a source runs until its download has been checked. Catalog entries use it as `provider`; collection items use it as `source`.

| Kind | Fields | Version comes from |
| --- | --- | --- |
| `github` | `owner`, `repository`; the entry's `artifact` (or the item's `asset`) picks the asset | the release tag |
| `url` | `url`: a fixed download link | the `version` pattern on the link, else the server's Last-Modified date (`2026.11.5`) |
| `html` | `url` of the page; `select`, a CSS selector (default `a[href]`); `attribute` (default `href`); optional `match` regex on the link | the `version` pattern on the link, then on the link's text, else Last-Modified |
| `json` | `url` of the API; `downloadPath` and `versionPath`, such as `IDS[0].downloadInfo.DownloadURL` | `versionPath`, optionally narrowed by `version` |
| `local` | `path`: a folder with `releases.json` (development and tests) | the listed version |

`version` is a regular expression with a `version` group, such as `7z(?<version>\d+)-x64`. Web sources must use https. A redirect to a CDN does not rename the file: the name comes from the link that was found, then the server's Content-Disposition, then the final address.

Asset patterns accept `{version}`, `{tag}`, `{rid}`, `{os}`, `{arch}`, and `*` for any text, for names that carry more than the tag: PowerToys tags `v0.102.3101` but ships `PowerToysUserSetup-0.102.3101.0-x64.exe`, which `PowerToysUserSetup-*-x64.exe` matches. Executables accept `*` too.

GitHub publishes a SHA-256 for every release asset, and Multitool requires it. Web sources rarely publish one, so Multitool computes the SHA-256 on download, records it, and says so in the review and in the collection's `CONTENTS.txt`. Only HTTPS vouches for those downloads.

```json
{ "kind": "html", "url": "https://www.7-zip.org/download.html", "select": "a[href$='-x64.exe']", "version": "7z(?<version>\\d+)-x64" }
```

## Adding software

**Library → Add app** takes a GitHub project as `owner/name` or its github.com address, reads the latest stable release, and proposes:

- a name;
- an asset pattern, with the version replaced by a token or `*`;
- an executable.

Detection prefers 64-bit Windows downloads named after the project. It prefers portable zips and executables over installers, and it skips other platforms, checksums, symbols, and side downloads. Every proposal can be edited before adding.

- **Add to library** writes the entry to the user catalog as adopted, because you chose it. It is then installed and updated like the built-in apps. An added app can be removed while it is not installed.
- **Add to collection** writes it to your first collection folder instead. This suits installers, which a collection keeps but never runs.

Other sources (`url`, `html`, `json`) are added by editing the user catalog: **Open catalog file** on the same screen. The built-in Wixely suite stays the default; a user entry with the same id replaces it.

## Copies installed by hand

**Settings → Show advanced → Copies installed by hand** finds catalog applications that Multitool does not manage yet, and moves them under its management.

- **Where it looks**: Downloads, the Desktop, Documents, `Tools` and `Apps` in your profile, and `%LOCALAPPDATA%\Programs`, three folders deep. It also looks at the programs running right now. **Choose a program** checks one file you pick.
- **What matches**: the entry's executable name, and for a bare `.exe` release the downloaded file name too, such as `bantz-v0.6.0-win-x64.exe`.
- **How the version is found**: for a bare `.exe` release, the file's SHA-256 is compared with every release's published digest, so nothing is run. Otherwise the file's version resource is read. Only when it has none is the program asked with `--version`, with no window and a five-second limit.
- **How it is checked**: the release of that version is downloaded and verified against its own digest, and the executable inside it is compared byte for byte with your copy. Only an identical copy can be adopted. A modified or development build shows as **Not a release**.
- **What adopting does**: it installs that exact release through the normal review and transaction, with `configFiles` carried in from beside your copy. Settings in `configLocations` are shared already. Your copy is left where it is, running or not; delete it once the managed one works. The managed install then updates like any other.

## Indexes

**Browse** searches indexes, JSON files anyone can publish on GitHub. Apps from an index are added to the library as `index.<id>` and installed through the normal review. Installers are run once after their download is verified and reviewed. Any index item can be added to the installer collection. The defaults are `indexes/apps.json` and `indexes/installers.json` in this repository. The format and the rules Multitool enforces are in [indexes/README.md](../indexes/README.md).

## Installer collections

A collection is a folder, such as one on a USB key or a network share, that holds the newest installer of everything it collects. It works like Ninite, but collects instead of installing.

The **Collections** page is about the folders, not what is in them:

- adding a folder, or removing one, which leaves its files alone;
- whether it is connected, how many items it holds, and how much space Latest and Archive use;
- how many older versions it keeps;
- **Check** and **Update** for one folder, or **Update all**.

What a folder collects is chosen in **Browse**. With one folder, **Collect** adds the item to it. With several, the item's details list each folder, with **Add to** or **Remove from** that folder. Removing an item moves its last download into `Archive`, so nothing collected is deleted. The **Collected** filter in Browse shows what is collected anywhere.

```
<folder>\collection.json            what to collect (travels with the folder)
<folder>\Latest\                    the newest download of every item, ready to run
<folder>\Archive\<item>\<version>\  the downloads they replaced; keepArchived (default 3) per item
<folder>\CONTENTS.txt               version, SHA-256, and source of everything in Latest
<folder>\.multitool\                state and temporary downloads (hidden)
```

**Check** asks every source what is newest. **Update** downloads what changed:

- The file it replaces moves to `Archive`.
- A download whose bytes have not changed is only relabelled, never archived twice.
- Two items whose downloads share a name both stay; the second is prefixed with its item name.

A new folder starts with an empty `collection.json`. Browse writes items into it, and it can also be edited by hand:

```json
{
  "schema": 1,
  "keepArchived": 3,
  "items": [
    { "name": "PowerToys", "source": { "kind": "github", "owner": "microsoft", "repository": "PowerToys" }, "asset": "PowerToysUserSetup-*-x64.exe" },
    { "name": "Sysinternals Suite", "source": { "kind": "url", "url": "https://download.sysinternals.com/files/SysinternalsSuite.zip" } }
  ]
}
```

Item fields:

- `name`, which is also its `Archive` folder;
- `source`;
- `asset`, for GitHub;
- `fileName`, an optional name in `Latest` with `{name}` and `{version}`;
- `enabled`;
- `notes`.

## Release integrity

A release with no SHA-256 for its asset is refused. Multitool uses, in order:

1. the `digest` GitHub records for each asset;
2. a sibling asset named `<artifact>.sha256`;
3. a release-wide `SHA256SUMS` or `SHA256SUMS.txt` in `sha256sum` format.

Assets are accepted only from the configured repository's own release download URLs. Code signatures are not checked: the applications and their repositories share one owner, so the repository and its published digest are the trust anchor. Archive entries must be unique, safe relative paths, and may not contain links, drive letters, alternate streams, or reserved device names.

## Current applications

Checked on 2026-11-25 against each application's latest release. Every asset had a GitHub digest.

| Application | Asset | Executable | Settings backed up |
| --- | --- | --- | --- |
| Shade | `Shade-{version}-{rid}.zip` | `Shade.exe`, quits with `--exit` | `local-app-data:Shade/settings.json`, `automation.json` |
| Bantz | `bantz-{tag}-{rid}.exe` | installed as `Bantz.exe`, quits with `--exit` | `local-app-data:Bantz/settings.json`, `storage.json` (models are not backed up) |
| CursorGoblin | `CursorGoblin-{tag}-{rid}.zip` | `CursorGoblin.exe`, quits with `--exit` | `local-app-data:CursorGoblin/settings.txt` (the cursor cache is not backed up) |
| Kino | `kino-{tag}-{rid}.exe` | installed as `Kino.exe` | `local-app-data:Kino/settings.json` (recordings are not backed up) |
| portsnuffer | `portsnuffer-{tag}-{rid}.exe` | `portsnuffer.exe`, runs as administrator | none; its search text lives in `HKCU\Software\portsnuffer`, which Multitool does not touch |
| MCPHub | `MCPHub-{rid}-{tag}.zip` | `MCPHub.exe` | `roaming-app-data:MCPHub` |

All six install through the engine from their live releases. See [Adoption](#adoption) for which are unlocked.

## What an application can do to fit better

None of these is required, but each removes a gap. The command-line options follow Shade, which already has all of them:

- **`--exit`**: quit the running instance; exit code 0 when it has gone or was not running, 3 when it could not be reached. Shade, and now Bantz and CursorGoblin, have it. Without it, a tray application can only be updated while closed.
- **`--version`**: print the version. Multitool asks a copy installed by hand with it when the file carries no version resource ([Copies installed by hand](#copies-installed-by-hand)). A version resource in the executable is better still: it is read without running anything.
- **Raise the running window on a second launch**, with `--show`, `--hide`, and `--no-activate` for scripts. Shade and CursorGoblin raise the window; Bantz quietly exits instead.
- **A settings-root option**, such as Shade's `--settings-directory` or Bantz's `--data-root`, under one shared name. This lets adoption runs and health checks start an app without touching real settings.
- **`--help`, and documented exit codes.**
- **Keep settings apart from caches.** A small settings file or folder is cheap to back up. Mixed folders force the catalog to list individual files.
- **Expose a loopback health endpoint for server-style apps.** For example `/healthz`, as MCPHub's servers already do, so `health.mode` can be `http`.
- **Tolerate settings from a newer version.** Rollback restores the backup, but an app that ignores unknown keys is safer.

## Local release folder

The `local` provider reads a folder containing `releases.json` and the artifacts it names. It is for development and adoption testing:

```json
{
  "releases": [
    {
      "version": "v1.0.0",
      "prerelease": false,
      "assets": [ { "name": "Example-1.0.0-win-x64.zip", "sha256": "<64 hex>", "length": 123456 } ]
    }
  ]
}
```

`version` is used as the release tag.
