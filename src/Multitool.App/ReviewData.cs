namespace Multitool.App;

/// <summary>A synthetic inventory for the doctor and snapshots, so interface states can be reviewed without touching software.</summary>
public static class ReviewData
{
    public static readonly IReadOnlyList<string> Views = ["library", "updates", "details", "browse", "indexes", "add", "collection", "history", "settings", "advanced", "review", "run", "self-update"];

    public static MultitoolModel Create(string view = "library")
    {
        var model = Library();
        if (view == "review")
        {
            model.ReviewTitle = "Update Bantz";
            model.ReviewSubtitle = "0.6.0 to 0.6.1 from GitHub Wixely/Bantz";
            model.ConfirmLabel = "Apply update";
            model.ReviewFacts =
            [
                new("Download", "31.4 MB, SHA-256 3f9a0c51d2e7 matched"),
                new("Running app", "Bantz will be asked to close, then started again"),
                new("Executable", "Bantz.exe"),
                new("Settings files", "None beside the executable"),
                new("Settings elsewhere", "Backed up before the switch: local-app-data:Bantz/settings.json"),
                new("Health check", "Must keep running for 8s; a failure restores the previous state"),
                new("Rollback", "0.6.0 and its config backup are kept"),
                new("Elevation", "Not required; installs for this Windows user only")
            ];
            model.ReviewSteps =
            [
                new("Download the release artifact", "Done", "done"),
                new("Check length, SHA-256, archive paths, and the executable", "Done", "done"),
                new("Extract into a fresh staging directory", "Done", "done"),
                new("Ask Bantz to close", "Next", ""),
                new("Back up configuration outside the install directory", "Next", ""),
                new("Validate staged files and configuration", "Next", ""),
                new("Switch the active version", "Next", ""),
                new("Run the application's health check", "Next", ""),
                new("Record the new version", "Next", "")
            ];
            model.Reviewing = true;
        }
        else
        {
            model.View = view;
        }

        if (view == "details")
        {
            model.View = "details";
            model.DetailBack = "library";
            model.DetailTitle = "Notepad++";
            model.DetailSubtitle = "Source code and text editor.";
            model.DetailInitial = "N";
            model.DetailState = "Up to date";
            model.DetailStateClass = "ready";
            model.DetailFacts =
            [
                new("Source", "GitHub notepad-plus-plus/notepad-plus-plus · https://github.com/notepad-plus-plus/notepad-plus-plus"),
                new("Defined in", "The Wixely apps index (Wixely/Multitool indexes/apps.json), copied into your catalog file when you installed it"),
                new("Download", "npp.{version}.portable.x64.zip"),
                new("Executable", "notepad++.exe"),
                new("Installed", "8.9.9.1 on 2026-11-28 10:14"),
                new("Downloaded from", "https://github.com/notepad-plus-plus/notepad-plus-plus/releases/download/v8.9.9.1/npp.8.9.9.1.portable.x64.zip"),
                new("SHA-256", "4b1e0c6f2d8a93e71c5f0a9d3e2b7c64f18a0d5e9b3c27f6a1d4e8b0c5f92a37 (matched the published checksum)"),
                new("Program folder", @"%LOCALAPPDATA%\Programs\Wixely\Notepad++\versions\8.9.9.1"),
                new("Runs", @"%LOCALAPPDATA%\Programs\Wixely\Notepad++\versions\8.9.9.1\notepad++.exe"),
                new("Settings", "None declared"),
                new("At sign-in", "Does not start")
            ];
            model.DetailActions =
            [
                DetailAction.Of("Open", "act", "open", primary: true),
                DetailAction.Of("Open folder", "open-path", "versions"),
                DetailAction.Of("Source page", "open-url", "https://github.com/notepad-plus-plus/notepad-plus-plus"),
                DetailAction.Of("View index file", "open-url", "https://github.com/Wixely/Multitool/blob/main/indexes/apps.json"),
                DetailAction.Of("Open catalog file", "open-catalog"),
                DetailAction.Of("Uninstall", "act", "uninstall")
            ];
            model.DetailTemplateNote = "This entry is in your catalog file. Edit it there to change where it downloads from or what it runs.";
            model.DetailTemplate = """
                {
                  "id": "index.notepad-plus-plus",
                  "name": "Notepad++",
                  "summary": "Source code and text editor.",
                  "provider": {
                    "kind": "github",
                    "owner": "notepad-plus-plus",
                    "repository": "notepad-plus-plus"
                  },
                  "artifact": "npp.{version}.portable.x64.zip",
                  "executable": "notepad++.exe",
                  "adopted": true
                }
                """;
        }

        if (view == "run")
        {
            model.ReviewTitle = "Run NVIDIA GeForce Game Ready driver";
            model.ReviewSubtitle = "Version 621.40 from gfwsl.geforce.com";
            model.ConfirmLabel = "Run installer";
            model.ReviewBadge = "Verified, not run";
            model.ReviewFacts =
            [
                new("Download", "942.1 MB, SHA-256 8c41d0e95a7b computed on download; gfwsl.geforce.com publishes no checksum, so only HTTPS vouches for it"),
                new("Installer", "621.40-desktop-win10-win11-64bit-international-dch-whql.exe"),
                new("Listed by", "Wixely installers (Wixely/Multitool indexes/installers.json)"),
                new("When it runs", "The installer opens with its own screens. Windows asks for permission if it needs administrator rights"),
                new("Afterwards", "Multitool does not track or uninstall what it installs. The download is removed after a day")
            ];
            model.ReviewSteps =
            [
                new("Download the installer", "Done", "done"),
                new("Check length, SHA-256, and that it is a Windows program", "Done", "done"),
                new("Start 621.40-desktop-win10-win11-64bit-international-dch-whql.exe", "Next", "")
            ];
            model.Reviewing = true;
        }

        if (view is "browse" or "indexes")
        {
            model.IndexSummary = "6 apps and 4 installers from 3 indexes.";
            model.IndexItems =
            [
                Index("Sysinternals Suite", "Every Sysinternals troubleshooting tool in one folder; opens Process Explorer.", "Microsoft · download.sysinternals.com · Wixely apps · diagnostics, processes", "app", "Install", "install"),
                Index("Notepad++", "Source code and text editor.", "Don Ho · GitHub notepad-plus-plus/notepad-plus-plus · Wixely apps · editor, text, code", "app", "In library", "library"),
                Index("NVIDIA GeForce Game Ready driver", "The current Game Ready driver for desktop GeForce RTX 20, 30, 40, and 50 series cards on Windows 10 and 11.", "NVIDIA · gfwsl.geforce.com · Wixely installers · nvidia, graphics, gpu, driver", "installer", "Run once", "run"),
                Index("PowerToys", "FancyZones, PowerRename, Color Picker, and other Windows power-user tools.", "Microsoft · GitHub microsoft/PowerToys · Wixely installers · windows, utilities", "installer", "Run once", "run"),
                Index("Rufus", "Creates bootable USB drives from ISO images.", "Pete Batard · GitHub pbatard/rufus · Wixely apps · usb, boot, iso", "app", "Install", "install", elevated: true),
                Index("Wireshark", "Network protocol analyzer.", "Wireshark Foundation · www.wireshark.org · Team tools · network, capture", "installer", "Run once", "run")
            ];
            model.IndexSources =
            [
                new() { Url = "https://raw.githubusercontent.com/Wixely/Multitool/main/indexes/apps.json", Name = "Wixely apps", Initial = "W", Detail = "Wixely/Multitool indexes/apps.json · 9 items · fetched" },
                new() { Url = "https://raw.githubusercontent.com/Wixely/Multitool/main/indexes/installers.json", Name = "Wixely installers", Initial = "W", Detail = "Wixely/Multitool indexes/installers.json · 9 items · fetched" },
                new() { Url = "https://raw.githubusercontent.com/example/tools/HEAD/indexes/installers.json", Name = "Team tools", Initial = "T", Detail = "example/tools indexes/installers.json · 1 item · saved copy · The index could not be reached.", StateClass = "warn" }
            ];
        }

        if (view == "add")
        {
            model.AddRepository = "BurntSushi/ripgrep";
            model.Detected = true;
            model.DetectedRelease = "BurntSushi/ripgrep 16.0.0";
            model.DetectedAsset = "ripgrep-16.0.0-x86_64-pc-windows-msvc.zip";
            model.DetectedOthers = "ripgrep-16.0.0-x86_64-pc-windows-gnu.zip";
            model.AddName = "ripgrep";
            model.AddArtifact = "ripgrep-{version}-x86_64-pc-windows-msvc.zip";
            model.AddExecutable = "rg.exe";
            model.AddNote = "Multitool will install this as a portable app and keep it updated. Check the executable name; for a zip it must match the program inside.";
        }

        if (view == "advanced")
        {
            model.View = "settings";
            model.AdvancedOpen = true;
            model.Scanned = true;
            model.HandInstalls =
            [
                new() { Key = "0", Name = "Kino 0.1.0", Initial = "K", IconSource = AppIcons.For("wixely.kino") ?? AppIcons.Fallback, IconDisplay = "flex", InitialDisplay = "none",
                    Detail = @"%USERPROFILE%\Downloads\kino-v0.1.0-win-x64.exe · Identical to the published v0.1.0 release.", State = "Matches release", StateClass = "ready", AdoptDisplay = "block" },
                new() { Key = "1", Name = "CursorGoblin 1.0.4", Initial = "C", IconSource = AppIcons.For("wixely.cursorgoblin") ?? AppIcons.Fallback, IconDisplay = "flex", InitialDisplay = "none",
                    Detail = @"%USERPROFILE%\Tools\CursorGoblin\CursorGoblin.exe · Version 1.0.4 (from the file), but its program is not the one v1.0.4 published.", State = "Not a release", StateClass = "warn" }
            ];
            model.DiagnosticsResult = "Saved multitool-diagnostics-20261203-1012.zip with 14 files. Open it and read it before you send it to anyone.";
        }

        if (view == "self-update")
        {
            model.ReviewTitle = "Update Multitool";
            model.ReviewSubtitle = "0.1.0 to 0.2.0 from GitHub Wixely/Multitool";
            model.ConfirmLabel = "Update and restart";
            model.ReviewFacts =
            [
                new("Download", "20.4 MB, SHA-256 7d0e5a91c3b4 matched the published checksum, and the file says it is Multitool 0.2.0"),
                new("Replaces", @"%LOCALAPPDATA%\Programs\Wixely\Multitool\Multitool.exe"),
                new("While it updates", "Multitool closes. The verified copy replaces Multitool.exe, checks that the new version starts, and opens it"),
                new("If it fails", "Multitool 0.1.0 and its settings are put back and opened again"),
                new("Your applications", "Not touched; they keep running")
            ];
            model.ReviewSteps =
            [
                new("Download Multitool and check its SHA-256 and identity", "Done", "done"),
                new("Back up Multitool's settings and close it", "Next", ""),
                new("Back up Multitool.exe and put the new version in its place", "Next", ""),
                new("Check that the new version starts, or restore the backup", "Next", ""),
                new("Open Multitool again", "Next", "")
            ];
            model.Reviewing = true;
        }

        if (view == "collection")
        {
            model.CollectionFolders =
            [
                new() { Path = @"E:\Installers", Name = "Installers", Initial = "I", Available = true, State = "Connected", StateClass = "ready", Keep = "Keeps 3 older versions",
                    Detail = @"E:\Installers · 9 items, 8 downloaded · Latest 2.1 GB · Archive 3.4 GB · updated 2026-11-27 21:40",
                    Result = "Checked 09:12: 2 to download.", ResultClass = "update" },
                new() { Path = @"\\nas\setup", Name = "setup", Initial = "S", Available = true, State = "Connected", StateClass = "ready", Keep = "Keeps 1 older version",
                    Detail = @"\\nas\setup · 4 items, 4 downloaded · Latest 1.3 GB · Archive 1.2 GB · updated 2026-11-28 09:15" },
                new() { Path = @"F:\Setup", Name = "Setup", Initial = "S", Available = false, State = "Not connected", StateClass = "warn", Keep = "",
                    Detail = @"F:\Setup · connect the drive or share to update it" }
            ];
        }

        return model;
    }

    private static MultitoolModel Library() => new()
    {
        Status = "Review data: no release provider has been contacted and no software has changed.",
        AllApps =
        [
            Row("wixely.shade", "Shade", "Desktop shading and display control", "Installed 0.9.2 · latest 0.9.2", "Up to date", "ready", "Open", "open", installed: true),
            Row("wixely.bantz", "Bantz", "Local dictation and speech tools", "Installed 0.6.0 · latest 0.6.1 · running", "Update ready", "update", "Update", "update", installed: true, update: true, previous: "0.5.4"),
            Row("wixely.cursorgoblin", "CursorGoblin", "Cursor utility", "Not installed · latest 1.0.6 · 38.8 MB", "Available", "ready", "Install", "install"),
            Row("wixely.kino", "Kino", "Desktop capture and video workspace", "Not installed · latest 0.1.0 · 48.2 MB", "Available", "ready", "Install", "install"),
            Row("wixely.portsnuffer", "portsnuffer", "Local port inspection utility", "Installed 1.2.0 · latest 1.2.0", "Up to date", "ready", "Open", "open", installed: true),
            Row("wixely.mcphub", "MCPHub", "Local MCP service manager", "GitHub answered 503 for MCPHub.", "Unavailable", "warn", "Retry", "check", attention: true)
        ],
        History =
        [
            new() { When = "2026-11-24 18:02", Title = "Update Bantz 0.6.1", Result = "Completed", ResultClass = "ready" },
            new() { When = "2026-11-20 09:41", Title = "Update Shade 0.9.3", Result = "Rolled back", ResultClass = "update", Detail = "Shade exited within 8 seconds of starting. The previous version and configuration were restored." }
        ],
        Startup =
        [
            StartupRow.For("multitool", "Multitool", AppIcons.Fallback, "Opens minimised to the taskbar", enabled: true),
            StartupRow.For("wixely.shade", "Shade", AppIcons.For("wixely.shade"), "Starts hidden in the tray", enabled: true),
            StartupRow.For("wixely.bantz", "Bantz", AppIcons.For("wixely.bantz"), "Starts hidden in the tray", enabled: false),
            StartupRow.For("wixely.portsnuffer", "portsnuffer", AppIcons.For("wixely.portsnuffer"), "Runs as administrator: Windows asks for permission at each sign-in, and it opens normally", enabled: false)
        ],
        Shortcuts =
        [
            StartupRow.For("multitool", "Multitool", AppIcons.Fallback, "Opens this Multitool", enabled: true),
            StartupRow.For("wixely.shade", "Shade", AppIcons.For("wixely.shade"), "Opens 0.9.2", enabled: true),
            StartupRow.For("wixely.bantz", "Bantz", AppIcons.For("wixely.bantz"), "Opens 0.6.0", enabled: true),
            StartupRow.For("wixely.portsnuffer", "portsnuffer", AppIcons.For("wixely.portsnuffer"), "Opens 1.2.0; Windows asks for administrator rights", enabled: false)
        ],
        SelfVersion = "Multitool 0.1.0",
        SelfState = "Update ready",
        SelfStateClass = "update",
        SelfDetail = "Multitool 0.2.0 is published. Updating closes Multitool, replaces it, checks that the new version starts, and opens it again.",
        SelfActions = [DetailAction.Of("Update to 0.2.0", "self-update", primary: true), DetailAction.Of("Releases", "release-page")],
        SelfUpdateRow = new AppRow
        {
            Id = "wixely.multitool", Name = "Multitool", Initial = "M", Summary = "Wixely application manager",
            VersionLine = "Running 0.1.0 · latest 0.2.0 · 20.4 MB", State = "Update ready", StateClass = "update",
            Action = "Update", ActionKind = "self-update", IconSource = AppIcons.Fallback, IconDisplay = "flex", InitialDisplay = "none", IsUpdate = true
        },
        Settings =
        [
            new("Multitool", "%LOCALAPPDATA%\\Programs\\Wixely\\Multitool\\Multitool.exe"),
            new("Multitool data", "%LOCALAPPDATA%\\Wixely\\Multitool"),
            new("Applications", "%LOCALAPPDATA%\\Programs\\Wixely"),
            new("Activity log", "%LOCALAPPDATA%\\Wixely\\Multitool\\multitool.log"),
            new("Architecture", "win-x64"),
            new("Catalog", "6 entries, 6 adopted")
        ]
    };

    private static AppRow Row(string id, string name, string summary, string versionLine, string state, string stateClass, string action, string actionKind,
        bool installed = false, bool update = false, bool attention = false, string? previous = null) => new AppRow
    {
        Id = id,
        Name = name,
        Initial = name[..1].ToUpperInvariant(),
        Summary = summary,
        VersionLine = versionLine,
        State = state,
        StateClass = stateClass,
        Action = action,
        ActionKind = actionKind,
        IsInstalled = installed,
        IsUpdate = update,
        NeedsAttention = attention,
        OpenDisplay = update ? "flex" : "none",
        RollbackDisplay = previous is null ? "none" : "flex",
        RollbackLabel = previous is null ? "Roll back" : $"Back to {previous}",
        UninstallDisplay = installed ? "flex" : "none"
    }.WithIcon();

    private static IndexRow Index(string name, string summary, string detail, string kind, string label, string action, bool elevated = false) => new()
    {
        Key = name,
        Name = name,
        Initial = name[..1].ToUpperInvariant(),
        Summary = summary,
        Detail = detail,
        Kind = kind,
        KindLabel = kind == "installer" ? "Installer" : elevated ? "App · admin" : "App",
        KindClass = kind == "installer" ? "update" : "ready",
        PrimaryLabel = label,
        PrimaryAction = action,
        SearchText = name + " " + summary + " " + detail
    };

    private static AppRow WithIcon(this AppRow row)
    {
        AppIcons.Apply(row);
        return row;
    }
}
