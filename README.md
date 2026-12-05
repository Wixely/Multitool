# Multitool

![Multitool banner](docs/assets/multitool-banner.png)

Multitool is the Windows home for Wixely desktop applications. It installs them, keeps them up to date, carries their settings forward, and rolls an update back when the new version fails, without any application needing an updater of its own.

## Get it

Download `multitool-v<version>-win-x64.exe` from [Releases](https://github.com/Wixely/Multitool/releases) and run it. You need Windows 10 or 11 (x64), but no installer and no administrator rights. Check the file against the `.sha256` beside it if you like.

On first run, **Settings → Move to Programs** puts Multitool in `%LOCALAPPDATA%\Programs\Wixely\Multitool`, adds it to the Start menu, and gives its updates one place to find it.

## What it does

- **Library.** Installs and updates Shade, Bantz, CursorGoblin, Kino, portsnuffer, and MCPHub, and any GitHub project you add with **Add app**.
  - Every download is checked against its published SHA-256 and shown for review before anything changes.
  - An update asks the running app to quit, backs up its settings, carries settings files into the new version, and switches over atomically. It then checks that the new version keeps running, and restores the previous version and settings if it does not.
  - The previous version is kept, so **Back to** rolls back at any time. Uninstall keeps your settings.
- **Details.** Selecting an app or a Browse item shows:
  - where it comes from and which index listed it;
  - the download it was installed from, with its SHA-256;
  - where its program and settings files are;
  - its catalog or index entry as JSON.
- **Browse.** Searches indexes, JSON files on GitHub that say where each download comes from.
  - Apps install into the library. Installers can be run once, after their download is verified.
  - The Wixely indexes in [indexes](indexes) are the default, and anyone can publish another ([format](indexes/README.md)).
- **Collections.** Folders, such as a USB key or a network share, that hold the newest installer of everything you collect, with replaced versions in an Archive folder beside them ([Installer collections](docs/MANIFEST.md#installer-collections)).
- **Updates and notifications.** While Multitool is open, it checks every 6 hours (or daily, or not at all), including when it was started minimised at sign-in. When it finds an update, a Windows notification says so. Nothing downloads or installs until you review it.
- **Start at sign-in.** Starts Multitool and any installed app minimised when you sign in. The entries live in your own `Run` key and go through `Multitool --launch`, so updates never break them.
- **Start menu.** A shortcut for every installed app, pointing at the version that is installed now. Each can be switched off in Settings.
- **Updating Multitool.** When a newer Multitool is published, it appears in Updates.
  - Updating downloads and verifies it, then closes Multitool. The new file takes its place and is checked to start, and Multitool opens again.
  - If the new version does not start, the old one and its settings are put back.
- **Settings → Show advanced:**
  - **Copies installed by hand.** Finds apps you downloaded yourself and checks each against its published release. An identical copy can be adopted: Multitool installs that same release under its management, carrying its settings files in ([how](docs/MANIFEST.md#copies-installed-by-hand)).
  - **Export diagnostics.** Saves a zip of Multitool's settings, journals, and activity log for someone helping you. Your user and computer names, folder paths, and anything like a token are removed first; application settings are never included.

Multitool will not scrape arbitrary repositories, run remote scripts, guess where settings live, or elevate without asking. It installs for the current Windows user only.

## Repository shape

| Path | Purpose |
| --- | --- |
| `src/Multitool.Core` | Catalog contract, validation, release selection, state records, and deterministic planning; no I/O |
| `src/Multitool.Engine` | Portable side effects: providers, verified download, package inspection, the transaction engine, journal, registry, the self-updater, shortcuts, adoption, diagnostics, and the application service |
| `src/Multitool.App` | Portable CupriFace interface and view model |
| `src/Multitool.Desktop` | Windows host: composition, the update roles, sign-in entries, Start menu shortcuts, notifications, the doctor, and snapshots |
| `tests/Multitool.Tests` | Contract, planner, transaction, rollback, recovery, self-update, adoption, diagnostics, and service tests |
| `eng` | `Verify.ps1` (audit, build, test, doctor) and `Package.ps1` (publish and smoke test the release) |
| `.github/workflows` | CI on every push, a NativeAOT measurement, and the tag-driven release |
| `docs/ARCHITECTURE.md` | Trust, transaction, configuration, recovery, self-update, and release design |
| `docs/MANIFEST.md` | The catalog entry that describes each application, sources, collections, and adoption |
| `indexes` | The default indexes, `apps.json` and `installers.json`, and the index format |
| `external/CupriFace` | Pinned CupriFace source dependency |
| `CHANGELOG.md` | Release notes; the release workflow publishes the section for the tagged version |

## Build and inspect

Use .NET SDK 10.0.404 or a later .NET 10 patch, and Windows PowerShell 5.1 or PowerShell 7.

```powershell
git submodule update --init --recursive
dotnet build Multitool.slnx -c Release
dotnet test tests/Multitool.Tests/Multitool.Tests.csproj -c Release
dotnet run --project src/Multitool.Desktop -c Release -- --doctor
```

`eng/Verify.ps1` runs the same steps with a NuGet vulnerability audit, as CI does.

Open the desktop shell:

```powershell
dotnet run --project src/Multitool.Desktop -c Debug
```

A build from source reports itself as a development build and never replaces itself; only the released file updates itself.

Render a review image without opening a window. `--doctor` and `--snapshot` use synthetic review data. `--view` picks one of `library`, `updates`, `details`, `browse`, `indexes`, `add`, `collection`, `history`, `settings`, `advanced`, `review`, `run`, or `self-update`:

```powershell
dotnet run --project src/Multitool.Desktop -c Release -- --snapshot artifacts/multitool.png
dotnet run --project src/Multitool.Desktop -c Release -- --snapshot artifacts/review.png --view review
```

Build the release file the way the release workflow does:

```powershell
./eng/Package.ps1 -Version 0.1.0
```

It publishes the trimmed single-file `Multitool.exe`, then runs the published file's version check, startup check, doctor, and a snapshot. It writes `artifacts/release/multitool-v0.1.0-win-x64.exe` and its `.sha256`. To release, push the tag `v0.1.0` ([Release shape](docs/ARCHITECTURE.md#release-shape)).

VS Code includes build, test, doctor, snapshot, and desktop debug entries.

## Command line

| Option | What it does |
| --- | --- |
| `--minimized` | Start minimised to the taskbar, as the sign-in entry does |
| `--launch <id>` | Start an installed application's active version and exit, without showing Multitool |
| `--data-root <folder>` | Keep all state, installs, Start menu shortcuts, and config roots under one folder |
| `--version` | Print `Multitool <version>` |
| `--doctor` | Check every review view with CupriDoctor |
| `--snapshot <png> [--view <name>]` | Render a review view to an image |

`--apply-update` and `--verify-startup` are the internal roles of an update, run by Multitool itself.

## Try it without touching your profile

`--data-root <folder>` keeps Multitool's state, installed applications, Start menu shortcuts, and the `local-app-data`/`roaming-app-data` config roots under one folder. Add a `catalog.json` to `<folder>\data` with an adopted entry, pointing the local provider at a folder that contains a `releases.json` and the artifacts it names (see [Manifest](docs/MANIFEST.md#local-release-folder)):

```json
{
  "schema": 1,
  "apps": [
    {
      "id": "wixely.example",
      "name": "Example",
      "summary": "Local test package",
      "provider": { "kind": "local", "path": "C:\\Releases\\Example" },
      "artifact": "Example-{version}-{rid}.zip",
      "adopted": true
    }
  ]
}
```

```powershell
dotnet run --project src/Multitool.Desktop -c Debug -- --data-root C:\Temp\multitool-trial
```

Without `--data-root`, the same user catalog is read from `%LOCALAPPDATA%\Wixely\Multitool\catalog.json`.

## Where things live

| What | Where |
| --- | --- |
| Multitool | `%LOCALAPPDATA%\Programs\Wixely\Multitool\Multitool.exe`, after **Move to Programs** |
| Applications | `%LOCALAPPDATA%\Programs\Wixely\<Name>\versions\<version>`, with `current.json` naming the active one |
| Multitool's state | `%LOCALAPPDATA%\Wixely\Multitool`: `settings.json`, `registry.json`, the user `catalog.json`, `journal`, `backups`, `self-update`, and `multitool.log` |
| Shortcuts | Your Start menu `Programs` folder; `shortcuts.json` records which ones Multitool made |
| Sign-in entries | `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` |

## Boundaries

- Windows, per-user installs, x64. Linux, machine-wide installs, and a command-line interface for managing apps would come later.
- Releases come from GitHub, plain download links, web pages read with a CSS selector, JSON APIs, or a local folder ([Sources](docs/MANIFEST.md#sources)). Private Graft releases with stored credentials are not built.
- Checks run while Multitool is open. Nothing is scheduled to run while it is closed, and nothing installs without your confirmation.
- Updates to applications that run as administrator, such as portsnuffer, need you to close them first; Multitool never elevates.

See [Architecture](docs/ARCHITECTURE.md) for how it works and [Catalog](docs/MANIFEST.md) for how each application is described.

Multitool is open source under the [MIT License](LICENSE).
