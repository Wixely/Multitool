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

Multitool updates itself with the same transaction. A staged copy of `Multitool.exe` runs an internal apply role after the normal process exits, replaces the installed version, verifies startup, and either commits or rolls back. No permanently installed helper is needed.

## Configuration

Config remains owned by each application. The catalog names where it lives, in two kinds:

- **Settings files beside the executable** (`configFiles`), as MCPHub's servers keep `{Name}.json`. Each version directory holds its own copy. An update carries the previous version's file into the staged version before the switch: JSON is merged so the user's values win, keys the new release adds come from its defaults, and keys the release no longer ships are kept. Other files are carried unchanged. The previous version directory keeps the untouched original, so rolling back needs no restore.
- **Settings outside the install directory** (`configLocations`), such as `local-app-data:Shade/settings.json`. These may be files or folders and should name only settings, not caches, models, or recordings. They are copied to a backup before every update. Applications upgrade their own settings format when they first run, so Multitool never edits these; when a started new version fails its health check, or when the user rolls back, the backup is restored.

Downgrades are blocked because an older executable may not understand settings a newer one wrote. Rolling back to the retained version is the supported way down, because it restores the settings backup taken before that version was replaced.

## Concurrency and user control

Only one mutation runs at a time. Catalog refresh and downloads may overlap, but install-directory and config changes hold a machine-local operation lock. The interface shows the exact applications that will stop, whether elevation is needed, config paths in neutral form, expected download size, restart behavior, and available rollback before confirmation.

Multitool never restarts the computer, closes an app with unsaved work, changes release channel, or elevates without a separate user decision. Automatic background installation is outside the first release. Scheduled checks may later notify without applying changes.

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

**Not yet built:**
- the self-update role;
- Start menu shortcuts;
- adoption of existing portable installs;
- Graft and credential storage;
- diagnostic export;
- a NativeAOT publish check.

## Diagnostics and privacy

Logs use application IDs, step names, durations, result codes, versions, and redacted provider errors. They exclude access tokens, user names, machine names, full local paths, config values, command output that may contain secrets, and the contents of managed files. Exported diagnostics receive a second redaction pass.

## Release shape

The Windows package should be self-contained and single-file. NativeAOT is the preferred target and must be tested against CupriFace, JSON source generation, archive handling, and the self-update role. If a measured blocker remains, the first release may use a trimmed or framework-compiled self-contained executable while retaining the one-file boundary; the exception must be recorded before release.
