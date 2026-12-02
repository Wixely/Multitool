# Multitool

![Multitool banner](docs/assets/multitool-banner.png)

Multitool is the Windows home for Wixely desktop applications. It will discover supported apps, install them, compare installed and available versions, apply updates, and carry configuration forward without making every application invent its own updater.

The MVP implements the full per-user install and update transaction: catalog, GitHub and local-folder release providers, SHA-256 and length verification, safe archive extraction, journalled config backup and carry-forward, an atomic version switch, health checks, rollback, crash recovery, roll back to the previous version, and uninstall that keeps configuration.

Applications need no changes to be managed. As MCPHub does for its servers, Multitool describes each application centrally in its catalog: where releases are published, how the asset is named, which executable and processes it has, and where its settings live. The built-in entries for Shade, Bantz, CursorGoblin, Kino, portsnuffer, and MCPHub match their current GitHub releases. All six have passed adoption and are unlocked ([Adoption](docs/MANIFEST.md#adoption)). The [user catalog](#try-it-without-touching-your-profile) can add adopted entries for development.

## Repository shape

| Path | Purpose |
| --- | --- |
| `src/Multitool.Core` | Catalog contract, validation, release selection, state records, and deterministic planning; no I/O |
| `src/Multitool.Engine` | Portable side effects: providers, verified download, package inspection, the transaction engine, journal, registry, and the application service |
| `src/Multitool.App` | Portable CupriFace interface and view model |
| `src/Multitool.Desktop` | Windows host: composition, diagnostics, and snapshots |
| `tests/Multitool.Tests` | Contract, planner, transaction, rollback, recovery, and service tests |
| `docs/ARCHITECTURE.md` | Trust, transaction, configuration, recovery, and provider design |
| `docs/MANIFEST.md` | The catalog entry that describes each application, and the adoption path |
| `indexes` | The default indexes, `apps.json` and `installers.json`, and the index format |
| `external/CupriFace` | Pinned CupriFace source dependency |

## Build and inspect

Use Windows PowerShell 5.1 and .NET SDK 10.0.404 or a later .NET 10 patch.

```powershell
git submodule update --init --recursive
dotnet build Multitool.slnx -c Release
dotnet test tests/Multitool.Tests/Multitool.Tests.csproj -c Release
dotnet run --project src/Multitool.Desktop -c Release -- --doctor
```

Open the desktop shell:

```powershell
dotnet run --project src/Multitool.Desktop -c Debug
```

Render a review image without opening a window. `--doctor` and `--snapshot` use synthetic review data; `--view` picks `library`, `updates`, `history`, `settings`, or `review`:

```powershell
dotnet run --project src/Multitool.Desktop -c Release -- --snapshot artifacts/multitool.png
dotnet run --project src/Multitool.Desktop -c Release -- --snapshot artifacts/review.png --view review
```

## Try it without touching your profile

`--data-root <folder>` keeps Multitool's state, installed applications, and the `local-app-data`/`roaming-app-data` config roots under one folder. Add a `catalog.json` to `<folder>\data` with an adopted entry, pointing the local provider at a folder that contains a `releases.json` and the artifacts it names (see [Manifest](docs/MANIFEST.md#local-release-folder)):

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

VS Code includes build, test, doctor, snapshot, and desktop debug entries.

## Current boundary

- Windows per-user applications and installs are the first target.
- Update, install, and repair download, verify, and extract before the review screen appears. Nothing is stopped, backed up, or switched until the user confirms.
- Library → Add app adds any GitHub project; download links, web pages read with a CSS selector, and JSON APIs are configured in the user catalog ([Sources](docs/MANIFEST.md#sources)).
- Selecting an app in the library or an item in Browse opens its details: where it comes from and which index listed it, where it was downloaded from and its SHA-256, where its files and settings are, and its catalog or index entry as JSON. Uninstall, roll back, remove, and opening its folder or source page are there too.
- Browse searches indexes: JSON files on GitHub that say where each download comes from. Apps install into the library; installers can be run once after their download is verified. The Wixely indexes in [indexes](indexes) are the default, and anyone can publish another ([format](indexes/README.md)).
- Collections are folders, such as a USB key or a network share, that hold the newest installer of everything they collect, with superseded ones in an adjacent Archive folder. The Collections page manages the folders; what each one collects is chosen in Browse ([Installer collections](docs/MANIFEST.md#installer-collections)).
- Settings can start Multitool and any installed application, minimised, when you sign in to Windows. Entries live in the current user's `Run` key and go through `Multitool --launch`, so updates never break them ([Architecture](docs/ARCHITECTURE.md)).
- Not yet implemented: Multitool's own self-update role, shortcuts, adoption of existing portable installs, private provider credentials (Graft), and diagnostic export.
- Shade, Bantz, CursorGoblin, Kino, portsnuffer, and MCPHub are the first adoption candidates.
- GitHub Releases and private Graft releases are planned providers. A provider only supplies metadata and bytes; the core enforces the same trust and transaction policy for both.
- Multitool will not scrape arbitrary repositories, run remote scripts, guess config locations, or silently elevate.
- Linux support, machine-wide installs, background scheduling, and an optional command-line interface come after the Windows interactive flow is proven.
- Multitool is open source under the [MIT License](LICENSE).

See [Architecture](docs/ARCHITECTURE.md) for the implementation sequence and [Catalog](docs/MANIFEST.md) for how each application is described.
