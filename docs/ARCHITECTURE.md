# Architecture

## Product boundary

Multitool manages applications that explicitly opt into its contract. It is an application manager, not a general package manager: it does not search the machine for unrelated software or infer how an unknown installer works.

The first release is interactive and per-user. Applications live under `%LOCALAPPDATA%\Programs\Wixely`, while Multitool keeps its registry, operation journal, package cache, and redacted diagnostics under `%LOCALAPPDATA%\Wixely\Multitool`. Existing portable installs may be adopted only after the user confirms the detected location and Multitool validates the application identity.

## Components

```text
CupriFace desktop shell
        |
application service
        |
catalog + inventory + policy
        |
deterministic operation planner
        |
transaction executor and journal
   |          |           |
providers   app adapters  Windows integration
GitHub      discovery     process/session checks
Graft       health        atomic directory swaps
local       config carry  shortcuts and uninstall
```

`Multitool.Core` owns policy and produces an operation plan with no filesystem or network side effects. The desktop edge gathers inventory, downloads bytes through a provider, and executes the approved plan. This split keeps the dangerous part small and makes every transition testable before it changes a machine.

## Package trust

Applications ship no descriptor. Following MCPHub's model for its servers, everything Multitool knows about an application lives in its catalog entry ([Catalog](MANIFEST.md)): release source, artifact naming, executable, processes, settings, and health. A candidate release is usable only when:

1. the provider response belongs to the configured project;
2. the release channel is allowed;
3. the artifact matches the expected application and Windows architecture;
4. its declared length and SHA-256 match the downloaded bytes;
5. it contains exactly one shallowest copy of the catalog's executable, and that file is a Windows program.

The version is the release tag. Multitool does not check code signatures: every managed application is owned and released by the same owner, from repositories the catalog names. The trust anchor is the configured repository and the SHA-256 it publishes for each asset.

Provider credentials stay in Windows-protected storage and are never passed to managed applications, command lines, logs, or diagnostic bundles. A GitHub or Graft outage must leave the installed application usable.

## Install and update transaction

Every operation is journalled and resumable:

1. resolve a release and produce a reviewable plan;
2. download into a new staging directory;
3. verify length, digest, archive paths, and the executable;
4. ask the application to exit, then stop only its registered processes;
5. copy config into a versioned backup outside the install directory;
6. extract into a fresh version directory with traversal and link checks;
7. carry settings files from the previous version into the staged version;
8. validate the staged files and config;
9. atomically switch the active-version pointer;
10. restart the application if it was running, and run its health check: it must keep running, or a loopback URL must answer, within the catalog's timeout;
11. commit the new registry state and retain the previous version for rollback.

Failure before the switch removes staging. Failure after the switch restores the previous version and config backup. Recovery on the next Multitool launch reads the journal and finishes rollback before another operation begins. Cache cleanup never removes the active version, the rollback version, or an operation referenced by an incomplete journal.

Multitool updates itself with the same boundaries: staged, verified, journalled, backed up, health-checked, and rolled back. There is no second installed program. The verified download is a copy of the same `Multitool.exe`, and it runs an internal apply role after the normal process exits ([Updating Multitool](#updating-multitool)).

## Configuration

Config remains owned by each application. The catalog names where it lives, in two kinds:

- **Settings files beside the executable** (`configFiles`), as MCPHub's servers keep `{Name}.json`. Each version directory holds its own copy. An update carries the previous version's file into the staged version before the switch: JSON is merged so the user's values win, keys the new release adds come from its defaults, and keys the release no longer ships are kept. Other files are carried unchanged. The previous version directory keeps the untouched original, so rolling back needs no restore.
- **Settings outside the install directory** (`configLocations`), such as `local-app-data:Shade/settings.json`. These may be files or folders and should name only settings, not caches, models, or recordings. They are copied to a backup before every update. Applications upgrade their own settings format when they first run, so Multitool never edits these; when a started new version fails its health check, or when the user rolls back, the backup is restored.

Downgrades are blocked because an older executable may not understand settings a newer one wrote. Rolling back to the retained version is the supported way down, because it restores the settings backup taken before that version was replaced.

## Concurrency and user control

Only one mutation runs at a time. Catalog refresh and downloads may overlap, but install-directory and config changes hold a machine-local operation lock. The interface shows the exact applications that will stop, whether elevation is needed, config paths in neutral form, expected download size, restart behavior, and available rollback before confirmation.

Multitool never restarts the computer, closes an app with unsaved work, changes release channel, or elevates without a separate user decision. Nothing installs in the background. Scheduled checks only find out what is new, and a notification says so ([Background checks](#background-checks-and-notifications)).

## Implementation status

The transaction above is implemented in `Multitool.Engine.TransactionEngine`.

**Install layout.** Each application installs under `<programs>\<Name>\versions\<version>`, and `current.json` beside the versions directory is the active-version pointer. A switch writes that pointer atomically, by writing a temporary file and renaming it over the old one. Extraction staging lives in `<programs>\.staging\<operation>` so the version move is a same-volume rename.

**Two-phase flow.**
1. *Prepare* runs steps 1–3 and extracts into staging, so the review screen describes exactly what will be installed. No staged code runs during prepare.
2. *Apply* runs only after the user confirms. It stops the app, backs up outside config, carries settings files, validates, switches, restarts the app if it was running, runs the health check, and commits.

**Commit point.** The registry write is the commit point. Each record carries the operation id that wrote it, so recovery can tell a finished commit from one that needs rollback.

**Journal.** The journal is written before each mutation it describes. Recovery runs on every launch, before the catalog loads:
- prepared but unconfirmed operations are discarded;
- committed operations finish their cleanup;
- everything else is rolled back from the journal;
- every rollback step checks disk state, so it can be repeated safely.

**Running apps.** Multitool asks a running application to close with `CloseMainWindow`. If the app is still running after 20 seconds, the operation stops before any change; Multitool never force-closes it.

**Rollback to previous.** This restores the retained version and the config backup taken when that version was replaced. Uninstall removes the binaries and the registry entry, and keeps config and backups.

**Sources.** Catalog entries and collection items share one declarative source definition: GitHub, a fixed link, an HTML page with a CSS selector, a JSON API, or a local folder. AngleSharp, which CupriFace already ships, parses pages. Sources never run code. Their downloads are checked against a published SHA-256 when one exists; otherwise Multitool computes the SHA-256 and the review says so.

**Indexes.** An index is a JSON file of index items, each a source plus a name, summary, and tags. Multitool reads the listings the user has chosen; the two in the repository's `indexes` folder are the default and are compiled in as a fallback. Each listing is fetched at start-up and saved under `indexes` in the data root, and the saved copy is used when it cannot be reached. An app from an index becomes an adopted user catalog entry, `index.<id>`, and installs through the normal transaction. An installer is run once by `InstallerRunner`. It downloads into `installers` in the data root, then requires an `.exe` or `.msi` name and a matching file header. It shows a review, hashes the file again, and only then starts it through the shell. Run-once downloads are removed after a day.

**Installer collections.** The user's collection folders are listed in `settings.json`; Multitool reads a folder's contents only while it is connected, and never creates a folder whose drive is missing. A collection folder holds `collection.json`, `Latest`, `Archive\<item>\<version>`, and a hidden `.multitool` state folder. Updating resolves each item, downloads into `.multitool`, moves the replaced file to `Archive`, and moves the new one into `Latest`. A lock file stops two Multitools updating the same folder at once. Collected installers are never run.

**Start at sign-in.** Settings can start Multitool and any installed application when the user signs in, minimised. Each entry is a value in the current user's `Run` key, so no elevation is involved:

- An application's entry runs `Multitool.exe --launch <id> --minimized`, not the application's own path. The active version directory changes with every update and rollback, so the entry stays correct without being rewritten. The launch role starts the active version and exits without showing Multitool.
- Minimising happens from outside, so no application needs its own option. Multitool watches the new process's windows for a few seconds and minimises, or hides to the tray, only its main window: visible, unowned, and not a tool or click-through window. Overlays such as Shade's dimming layers and CursorGoblin's cursor keep running untouched.
- Multitool's own entry runs `Multitool.exe --minimized`. Entries are rewritten on every start if Multitool has moved, and an application's entry is removed when it is uninstalled.
- An entry switched off in Task Manager reads as off. Turning it on in Multitool clears Task Manager's mark.
- An elevated application cannot be minimised by a normal process. Windows asks for permission at each sign-in, and it opens normally.

**Start menu shortcuts.** Every installed application has a shortcut in the user's Start menu `Programs` folder, written with the shell's link object (`WindowsShortcutStore`, source-generated COM).

- **Target.** Unlike a sign-in entry, a shortcut points straight at the active version's executable, so the app's own icon and taskbar grouping are right. Every install, update, rollback, and uninstall rewrites them, even one that fails, and so does every start, so none points at a version that is gone.
- **Ownership.** `shortcuts.json` in the data root records the shortcuts Multitool made. Only those are ever changed or removed. When another program already has a shortcut with an app's name, Multitool names its own `<Name> (Multitool)`.
- **Switching off.** Settings can switch any app's shortcut off, and that is remembered in `settings.json`.
- **Multitool's own.** A released Multitool has a shortcut to itself too. A trial data root puts its shortcuts in its own `start-menu` folder.

**Background checks and notifications.** While Multitool is open, including when it starts minimised at sign-in, it checks every catalog source and its own releases on the schedule in Settings: every 6 hours by default, daily, or off. A check downloads nothing. Each new update is announced once, in one notification for everything found; `settings.json` remembers what was announced, across restarts.

The notification is a notification-area balloon, which Windows 10 and 11 show as a toast. Its icon appears only while the notification is unread, and clicking either brings Multitool forward on Updates. `WindowsDesktop` owns this on its own thread, with its own hidden window, apart from the CupriFace window. A check on first start announces updates only when Multitool started minimised, since otherwise the user is looking at the window.

**Copies installed by hand.** Settings → Advanced finds catalog applications that were installed outside Multitool ([Copies installed by hand](MANIFEST.md#copies-installed-by-hand)).

- **Identity is verified, not assumed.** A copy can be adopted only when its executable is byte for byte the one a published release contains. A bare `.exe` is matched against release digests without being run. A zip release is downloaded, verified, and its executable compared.
- **Running the copy.** The copy is asked `--version` only when its file has no version resource. It is the user's own program, and the user asked for the scan.
- **Adopting.** This installs that same release through the normal transaction, carrying `configFiles` from beside the copy. The copy itself is left where it is.

**Activity log and diagnostics.** `multitool.log` in the data root records starts, checks, operations with their duration and outcome, and self-updates. It keeps one older file, and each is at most 512 KB. Every line passes through `Redactor` before it is written.

Settings → Advanced → **Export diagnostics** writes a zip:

- **Contents:** a summary (version, Windows, architecture, settings, indexes), each app's state, `settings.json`, `registry.json`, the user catalog, `shortcuts.json`, the log, and the newest 50 operation journals and self-update journals.
- **Redaction:** every file goes through the redactor twice. A file in which the user or machine name still appears is left out and listed in `left-out.txt`.
- **Never included:** application settings and the contents of managed files.

## Updating Multitool

A released Multitool lives at `%LOCALAPPDATA%\Programs\Wixely\Multitool\Multitool.exe`. A copy run from anywhere else offers **Move to Programs**, which copies it there and restarts it from there, so updates, the Start menu, and sign-in entries have one stable path. A build from source is never replaced; only the build `eng/Package.ps1` makes (`MultitoolRelease=true`) updates itself.

Its releases are described like any catalog entry: GitHub `Wixely/Multitool`, asset `multitool-{tag}-{rid}.exe`. `SelfUpdater` journals each update under `self-update\<operation>` in the data root:

1. **Prepare.** Download the asset, verify its length and published SHA-256, check that it is a Windows program, and read its version resource without running it: the product must be `Multitool` and the version the release's. Nothing from the download has run.
2. **Confirm.** The user reviews and confirms. Multitool hashes the installed executable, copies `settings.json`, `registry.json`, the user catalog, and `shortcuts.json` to a state backup, and starts the verified copy with `--apply-update <journal>` and its own arguments, such as a trial `--data-root`. Then it closes.
3. **Apply.** The copy waits for the old process to exit and the executable to be writable, takes the operation lock, and copies the installed executable to a backup, checking its hash. It then writes itself beside the target and renames over it, so the target is never half written.
4. **Startup check.** It runs the new executable with `--verify-startup`. The bundle extracts, the renderer loads and draws a frame, and the state files are read; the result must report the expected version within 90 seconds.
5. **Commit or roll back.** On success the journal commits. Otherwise the backup executable and state files are restored. Either way the resulting Multitool is opened again with the original arguments, and it reports the outcome.

**Recovery.** Every start settles an interrupted update before anything else:

- an unconfirmed download is discarded;
- an update whose copy is still running is left to finish;
- a swapped executable that is the one now running, at the new version, commits, because it started;
- anything else is restored from the backup.

The newest backup of the replaced executable is kept. History lists Multitool's own updates beside the applications'.

**Not yet built:** Graft and credential storage.

## Diagnostics and privacy

Logs use application IDs, step names, durations, result codes, versions, and redacted provider errors. They exclude access tokens, user names, machine names, full local paths, config values, command output that may contain secrets, and the contents of managed files.

The redactor replaces known folders with their variables (`%LOCALAPPDATA%`, `%USERPROFILE%`, and so on), both as written and JSON-escaped. It replaces the user and machine names, shortens other drive and share paths to their last part, removes URL credentials and query strings, and blanks tokens and secret-like settings. Exported diagnostics receive a second redaction pass, and a leak check after it.

## Release shape

The release is one self-contained, trimmed, compressed `Multitool.exe` for win-x64, about 20 MB (`eng/Package.ps1`).

- **Single file.** `IncludeAllContentForSelfExtract` is required: Silk.NET finds SDL2 and GLFW through `Assembly.Location`, which is empty inside a bundle, so the first start extracts the bundle.
- **Trimming.** Silk.NET's window backends are kept as trimmer roots, or the window silently falls back to software rendering. `Multitool.App` is kept whole, because the doctor reads the view model by reflection. The trimmed file renders pixel-identical to the untrimmed one.
- **Checks on the published file.** Before anything is released, the packaging script checks the version resource, `--version`, the startup check, the doctor over every view, and a snapshot.

**NativeAOT exception, recorded 2026-12-03.** NativeAOT was measured and is not used. A CupriFace desktop app compiled ahead of time ships its Skia, HarfBuzz, SDL, and GLFW natives as separate files beside the executable. Measured on Multitool by CI on 2026-12-05, it builds and renders, as five files: an 18.3 MB `Multitool.exe`, plus 13.3 MB of `libSkiaSharp.dll`, `libHarfBuzzSharp.dll`, `SDL2.dll`, and `glfw3.dll`, 31.6 MB in all. That breaks the one-file boundary, and with it the update, which replaces exactly one file. The trimmed single file keeps both, and is smaller: 20.4 MB, against 53 MB untrimmed. CI's `native-aot` job still publishes and renders an AOT build on every push, without failing the run, so the decision can be revisited if CupriFace bundles its natives.

**Releasing.** Push a tag such as `v0.1.0`. `.github/workflows/release.yml` runs `eng/Verify.ps1` (NuGet audit, build, tests, doctor) and `eng/Package.ps1`. It then publishes `multitool-v0.1.0-win-x64.exe` and its `.sha256`, with the matching `CHANGELOG.md` section as the notes. GitHub records each asset's digest, which Multitool's updater requires.
