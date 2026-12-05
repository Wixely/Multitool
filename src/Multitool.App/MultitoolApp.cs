using CupriFace;
using Multitool.Core;
using Multitool.Engine;
using SkiaSharp;

namespace Multitool.App;

public sealed class MultitoolApp : CupriApp
{
    private readonly MultitoolService? service;
    private readonly IDesktopIntegration? desktop;
    private readonly bool startedMinimized;
    private readonly MultitoolModel model;
    private CupriDocument? document;
    private PreparedOperation? prepared;
    private PreparedInstaller? preparedInstaller;
    private PreparedSelfUpdate? preparedSelf;
    private string? pendingUninstall;

    /// <summary>Review mode: synthetic data for one view, no provider or filesystem access.</summary>
    public MultitoolApp(string reviewView = "library")
    {
        model = ReviewData.Create(reviewView);
    }

    /// <param name="startedMinimized">Started at sign-in: updates found by the first check are announced, since nobody is looking at the window.</param>
    public MultitoolApp(MultitoolService service, IDesktopIntegration? desktop = null, bool startedMinimized = false)
    {
        this.service = service;
        this.desktop = desktop;
        this.startedMinimized = startedMinimized;
        model = new MultitoolModel();
    }

    public override string Title => "Multitool";
    public override int Width => 1120;
    public override int Height => 760;
    public override SKColor Background => new(0x0a, 0x0c, 0x0d);
    public override bool DarkWindowChrome => true;
    public override object Model => model;
    public override byte[]? Icon => EmbeddedAsset("Assets/multitool-icon.png").ReadBytes();

    public override void Configure(CupriDocument document)
    {
        this.document = document;

        document.OnClick(".refresh", _ => CheckForUpdates());
        document.OnClick(".nav", info =>
        {
            if (info.Element.GetAttribute("data-view") is not { } view)
                return;

            // Leaving a pending review cancels it, as the Cancel button would; nothing has changed yet.
            if (model.Reviewing)
                CancelReview();
            model.View = view;
            if (view == "collection")
                ShowCollections();
        });
        document.OnClick(".act", info => Act(info.Element.GetAttribute("data-id"), info.Element.GetAttribute("data-action")));
        document.OnClick(".confirm", _ => Confirm());
        document.OnClick(".startup-toggle", info => ToggleStartup(info.Element.GetAttribute("data-key")));
        document.OnClick(".add-app", _ => OpenAdd());
        document.OnClick(".detect", _ => Detect());
        document.OnClick(".add-library", _ => AddToLibrary());
        document.OnClick(".add-collection", _ => AddToCollection());
        document.OnClick(".cancel-add", _ => model.View = "library");
        document.OnClick(".open-catalog", _ => OpenPath(service?.EnsureUserCatalog()));
        document.OnClick(".add-folder", _ => AddCollectionFolder());
        document.OnClick(".update-all", _ => UpdateCollections(null, update: true));
        document.OnClick(".folder-act", info => FolderAct(info.Element.GetAttribute("data-path"), info.Element.GetAttribute("data-action")));
        document.OnClick(".cancel", _ => CancelReview());
        document.OnClick(".lib-card", info => ShowAppDetails(info.Element.GetAttribute("data-id"), "library"));
        document.OnClick(".index-card", info => ShowIndexDetails(info.Element.GetAttribute("data-key")));
        document.OnClick(".detail-act", info => DetailCommand(info.Element.GetAttribute("data-command"), info.Element.GetAttribute("data-argument")));
        document.OnClick(".index-act", info => IndexAct(info.Element.GetAttribute("data-key"), info.Element.GetAttribute("data-action")));
        document.OnClick(".index-filter", info => model.IndexFilter = info.Element.GetAttribute("data-filter") ?? "all");
        document.OnClick(".manage-indexes", _ => model.View = "indexes");
        document.OnClick(".back-index", _ => model.View = "browse");
        document.OnClick(".add-index", _ => AddIndex());
        document.OnClick(".remove-index", info => RemoveIndex(info.Element.GetAttribute("data-url")));
        document.OnClick(".restore-indexes", _ => RestoreIndexes());
        document.OnClick(".refresh-indexes", _ => RefreshIndexes());
        document.OnClick(".self-act", info => SelfCommand(info.Element.GetAttribute("data-command")));
        document.OnClick(".shortcut-toggle", info => ToggleShortcut(info.Element.GetAttribute("data-key")));
        document.OnClick(".check-every", info => SetCheckHours(info.Element.GetAttribute("data-hours")));
        document.OnClick(".notify-toggle", _ => ToggleNotifications());
        document.OnClick(".advanced-toggle", _ => model.AdvancedOpen = !model.AdvancedOpen);
        document.OnClick(".scan-copies", _ => FindHandInstalls());
        document.OnClick(".choose-copy", _ => ChooseHandInstall());
        document.OnClick(".adopt", info => Adopt(info.Element.GetAttribute("data-key")));
        document.OnClick(".export-diagnostics", _ => ExportDiagnostics());

        if (service is not null)
        {
            model.Status = "Starting.";
            if (desktop is not null)
                desktop.NotificationClicked += () => Post(() =>
                {
                    if (!model.Reviewing)
                        model.View = "updates";
                });

            Run("Checking for interrupted operations", async () =>
            {
                var messages = await Task.Run(service.Start).ConfigureAwait(false);
                Post(() =>
                {
                    model.Status = messages.Count > 0 ? string.Join(" ", messages) : "Ready. No software changes have been made.";
                    ShowIndexes(service.Indexes.Cached());
                });
                await CheckAsync().ConfigureAwait(false);

                // What recovery found, such as an update of Multitool that just finished, stays in front of the check's result.
                if (messages.Count > 0)
                    Post(() => model.Status = $"{string.Join(" ", messages)} {model.Status}");
                if (startedMinimized)
                    Announce();
                else
                    service.TakeNewUpdates();
                var indexes = await service.Indexes.RefreshAsync(CancellationToken.None).ConfigureAwait(false);
                Post(() => ShowIndexes(indexes));
                _ = Task.Run(BackgroundChecksAsync);
            });
        }
    }

    // ---- background checks --------------------------------------------------------------------

    /// <summary>
    /// Checks on the schedule in Settings for as long as Multitool runs. Checking downloads nothing; it
    /// only finds out what is new, and a notification says so.
    /// </summary>
    private async Task BackgroundChecksAsync()
    {
        while (true)
        {
            await Task.Delay(TimeSpan.FromMinutes(1)).ConfigureAwait(false);
            try
            {
                var hours = service!.Settings().CheckHours;
                if (hours == 0 || service.LastChecked is { } last && DateTimeOffset.Now - last < TimeSpan.FromHours(hours))
                    continue;

                await service.CheckForUpdatesAsync(CancellationToken.None).ConfigureAwait(false);
                Post(Reload);
                Announce();
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                // A failed background check is retried on the next schedule; the app stays usable.
                service!.Log.Write($"background check failed: {exception.GetType().Name}");
            }
        }
    }

    /// <summary>Shows one notification naming the updates nobody has been told about yet.</summary>
    private void Announce()
    {
        var fresh = service!.TakeNewUpdates();
        if (fresh.Count == 0 || desktop is null || !service.Settings().Notifies)
            return;

        var names = fresh.Count switch
        {
            1 => fresh[0],
            2 => $"{fresh[0]} and {fresh[1]}",
            _ => $"{string.Join(", ", fresh.Take(fresh.Count - 1))}, and {fresh[^1]}"
        };
        desktop.Notify(fresh.Count == 1 ? "An update is ready" : $"{fresh.Count} updates are ready", $"{names}. Open Multitool to review {(fresh.Count == 1 ? "it" : "them")}; nothing is installed until you confirm.");
    }

    private void SetCheckHours(string? value)
    {
        if (!int.TryParse(value, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var hours))
            return;
        if (service is null)
        {
            model.CheckEveryHours = hours;
            return;
        }

        Attempt(() => service.UpdateSettings(saved => saved with { CheckEveryHours = hours }),
            hours == 0 ? "Multitool now checks only when it starts and when you ask." : $"Multitool checks every {(hours >= 24 ? "day" : $"{hours} hours")} while it is open.");
        Reload();
    }

    private void ToggleNotifications()
    {
        if (service is null)
        {
            model.NotifyUpdates = !model.NotifyUpdates;
            return;
        }

        var enable = !service.Settings().Notifies;
        Attempt(() => service.UpdateSettings(saved => saved with { NotifyUpdates = enable }),
            enable ? "A notification will say when a background check finds updates." : "Background checks will no longer show notifications.");
        Reload();
    }

    // ---- Multitool itself ---------------------------------------------------------------------

    private void SelfCommand(string? command)
    {
        if (command is null || model.Busy)
            return;
        if (service is null)
        {
            model.Status = "Review data: Multitool was not changed.";
            return;
        }

        switch (command)
        {
            case "self-update":
                Run("Preparing the Multitool update", async () =>
                {
                    if (service.SelfUpdate.Latest is null)
                        await service.SelfUpdate.CheckAsync(CancellationToken.None).ConfigureAwait(false);
                    var update = await service.SelfUpdate.PrepareAsync(Reporter(), CancellationToken.None).ConfigureAwait(false);
                    Post(() =>
                    {
                        preparedSelf = update;
                        model.ShowSelfUpdateReview(update);
                        model.Status = $"Multitool {update.Journal.ToVersion} is downloaded and verified. Nothing has changed yet.";
                    });
                });
                break;
            case "self-check":
                Run("Checking for a newer Multitool", async () =>
                {
                    await service.SelfUpdate.CheckAsync(CancellationToken.None).ConfigureAwait(false);
                    Post(() => model.Status = service.SelfUpdate.UpdateAvailable
                        ? $"Multitool {service.SelfUpdate.Latest!.Version} is available."
                        : service.SelfUpdate.Problem ?? "Multitool is up to date.");
                });
                break;
            case "move-home":
                try
                {
                    var home = service.MoveToHome();
                    model.Status = $"Multitool is now in {Neutral(Path.GetDirectoryName(home)!)} and is starting from there. You can delete the copy you downloaded.";
                    desktop?.Exit();
                }
                catch (Exception exception)
                {
                    model.Status = Describe(exception);
                }

                break;
            case "open-log":
                OpenPath(File.Exists(service.Log.FilePath) ? service.Log.FilePath : service.Paths.DataRoot);
                break;
            case "release-page":
                Attempt(() => service.OpenAddress("https://github.com/Wixely/Multitool/releases"), "Opened the Multitool releases page.");
                break;
        }
    }

    private void ToggleShortcut(string? key)
    {
        if (key is null || model.Busy)
            return;
        if (service is null)
        {
            model.Status = "Review data: no shortcut was changed.";
            return;
        }

        var name = key == StartMenuShortcuts.MultitoolKey ? "Multitool" : model.NameFor(key);
        var enable = !service.HasShortcut(key);
        try
        {
            var problems = service.SetShortcut(key, enable);
            model.Status = problems.Count > 0 ? string.Join(" ", problems)
                : enable ? $"{name} is in the Start menu." : $"{name} was removed from the Start menu.";
        }
        catch (Exception exception)
        {
            model.Status = Describe(exception);
        }

        Reload();
    }

    // ---- advanced: copies installed by hand, and diagnostics ----------------------------------

    private readonly Dictionary<string, HandInstall> handInstalls = [];

    private void FindHandInstalls()
    {
        if (service is null)
        {
            model.Status = "Review data: nothing was searched.";
            return;
        }

        Run("Looking for copies installed by hand", async () =>
        {
            var found = await service.FindHandInstallsAsync(Reporter(), CancellationToken.None).ConfigureAwait(false);
            Post(() =>
            {
                ShowHandInstalls(found);
                var verified = found.Count(copy => copy.State == HandInstallState.Verified);
                model.Status = found.Count == 0
                    ? "No copies of catalog applications were found outside Multitool."
                    : $"Found {found.Count} cop{(found.Count == 1 ? "y" : "ies")}; {verified} match{(verified == 1 ? "es" : "")} a published release and can be adopted.";
            });
        });
    }

    private void ChooseHandInstall()
    {
        if (service is null || document?.FileDialogs is not { } dialogs)
        {
            model.Status = service is null ? "Review data: nothing was searched." : "This window cannot show a file picker.";
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                var file = await dialogs.OpenFileAsync(new CupriFace.Platform.OpenFileOptions { Title = "Choose a program you installed by hand", Filters = [new CupriFace.Platform.FileFilter("Programs", "exe")] }).ConfigureAwait(false);
                if (file is null)
                    return;
                Post(() => Run("Checking the program", async () =>
                {
                    var found = await service.IdentifyHandInstallAsync(file, CancellationToken.None).ConfigureAwait(false);
                    Post(() =>
                    {
                        if (found is null)
                        {
                            model.Status = $"{Path.GetFileName(file)} is not a program in Multitool's catalog, or it is already managed.";
                            return;
                        }

                        ShowHandInstalls([.. handInstalls.Values.Where(copy => !copy.Executable.Equals(found.Executable, StringComparison.OrdinalIgnoreCase)), found]);
                        model.Status = $"{found.Entry.Name}: {found.Detail}";
                    });
                }));
            }
            catch (Exception exception)
            {
                Post(() => model.Status = Describe(exception));
            }
        });
    }

    private void ShowHandInstalls(IReadOnlyList<HandInstall> found)
    {
        handInstalls.Clear();
        var rows = new List<HandInstallRow>();
        foreach (var (index, copy) in found.Index())
        {
            var key = index.ToString(System.Globalization.CultureInfo.InvariantCulture);
            handInstalls[key] = copy;
            rows.Add(HandInstallRow.From(key, copy));
        }

        model.HandInstalls = rows;
        model.Scanned = true;
    }

    private void Adopt(string? key)
    {
        if (key is null || model.Busy)
            return;
        if (service is null)
        {
            model.Status = "Review data: nothing was adopted.";
            return;
        }
        if (!handInstalls.TryGetValue(key, out var found))
            return;

        Run($"Preparing to adopt {found.Entry.Name}", async () =>
        {
            var operation = await service.PrepareAdoptionAsync(found, Reporter(), CancellationToken.None).ConfigureAwait(false);
            Post(() =>
            {
                prepared = operation;
                model.ShowReview(operation);
                model.Status = $"{found.Entry.Name} {operation.Candidate.Version} is downloaded and verified. Nothing is installed yet.";
            });
        });
    }

    private void ExportDiagnostics()
    {
        if (service is null || document?.FileDialogs is not { } dialogs)
        {
            model.Status = service is null ? "Review data: nothing was exported." : "This window cannot show a save dialog.";
            return;
        }

        var sources = indexSources ?? service.Indexes.Cached();
        _ = Task.Run(async () =>
        {
            try
            {
                var downloads = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
                var path = await dialogs.SaveFileAsync(new CupriFace.Platform.SaveFileOptions
                {
                    Title = "Save Multitool diagnostics",
                    Filters = [new CupriFace.Platform.FileFilter("Zip archives", "zip")],
                    InitialDirectory = Directory.Exists(downloads) ? downloads : null,
                    DefaultName = $"multitool-diagnostics-{DateTime.Now:yyyyMMdd-HHmm}.zip"
                }).ConfigureAwait(false);
                if (path is null)
                    return;
                Post(() => Run("Exporting diagnostics", async () =>
                {
                    var report = await Task.Run(() => service.ExportDiagnostics(path, sources)).ConfigureAwait(false);
                    Post(() =>
                    {
                        model.DiagnosticsResult = $"Saved {Path.GetFileName(report.Path)} with {report.Included.Count} files" +
                            (report.LeftOut.Count > 0 ? $"; left out {string.Join(", ", report.LeftOut)}, which still named you or this computer." : ".") +
                            " Open it and read it before you send it to anyone.";
                        model.Status = $"Diagnostics saved to {Path.GetFileName(report.Path)}.";
                    });
                }));
            }
            catch (Exception exception)
            {
                Post(() => model.Status = Describe(exception));
            }
        });
    }

    private void CheckForUpdates()
    {
        if (service is null)
        {
            model.Status = "Review data: no release provider was contacted.";
            return;
        }

        Run("Checking release sources", CheckAsync);
    }

    private async Task CheckAsync()
    {
        await service!.CheckForUpdatesAsync(CancellationToken.None).ConfigureAwait(false);
        Post(() =>
        {
            Reload();
            var updates = model.AllApps.Count(app => app.IsUpdate) + (model.SelfUpdateRow is null ? 0 : 1);
            model.Status = updates == 0 && model.AllApps.All(app => app.ActionKind == "locked")
                ? "No catalog entry has passed adoption yet, so there is nothing to check."
                : updates == 0 ? "Everything is up to date." : $"{updates} update{(updates == 1 ? "" : "s")} ready to review.";
        });
    }

    private void Act(string? id, string? action)
    {
        if (id is null || action is null || model.Busy)
            return;

        if (action == "self-update")
        {
            SelfCommand(action);
            return;
        }

        var name = model.NameFor(id);
        if (action != "uninstall")
            pendingUninstall = null;

        if (service is null)
        {
            model.Status = $"Review data: {name} was not changed.";
            return;
        }

        switch (action)
        {
            case "locked":
                model.Status = $"{name} is locked until its install, update, and rollback pass adoption checks.";
                break;
            case "check":
                CheckForUpdates();
                break;
            case "open":
                Attempt(() => service.Launch(id), $"Started {name}.");
                break;
            case "install":
            case "update":
                Run($"Preparing {name}", async () =>
                {
                    var operation = await service.PrepareAsync(id, Reporter(), CancellationToken.None).ConfigureAwait(false);
                    Post(() =>
                    {
                        prepared = operation;
                        model.ShowReview(operation);
                        model.Status = $"{name} {operation.Candidate.Version} is downloaded and verified. Nothing has changed yet.";
                    });
                });
                break;
            case "rollback":
                Run($"Rolling back {name}", async () =>
                {
                    var journal = await service.RollBackAsync(id, CancellationToken.None).ConfigureAwait(false);
                    Post(() => model.Status = $"{name} is back on {journal.TargetVersion} with its earlier configuration.");
                });
                break;
            case "remove":
                Attempt(() => service.RemoveUserApp(id), $"{name} was removed from your library.");
                Reload();
                break;
            case "uninstall" when pendingUninstall != id:
                pendingUninstall = id;
                model.Status = $"Select Confirm to remove {name}. Its configuration and backups are kept.";
                Reload();
                break;
            case "uninstall":
                pendingUninstall = null;
                Run($"Removing {name}", async () =>
                {
                    await service.UninstallAsync(id, CancellationToken.None).ConfigureAwait(false);
                    Post(() => model.Status = $"{name} was removed. Its configuration was kept.");
                });
                break;
        }
    }

    private void Confirm()
    {
        if (service is not null && preparedSelf is { } update && !model.Busy)
        {
            preparedSelf = null;
            model.HideReview();
            try
            {
                service.SelfUpdate.Confirm(update);
                model.Status = $"Multitool is closing to update to {update.Journal.ToVersion}. It opens again by itself.";
                if (desktop is null)
                    model.Status += " Close Multitool to let the update run.";
                else
                    desktop.Exit();
            }
            catch (Exception exception)
            {
                model.Status = Describe(exception);
            }

            return;
        }

        if (service is not null && preparedInstaller is { } installer && !model.Busy)
        {
            preparedInstaller = null;
            model.HideReview();
            Attempt(() => service.RunInstaller(installer), $"Started {installer.FileName}. Follow its screens to finish; Windows asks first if it needs administrator rights.");
            return;
        }

        if (service is null || prepared is not { } operation || model.Busy)
            return;

        prepared = null;
        model.HideReview();
        var name = operation.Entry.Name;
        Run($"Applying {name} {operation.Candidate.Version}", async () =>
        {
            await service.ApplyAsync(operation, Reporter(), CancellationToken.None).ConfigureAwait(false);
            Post(() => model.Status = $"{name} {operation.Candidate.Version} is installed. The previous version is kept for rollback.");
        });
    }

    private void CancelReview()
    {
        if (model.Busy)
            return;

        model.HideReview();
        if (preparedSelf is { } update)
        {
            preparedSelf = null;
            model.Status = $"Cancelled. Multitool stays on {update.Journal.FromVersion}.";
            Run("Removing the download", () => Task.Run(() => service!.SelfUpdate.Discard(update)));
            return;
        }

        if (preparedInstaller is { } installer)
        {
            preparedInstaller = null;
            model.Status = $"Cancelled. {installer.Item.Name} was not run.";
            Run("Removing the download", () => Task.Run(() => service!.DiscardInstaller(installer)));
            return;
        }

        if (prepared is not { } operation)
            return;

        prepared = null;
        model.Status = $"Cancelled. {operation.Entry.Name} was not changed.";
        Run("Removing staged files", () => Task.Run(() => service!.Discard(operation)));
    }

    /// <summary>Runs work off the UI thread, showing progress and turning failures into a status line.</summary>
    private void Run(string label, Func<Task> work)
    {
        if (model.Busy)
            return;

        model.Busy = true;
        model.Progress = label;
        _ = Task.Run(async () =>
        {
            try
            {
                await work().ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                Post(() => model.Status = Describe(exception));
            }
            finally
            {
                Post(() =>
                {
                    model.Busy = false;
                    model.Progress = "";
                    Reload();
                });
            }
        });
    }

    private void Attempt(Action action, string success)
    {
        try
        {
            action();
            model.Status = success;
        }
        catch (Exception exception)
        {
            model.Status = Describe(exception);
        }
    }

    private void Reload()
    {
        if (service is null)
            return;

        // One inventory per refresh: it checks which apps are running, which costs a look at every process.
        var inventory = service.Inventory();
        model.Load(inventory, service.History(), pendingUninstall, service.StartsAtSignIn);
        model.Settings = SettingsRows(service, inventory);
        model.Startup = StartupRows(service, inventory);
        model.Shortcuts = ShortcutRows(service, inventory);
        ShowSelf(service);
        var saved = service.Settings();
        model.CheckEveryHours = saved.CheckHours;
        model.NotifyUpdates = saved.Notifies;
        if (indexSources is not null)
            ShowIndexes(indexSources, inventory);
        if (model.View == "details")
            RefreshDetails(inventory);

        // Sizes are read from disk, so only while the page is showing.
        if (model.View == "collection")
            ShowCollections();
    }

    private void ToggleStartup(string? key)
    {
        if (key is null || model.Busy)
            return;

        if (service is null)
        {
            model.Status = "Review data: no sign-in entry was changed.";
            return;
        }

        var name = key == StartupEntries.MultitoolKey ? "Multitool" : model.NameFor(key);
        var enable = !service.StartsAtSignIn(key);
        Attempt(() => service.SetStartsAtSignIn(key, enable),
            enable ? $"{name} will start minimised when you sign in." : $"{name} will no longer start when you sign in.");
        Reload();
    }

    // ---- adding software ---------------------------------------------------------------------

    private DetectedApp? detected;

    private void OpenAdd()
    {
        detected = null;
        model.AddRepository = "";
        model.Detected = false;
        model.View = "add";
        model.Status = "Enter a GitHub project, then Detect.";
    }

    private void Detect()
    {
        if (service is null)
        {
            model.Status = "Review data: no release provider was contacted.";
            return;
        }

        var text = model.AddRepository;
        Run("Reading the latest release", async () =>
        {
            var app = await service.DetectGitHubAsync(text, CancellationToken.None).ConfigureAwait(false);
            Post(() =>
            {
                detected = app;
                model.Detected = true;
                model.AddName = app.Name;
                model.AddArtifact = app.Artifact;
                model.AddExecutable = app.Executable;
                model.DetectedRelease = $"{app.Owner}/{app.Repository} {app.Tag}";
                model.DetectedAsset = app.Asset;
                model.DetectedOthers = app.OtherAssets.Count == 0 ? "None" : string.Join(", ", app.OtherAssets.Take(4)) + (app.OtherAssets.Count > 4 ? $", and {app.OtherAssets.Count - 4} more" : "");
                model.AddNote = app.IsInstaller
                    ? "This download is an installer. Multitool keeps installers in your installer collection rather than running them; Add to collection is the better fit."
                    : "Multitool will install this as a portable app and keep it updated. Check the executable name; for a zip it must match the program inside.";
                model.Status = $"Found {app.Asset} in {app.Tag}.";
            });
        });
    }

    private void AddToLibrary()
    {
        if (service is null || detected is not { } app)
            return;

        var entry = new Multitool.Core.CatalogEntry
        {
            Id = UserId(app.Owner, app.Repository),
            Name = model.AddName.Trim(),
            Summary = $"Added from github.com/{app.Owner}/{app.Repository}",
            Provider = new Multitool.Core.ProviderSpec { Kind = Multitool.Core.ProviderSpec.GitHub, Owner = app.Owner, Repository = app.Repository },
            Artifact = model.AddArtifact.Trim(),
            Executable = model.AddExecutable.Trim()
        };
        Attempt(() =>
        {
            service.AddUserApp(entry);
            model.View = "library";
        }, $"{entry.Name} is in your library. Check for updates to find its latest release.");
        Reload();
    }

    private void AddToCollection()
    {
        if (service is null || detected is not { } app)
            return;

        if (service.Collections().FirstOrDefault() is not { } collection)
        {
            model.Status = "Add a collection folder first, in Collections.";
            return;
        }

        var item = new Multitool.Core.CollectionItem
        {
            Name = model.AddName.Trim(),
            Source = new Multitool.Core.ProviderSpec { Kind = Multitool.Core.ProviderSpec.GitHub, Owner = app.Owner, Repository = app.Repository },
            Asset = model.AddArtifact.Trim()
        };
        Attempt(() =>
        {
            service.AddToCollection(item, collection.Root);
            model.View = "collection";
        }, $"{item.Name} is in the {collection.Name} collection. Update it to download it.");
        Reload();
    }

    /// <summary>A catalog id for a user-added project, such as user.microsoft.powertoys.</summary>
    private static string UserId(string owner, string repository)
    {
        static string Part(string value)
        {
            var cleaned = new string(value.ToLowerInvariant().Select(character => char.IsAsciiLetterOrDigit(character) ? character : '-').ToArray()).Trim('-');
            return cleaned.Length == 0 ? "app" : char.IsAsciiLetterOrDigit(cleaned[0]) ? cleaned : "x" + cleaned;
        }

        return $"user.{Part(owner)}.{Part(repository)}";
    }

    // ---- index -------------------------------------------------------------------------------

    private IReadOnlyList<IndexSource>? indexSources;
    private readonly Dictionary<string, IndexItem> indexItems = [];

    private void ShowIndexes(IReadOnlyList<IndexSource> sources, IReadOnlyList<AppStatus>? inventory = null)
    {
        if (service is null)
            return;

        indexSources = sources;
        indexItems.Clear();
        var library = (inventory ?? service.Inventory()).Select(app => app.Entry.Id).ToHashSet();
        var collected = CollectedNames();
        var rows = new List<IndexRow>();
        for (var index = 0; index < sources.Count; index++)
        {
            foreach (var item in sources[index].Items)
            {
                var key = $"{index}:{item.Id}";
                indexItems[key] = item;
                rows.Add(IndexRow.From(key, item, library.Contains(item.CatalogId), collected.Contains(item.Name)));
            }
        }

        model.IndexItems = rows.OrderBy(row => row.Name, StringComparer.OrdinalIgnoreCase).ToList();
        model.IndexSources = sources.Select(IndexSourceRow.From).ToList();
        model.IndexDefaultsMissing = SoftwareIndexes.Defaults.Any(url => sources.All(source => source.Url != url));
        var installers = rows.Count(row => row.Kind == IndexItemKind.Installer);
        model.IndexSummary = $"{rows.Count - installers} apps and {installers} installers from {sources.Count} index{(sources.Count == 1 ? "" : "es")}.";
    }

    private void IndexAct(string? key, string? action)
    {
        if (key is null || action is null || model.Busy)
            return;
        if (service is null)
        {
            model.Status = "Review data: nothing was downloaded.";
            return;
        }
        if (!indexItems.TryGetValue(key, out var item))
            return;

        switch (action)
        {
            case "run":
                Run($"Preparing {item.Name}", async () =>
                {
                    var installer = await service.PrepareInstallerAsync(item, Reporter(), CancellationToken.None).ConfigureAwait(false);
                    Post(() =>
                    {
                        preparedInstaller = installer;
                        model.ShowInstallerReview(installer);
                        model.Status = $"{item.Name} {installer.Candidate.Version} is downloaded and verified. Nothing has run yet.";
                    });
                });
                break;
            case "install":
                Run($"Adding {item.Name} to the library", async () =>
                {
                    service.AddFromIndex(item);
                    await service.CheckForUpdatesAsync(item.CatalogId, CancellationToken.None).ConfigureAwait(false);
                    var operation = await service.PrepareAsync(item.CatalogId, Reporter(), CancellationToken.None).ConfigureAwait(false);
                    Post(() =>
                    {
                        prepared = operation;
                        model.ShowReview(operation);
                        model.Status = $"{item.Name} {operation.Candidate.Version} is in your library, downloaded and verified. Nothing is installed yet.";
                    });
                });
                break;
            case "library":
                ShowAppDetails(item.CatalogId, "browse");
                break;
            case "collect":
                // With one folder there is nothing to choose; otherwise the details list each folder.
                if (service.CollectionFolders().Count == 1 && !CollectedNames().Contains(item.Name))
                {
                    Attempt(() => service.AddToCollection(item), $"{item.Name} is in the {service.Collections()[0].Name} collection. Update it to download it.");
                    Reload();
                }
                else if (service.CollectionFolders().Count == 0)
                {
                    model.Status = "Add a collection folder first, in Collections.";
                }
                else
                {
                    ShowIndexDetails(key);
                }
                break;
        }
    }

    private void AddIndex()
    {
        if (service is null)
        {
            model.Status = "Review data: no index was added.";
            return;
        }

        var text = model.IndexAddress;
        Run("Reading the index", async () =>
        {
            var added = await service.Indexes.AddAsync(text, CancellationToken.None).ConfigureAwait(false);
            var sources = service.Indexes.Cached();
            Post(() =>
            {
                model.IndexAddress = "";
                ShowIndexes(sources);
                var names = sources.Where(source => added.Contains(source.Url)).Select(source => source.Name);
                model.Status = $"Added {string.Join(" and ", names)}.";
            });
        });
    }

    private void RemoveIndex(string? url)
    {
        if (service is null || url is null || model.Busy)
            return;
        var name = indexSources?.FirstOrDefault(source => source.Url == url)?.Name ?? "The index";
        Attempt(() => service.Indexes.Remove(url), $"{name} was removed. Apps you installed from it stay in your library.");
        ShowIndexes(service.Indexes.Cached());
    }

    private void RestoreIndexes()
    {
        if (service is null || model.Busy)
            return;
        Attempt(service.Indexes.RestoreDefaults, "The Wixely indexes are back.");
        RefreshIndexes();
    }

    private void RefreshIndexes()
    {
        if (service is null)
        {
            model.Status = "Review data: no index was contacted.";
            return;
        }

        Run("Refreshing indexes", async () =>
        {
            var sources = await service.Indexes.RefreshAsync(CancellationToken.None).ConfigureAwait(false);
            Post(() =>
            {
                ShowIndexes(sources);
                var stale = sources.Count(source => source.Origin != "fetched");
                model.Status = stale == 0 ? "Every index is current." : $"{stale} index{(stale == 1 ? " uses its" : "es use their")} saved or built-in copy.";
            });
        });
    }

    // ---- details -----------------------------------------------------------------------------

    private string? detailAppId;
    private IndexItem? detailItem;
    private string? detailKey;

    private void RefreshDetails(IReadOnlyList<AppStatus> inventory)
    {
        if (detailAppId is not null)
            ShowAppDetails(detailAppId, model.DetailBack, inventory);
        else if (detailKey is not null)
            ShowIndexDetails(detailKey);
    }

    /// <summary>Everything about one library app: where it came from, where its files are, and its catalog template.</summary>
    private void ShowAppDetails(string? id, string back, IReadOnlyList<AppStatus>? inventory = null)
    {
        if (service is null || id is null)
            return;
        if ((inventory ?? service.Inventory()).FirstOrDefault(app => app.Entry.Id == id) is not { } status)
        {
            // Removed from the library: nothing left to show.
            detailAppId = null;
            model.View = back;
            return;
        }

        detailAppId = id;
        detailKey = null;
        var entry = status.Entry;
        var installed = status.Installed;
        var row = model.AllApps.FirstOrDefault(app => app.Id == id) ?? AppRow.From(status, pendingUninstall);
        var listing = FindIndexItem(id);
        var sourcePage = MultitoolService.SourcePage(entry.Provider);

        model.DetailBack = back;
        model.DetailTitle = entry.Name;
        model.DetailSubtitle = entry.Summary;
        model.DetailInitial = row.Initial;
        model.DetailIcon = row.IconSource;
        model.DetailIconDisplay = row.IconDisplay;
        model.DetailInitialDisplay = row.InitialDisplay;
        model.DetailState = row.State;
        model.DetailStateClass = row.StateClass;

        var facts = new List<FactRow>
        {
            new("Source", sourcePage is null ? entry.Provider.Describe() : $"{entry.Provider.Describe()} · {sourcePage}"),
            new("Defined in", listing is not null
                ? $"The {listing.IndexName} index ({SoftwareIndexes.Describe(listing.IndexUrl)}), copied into your catalog file when you installed it"
                : entry.Source == "user" ? $"Your catalog file, {Neutral(service.Paths.UserCatalogFile)}" : "Multitool's built-in catalog"),
            new("Download", entry.Provider.IsWeb ? "The file the source links to" : entry.Artifact),
            new("Executable", entry.Executable)
        };

        if (installed is not null)
        {
            var versionDirectory = Path.Combine(installed.InstallDirectory, "versions", installed.Version);
            facts.Add(new("Installed", $"{installed.Version} on {installed.InstalledAt.ToLocalTime():yyyy-MM-dd HH:mm}{(installed.PreviousVersion is { } previous ? $"; {previous} kept for rollback" : "")}"));
            facts.Add(new("Downloaded from", installed.DownloadedFrom ?? "Not recorded; this version was installed before Multitool kept it"));
            if (installed.PackageSha256 is { Length: > 0 } sha)
                facts.Add(new("SHA-256", $"{sha}{(installed.DigestPublished ? " (matched the published checksum)" : " (computed on download)")}"));
            facts.Add(new("Program folder", Neutral(versionDirectory)));
            facts.Add(new("Runs", Neutral(Path.Combine([versionDirectory, .. installed.EntryPoint.Split('/')]))));
            facts.Add(new("All versions", Neutral(installed.InstallDirectory)));
            var settings = installed.ConfigFiles.Select(file => $"{file} beside the program")
                .Concat(installed.ConfigLocations.Select(location => NamedLocation.TryParse(location, out var named) ? Neutral(named.Resolve(service.Paths.NamedRoots)) : location))
                .ToList();
            facts.Add(new("Settings", settings.Count == 0 ? "None declared" : string.Join("; ", settings)));
            if (service.SupportsStartup)
                facts.Add(new("At sign-in", service.StartsAtSignIn(id) ? "Starts minimised" : "Does not start"));
        }
        else
        {
            facts.Add(new("Installed", "Not installed"));
        }

        if (status.Latest is { } latest)
            facts.Add(new("Latest release", $"{latest.Version} · {latest.Asset.Name}{(latest.Asset.Length > 0 ? $" · {TransactionEngine.FormatSize(latest.Asset.Length)}" : "")}"));
        if (status.Problem is { } problem)
            facts.Add(new("Problem", problem));
        model.DetailFacts = facts;

        var actions = new List<DetailAction> { DetailAction.Of(row.Action, "act", row.ActionKind, primary: true) };
        if (installed is not null)
            actions.Add(DetailAction.Of("Open folder", "open-path", Path.Combine(installed.InstallDirectory, "versions", installed.Version)));
        if (sourcePage is not null)
            actions.Add(DetailAction.Of(entry.Provider.Kind == Multitool.Core.ProviderSpec.Local ? "Open source folder" : "Source page", entry.Provider.Kind == Multitool.Core.ProviderSpec.Local ? "open-path" : "open-url", sourcePage));
        if (listing is not null)
            actions.Add(DetailAction.Of("View index file", "open-url", SoftwareIndexes.ViewAddress(listing.IndexUrl)));
        if (entry.Source == "user")
            actions.Add(DetailAction.Of("Open catalog file", "open-catalog"));
        if (row.RollbackDisplay == "flex")
            actions.Add(DetailAction.Of(row.RollbackLabel, "act", "rollback"));
        if (installed is not null)
            actions.Add(DetailAction.Of(row.UninstallLabel == "Confirm" ? "Confirm uninstall" : "Uninstall", "act", "uninstall"));
        if (row.RemoveDisplay == "flex")
            actions.Add(DetailAction.Of("Remove from library", "act", "remove"));
        model.DetailActions = actions;

        model.DetailTemplate = MultitoolService.Template(entry);
        model.DetailTemplateNote = entry.Source == "user"
            ? "This entry is in your catalog file. Edit it there to change where it downloads from or what it runs."
            : "Built into Multitool. To change it, copy this into your catalog file with the same id; your copy replaces it.";
        model.View = "details";
    }

    /// <summary>An index item that is not in the library yet: what it is, where it comes from, and its index template.</summary>
    private void ShowIndexDetails(string? key)
    {
        if (service is null || key is null || !indexItems.TryGetValue(key, out var item))
            return;
        if (!item.IsInstaller && service.CatalogEntry(item.CatalogId) is not null)
        {
            ShowAppDetails(item.CatalogId, "browse");
            return;
        }

        detailAppId = null;
        detailKey = key;
        detailItem = item;
        var sourcePage = MultitoolService.SourcePage(item.Source);
        model.DetailBack = "browse";
        model.DetailTitle = item.Name;
        model.DetailSubtitle = item.Summary;
        model.DetailInitial = item.Name[..1].ToUpperInvariant();
        model.DetailIconDisplay = "none";
        model.DetailInitialDisplay = "flex";
        model.DetailState = item.IsInstaller ? "Installer" : "App";
        model.DetailStateClass = item.IsInstaller ? "update" : "ready";

        var facts = new List<FactRow>();
        if (item.Publisher is { Length: > 0 } publisher)
            facts.Add(new("Publisher", publisher));
        facts.Add(new("Source", sourcePage is null ? item.Source.Describe() : $"{item.Source.Describe()} · {sourcePage}"));
        facts.Add(new("Listed by", $"The {item.IndexName} index ({SoftwareIndexes.Describe(item.IndexUrl)})"));
        facts.Add(new("Download", item.Asset ?? "The file the source links to"));
        if (!item.IsInstaller)
            facts.Add(new("Executable", $"{item.Executable}{(item.Elevated ? "; asks for administrator rights" : "")}"));
        facts.Add(new("What happens", item.IsInstaller
            ? "Run once downloads and verifies the installer, shows it to you, and starts it when you confirm. Multitool does not track what it installs"
            : "Install adds it to your library, then downloads, verifies, and reviews it before anything is installed"));
        if (item.Homepage is { Length: > 0 } homepage)
            facts.Add(new("Homepage", homepage));
        if (item.Notes is { Length: > 0 } notes)
            facts.Add(new("Note", notes));
        var folderActions = new List<DetailAction>();
        foreach (var collection in service.Collections())
        {
            if (!collection.IsAvailable)
            {
                facts.Add(new($"In {collection.Name}", "Not connected"));
                continue;
            }

            var inFolder = collection.Contains(item.Name);
            facts.Add(new($"In {collection.Name}", !inFolder ? "Not collected"
                : collection.Held(item.Name) is { } held ? $"{held.Version} · {Path.Combine(collection.LatestDirectory, held.FileName)}"
                : "Collected; downloads on the next update"));
            folderActions.Add(inFolder
                ? DetailAction.Of($"Remove from {collection.Name}", "uncollect", collection.Root)
                : DetailAction.Of($"Add to {collection.Name}", "collect", collection.Root));
        }

        model.DetailFacts = facts;
        var actions = new List<DetailAction>
        {
            DetailAction.Of(item.IsInstaller ? "Run once" : "Install", "index", item.IsInstaller ? "run" : "install", primary: true)
        };
        actions.AddRange(folderActions);
        if (sourcePage is not null && item.Source.Kind != Multitool.Core.ProviderSpec.Local)
            actions.Add(DetailAction.Of("Source page", "open-url", sourcePage));
        if (item.Homepage is { Length: > 0 } page)
            actions.Add(DetailAction.Of("Homepage", "open-url", page));
        actions.Add(DetailAction.Of("View index file", "open-url", SoftwareIndexes.ViewAddress(item.IndexUrl)));
        model.DetailActions = actions;
        model.DetailTemplate = MultitoolService.Template(item);
        model.DetailTemplateNote = $"As written in the {item.IndexName} index. Copy it into your own index file to publish it there.";
        model.View = "details";
    }

    private void DetailCommand(string? command, string? argument)
    {
        if (command is null)
            return;
        if (service is null)
        {
            model.Status = "Review data: nothing was changed or opened.";
            return;
        }

        switch (command)
        {
            case "act" when detailAppId is not null:
                Act(detailAppId, argument);
                break;
            case "index" when detailKey is not null:
                IndexAct(detailKey, argument);
                break;
            case "open-path" when argument is { Length: > 0 }:
                OpenPath(argument);
                break;
            case "open-url" when argument is { Length: > 0 }:
                Attempt(() => service.OpenAddress(argument), $"Opened {argument}.");
                break;
            case "open-catalog":
                OpenPath(service.EnsureUserCatalog());
                break;
            case "collect" when detailItem is { } adding && argument is not null:
                Attempt(() => service.AddToCollection(adding, argument), $"{adding.Name} will be collected. Update the collection to download it.");
                Reload();
                break;
            case "uncollect" when detailItem is { } removing && argument is not null:
                Attempt(() => service.RemoveFromCollection(removing.Name, argument), $"{removing.Name} is no longer collected. Its last download moved to Archive.");
                Reload();
                break;
            case "back":
                model.View = model.DetailBack;
                break;
        }
    }

    /// <summary>The index item an app was installed from, when its index is still loaded.</summary>
    private IndexItem? FindIndexItem(string appId) =>
        indexItems.Values.FirstOrDefault(item => !item.IsInstaller && item.CatalogId == appId);

    // ---- collections -------------------------------------------------------------------------

    /// <summary>Last check or update per folder, shown until the next one.</summary>
    private readonly Dictionary<string, (string Text, string Class)> collectionResults = new(StringComparer.OrdinalIgnoreCase);

    private HashSet<string> CollectedNames()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (service is null)
            return names;
        foreach (var collection in service.Collections().Where(collection => collection.IsAvailable))
        {
            try
            {
                names.UnionWith(collection.Load().Definition.Items.Select(item => item.Name));
            }
            catch (IOException)
            {
                // A folder that went away mid-read counts as not connected.
            }
        }

        return names;
    }

    private void ShowCollections()
    {
        if (service is null)
            return;

        model.CollectionFolders = service.Collections().Select(collection =>
        {
            CollectionFolderSummary summary;
            try
            {
                summary = collection.Summarize();
            }
            catch (IOException)
            {
                summary = new CollectionFolderSummary(false, 0, 0, 0, 0, 0, 0, null, []);
            }

            return CollectionFolderRow.From(collection, summary, collectionResults.TryGetValue(collection.Root, out var result) ? result : null);
        }).ToList();
    }

    private void AddCollectionFolder()
    {
        if (service is null || document?.FileDialogs is not { } dialogs)
        {
            model.Status = service is null ? "Review data: no folder was added." : "This window cannot show a folder picker.";
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                var folder = await dialogs.PickFolderAsync().ConfigureAwait(false);
                if (folder is null)
                    return;
                var collection = service.AddCollectionFolder(folder);
                Post(() =>
                {
                    model.Status = $"{collection.Root} is a collection. Choose what it collects in Browse, then Update.";
                    ShowCollections();
                    Reload();
                });
            }
            catch (Exception exception)
            {
                Post(() => model.Status = Describe(exception));
            }
        });
    }

    private void FolderAct(string? path, string? action)
    {
        if (path is null || action is null || model.Busy)
            return;
        if (service is null)
        {
            model.Status = "Review data: no folder was changed.";
            return;
        }
        if (service.Collection(path) is not { } collection)
            return;

        switch (action)
        {
            case "check":
                UpdateCollections(collection, update: false);
                break;
            case "update":
                UpdateCollections(collection, update: true);
                break;
            case "open":
                OpenPath(collection.Root);
                break;
            case "edit":
                OpenPath(collection.DefinitionFile);
                break;
            case "keep-less" or "keep-more":
                var keep = Math.Clamp(collection.Summarize().KeepArchived + (action == "keep-more" ? 1 : -1), 0, 100);
                Attempt(() => collection.SetKeepArchived(keep),
                    $"{collection.Name} keeps {keep} older version{(keep == 1 ? "" : "s")} of each item; the next update removes any beyond that.");
                ShowCollections();
                break;
            case "forget":
                Attempt(() => service.RemoveCollectionFolder(collection.Root), $"{collection.Name} was removed from Collections. Its files were not touched; add the folder again to pick them up.");
                collectionResults.Remove(collection.Root);
                ShowCollections();
                Reload();
                break;
        }
    }

    /// <summary>Checks or updates one folder, or every connected folder when <paramref name="only"/> is null.</summary>
    private void UpdateCollections(InstallerCollection? only, bool update)
    {
        if (service is null)
        {
            model.Status = "Review data: no source was contacted.";
            return;
        }

        var targets = (only is null ? service.Collections() : [only]).Where(collection => collection.IsAvailable).ToList();
        if (targets.Count == 0)
        {
            model.Status = service.CollectionFolders().Count == 0 ? "Add a collection folder first." : "No collection folder is connected.";
            return;
        }

        Run(update ? "Updating collections" : "Checking collections", async () =>
        {
            foreach (var collection in targets)
            {
                var results = update
                    ? await collection.UpdateAsync(Reporter(), CancellationToken.None).ConfigureAwait(false)
                    : await collection.CheckAsync(CancellationToken.None).ConfigureAwait(false);
                var failed = results.Where(result => result.State == CollectionItemState.Failed).ToList();
                var pending = results.Count(result => result.State is CollectionItemState.UpdateAvailable or CollectionItemState.NotCollected);
                var text = update
                    ? failed.Count == 0 ? $"Updated {DateTimeOffset.Now:HH:mm}: everything is current." : $"Updated {DateTimeOffset.Now:HH:mm}: {failed.Count} could not be downloaded."
                    : pending == 0 && failed.Count == 0 ? $"Checked {DateTimeOffset.Now:HH:mm}: everything is current." : $"Checked {DateTimeOffset.Now:HH:mm}: {pending} to download{(failed.Count > 0 ? $", {failed.Count} could not be checked" : "")}.";
                if (failed.Count > 0)
                    text += " " + string.Join(" ", failed.Take(3).Select(result => $"{result.Item.Name}: {result.Problem}"));
                Post(() => collectionResults[collection.Root] = (text, failed.Count > 0 ? "warn" : pending > 0 && !update ? "update" : "ready"));
            }

            Post(() =>
            {
                ShowCollections();
                model.Status = update ? "Collections updated." : "Collections checked.";
            });
        });
    }


    private void OpenPath(string? path)
    {
        if (service is null || path is null)
        {
            model.Status = "Review data: nothing was opened.";
            return;
        }

        Attempt(() => service.Open(path), $"Opened {Path.GetFileName(path.TrimEnd('\\'))}.");
    }

    private static List<StartupRow> StartupRows(MultitoolService service, IReadOnlyList<AppStatus> inventory)
    {
        if (!service.SupportsStartup)
            return [];

        var rows = new List<StartupRow>
        {
            StartupRow.For(StartupEntries.MultitoolKey, "Multitool", AppIcons.Fallback, "Opens minimised to the taskbar", service.StartsAtSignIn(StartupEntries.MultitoolKey))
        };
        rows.AddRange(inventory
            .Where(app => app.Installed is not null)
            .Select(app => StartupRow.For(app.Entry.Id, app.Entry.Name, AppIcons.For(app.Entry.Id), StartupRow.DetailFor(app.Entry), service.StartsAtSignIn(app.Entry.Id))));
        return rows;
    }

    private static List<StartupRow> ShortcutRows(MultitoolService service, IReadOnlyList<AppStatus> inventory)
    {
        if (!service.SupportsShortcuts)
            return [];

        var rows = new List<StartupRow>();
        if (service.SelfUpdate.Identity.IsRelease)
            rows.Add(StartupRow.For(StartMenuShortcuts.MultitoolKey, "Multitool", AppIcons.Fallback, "Opens this Multitool", service.HasShortcut(StartMenuShortcuts.MultitoolKey)));
        rows.AddRange(inventory
            .Where(app => app.Installed is not null)
            .Select(app => StartupRow.For(app.Entry.Id, app.Entry.Name, AppIcons.For(app.Entry.Id),
                $"Opens {app.Installed!.Version}{(app.Entry.Elevated ? "; Windows asks for administrator rights" : "")}", service.HasShortcut(app.Entry.Id))));
        return rows;
    }

    /// <summary>Multitool's own version, where it runs from, and what can be done about either.</summary>
    private void ShowSelf(MultitoolService service)
    {
        var update = service.SelfUpdate;
        var identity = update.Identity;
        model.SelfVersion = $"Multitool {identity.Version}";
        var actions = new List<DetailAction>();

        if (!identity.IsRelease)
        {
            model.SelfState = "Development build";
            model.SelfStateClass = "";
            model.SelfDetail = "Built from source. Only the released Multitool.exe updates itself; this one is updated with git.";
        }
        else if (update.UpdateAvailable)
        {
            model.SelfState = "Update ready";
            model.SelfStateClass = "update";
            model.SelfDetail = $"Multitool {update.Latest!.Version} is published. Updating closes Multitool, replaces it, checks that the new version starts, and opens it again.";
            actions.Add(DetailAction.Of($"Update to {update.Latest.Version}", "self-update", primary: true));
        }
        else
        {
            model.SelfState = update.Problem is null ? update.Latest is null ? "Not checked" : "Up to date" : "Unavailable";
            model.SelfStateClass = update.Problem is null ? update.Latest is null ? "" : "ready" : "warn";
            model.SelfDetail = update.Problem ?? (update.Latest is null ? "Check for updates to compare it with the latest release." : "This is the latest release.");
            actions.Add(DetailAction.Of("Check now", "self-check"));
        }

        if (identity is { IsRelease: true, ExecutablePath: { } running } && !service.RunsFromHome)
        {
            model.SelfDetail += $" It runs from {Neutral(Path.GetDirectoryName(running)!)}; moving it to {Neutral(service.Paths.MultitoolHome)} gives updates and the Start menu one place to find it.";
            actions.Add(DetailAction.Of("Move to Programs", "move-home"));
        }

        actions.Add(DetailAction.Of("Releases", "release-page"));
        model.SelfActions = actions;
        model.SelfUpdateRow = identity.IsRelease && update.UpdateAvailable
            ? new AppRow
            {
                Id = SelfUpdater.Entry.Id,
                Name = "Multitool",
                Initial = "M",
                Summary = "Wixely application manager",
                VersionLine = $"Running {identity.Version} · latest {update.Latest!.Version} · {TransactionEngine.FormatSize(update.Latest.Asset.Length)}",
                State = "Update ready",
                StateClass = "update",
                Action = "Update",
                ActionKind = "self-update",
                IconSource = AppIcons.Fallback,
                IconDisplay = "flex",
                InitialDisplay = "none",
                IsUpdate = true
            }
            : null;
    }

    private static List<FactRow> SettingsRows(MultitoolService service, IReadOnlyList<AppStatus> apps)
    {
        return
        [
            new("Multitool", service.SelfUpdate.Identity.ExecutablePath is { } running ? Neutral(running) : "Running from source"),
            new("Multitool data", Neutral(service.Paths.DataRoot)),
            new("Applications", Neutral(service.Paths.ProgramsRoot)),
            new("User catalog", Neutral(service.Paths.UserCatalogFile)),
            new("Activity log", Neutral(service.Log.FilePath)),
            new("Architecture", service.Architecture),
            new("Catalog", $"{apps.Count} entries, {apps.Count(app => app.Entry.Adopted)} adopted"),
            new("Last checked", service.LastChecked?.ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture) ?? "Not this session")
        ];
    }

    /// <summary>Shows paths in neutral form so screenshots and reports do not carry user names.</summary>
    private static string Neutral(string path)
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return path.StartsWith(local, StringComparison.OrdinalIgnoreCase) ? "%LOCALAPPDATA%" + path[local.Length..] : path;
    }

    private static string Describe(Exception exception) => exception switch
    {
        OperationFailedException or InvalidOperationException or ProviderException or PackageRejectedException => exception.Message,
        HttpRequestException => "The release provider could not be reached.",
        _ => $"Something went wrong ({exception.GetType().Name}). No further changes were made."
    };

    private IProgress<string> Reporter() => new Reporting(text => Post(() => model.Progress = text));

    private void Post(Action action) => document?.Post(() =>
    {
        action();
        document.Refresh();
    });

    private sealed class Reporting(Action<string> report) : IProgress<string>
    {
        public void Report(string value) => report(value);
    }

    public override string Html => """
        <body>
          <main class="shell {{BusyClass}}">
            <header class="topbar">
              <div class="brand">
                <cupri-image class="mark" src="Assets/multitool-icon.png" alt="Multitool"></cupri-image>
                <div><h1>Multitool</h1><p>Wixely application manager</p></div>
              </div>
              <button class="refresh">{{CheckLabel}}</button>
            </header>

            <section class="summary">
              <div><span>Managed apps</span><strong>{{ManagedCount}}</strong></div>
              <div><span>Updates ready</span><strong>{{UpdateCount}}</strong></div>
              <div><span>Attention</span><strong>{{AttentionCount}}</strong></div>
            </section>

            <section class="content">
              <aside class="rail">
                <button class="nav {{NavLibrary}}" data-view="library">Library</button>
                <button class="nav {{NavUpdates}}" data-view="updates">Updates</button>
                <button class="nav {{NavBrowse}}" data-view="browse">Browse</button>
                <button class="nav {{NavCollection}}" data-view="collection">Collections</button>
                <button class="nav {{NavHistory}}" data-view="history">History</button>
                <button class="nav {{NavSettings}}" data-view="settings">Settings</button>
              </aside>

              <section class="panel" style="display:{{LibraryDisplay}}">
                <div class="section-title"><div><h2>{{SectionTitle}}</h2><p>{{SectionSubtitle}}</p></div><div class="title-actions"><span class="channel">Stable channel</span><button class="add-app">Add app</button></div></div>
                <div class="app-list">
                  <article class="app-card lib-card" data-repeat="Apps" data-id="{{Id}}">
                    <cupri-image class="app-icon-image" src="{{IconSource}}" alt="" style="display:{{IconDisplay}}"></cupri-image>
                    <div class="app-icon" style="display:{{InitialDisplay}}">{{Initial}}</div>
                    <div class="app-copy"><h3>{{Name}}</h3><p>{{Summary}}</p><span>{{VersionLine}}</span></div>
                    <span class="state {{StateClass}}">{{State}}</span>
                    <div class="actions">
                      <button class="act {{Style}}" data-repeat="Actions" data-id="{{Id}}" data-action="{{Action}}">{{Label}}</button>
                    </div>
                  </article>
                  <p class="empty" style="display:{{EmptyDisplay}}">{{EmptyText}}</p>
                </div>
              </section>

              <section class="panel" style="display:{{AddDisplay}}">
                <div class="app-list settings-stack">
                  <div class="section-title"><div><h2>Add an app</h2><p>Any GitHub project that publishes Windows downloads. Multitool reads its latest release and proposes the rest.</p></div></div>
                  <div class="add-row">
                    <cupri-textfield class="add-field" value="{{AddRepository}}" placeholder="owner/name or github.com address"></cupri-textfield>
                    <button class="detect">Detect</button>
                  </div>
                  <div class="facts" style="display:{{DetectedDisplay}}">
                    <div class="fact"><span>Release</span><p>{{DetectedRelease}}</p></div>
                    <div class="fact"><span>Download</span><p>{{DetectedAsset}}</p></div>
                    <div class="fact"><span>Also published</span><p>{{DetectedOthers}}</p></div>
                  </div>
                  <div class="add-form" style="display:{{DetectedDisplay}}">
                    <span class="field-label">Name</span>
                    <cupri-textfield class="add-field" value="{{AddName}}"></cupri-textfield>
                    <span class="field-label">Download pattern ({version}, {tag}, {rid}, and * for any text)</span>
                    <cupri-textfield class="add-field" value="{{AddArtifact}}"></cupri-textfield>
                    <span class="field-label">Executable</span>
                    <cupri-textfield class="add-field" value="{{AddExecutable}}"></cupri-textfield>
                    <p class="startup-note">{{AddNote}}</p>
                    <div class="review-actions">
                      <button class="cancel-add">Cancel</button>
                      <button class="act secondary add-collection">Add to collection</button>
                      <button class="confirm add-library">Add to library</button>
                    </div>
                  </div>
                  <div class="startup">
                    <h3 class="steps-title">Other sources</h3>
                    <p class="startup-note">Download links, web pages read with a CSS selector, and JSON APIs are configured in your catalog file. The format is described in docs/MANIFEST.md.</p>
                    <div class="review-actions"><button class="act secondary open-catalog">Open catalog file</button></div>
                  </div>
                </div>
              </section>

              <section class="panel" style="display:{{BrowseDisplay}}">
                <div class="section-title"><div><h2>Browse</h2><p>{{IndexSummary}}</p></div><button class="pill manage-indexes">Indexes</button></div>
                <div class="add-row">
                  <cupri-textfield class="add-field" value="{{IndexQuery}}" placeholder="Search by name, publisher, or tag"></cupri-textfield>
                  <button class="index-filter {{FilterAll}}" data-filter="all">All</button>
                  <button class="index-filter {{FilterApps}}" data-filter="app">Apps</button>
                  <button class="index-filter {{FilterInstallers}}" data-filter="installer">Installers</button>
                  <button class="index-filter {{FilterCollected}}" data-filter="collected">Collected</button>
                </div>
                <cupri-virtual class="index-list" item-height="95">
                  <article class="app-card index-card" data-repeat="IndexResults" data-key="{{Key}}">
                    <div class="app-icon">{{Initial}}</div>
                    <div class="app-copy"><h3>{{Name}}</h3><p>{{Summary}}</p><span>{{Detail}}</span></div>
                    <span class="state {{KindClass}}">{{KindLabel}}</span>
                    <div class="actions">
                      <button class="act secondary index-act" data-key="{{Key}}" data-action="collect">{{CollectLabel}}</button>
                      <button class="act primary index-act" data-key="{{Key}}" data-action="{{PrimaryAction}}">{{PrimaryLabel}}</button>
                    </div>
                  </article>
                </cupri-virtual>
                <p class="empty" style="display:{{IndexEmptyDisplay}}">{{IndexEmptyText}}</p>
              </section>

              <section class="panel" style="display:{{IndexesDisplay}}">
                <div class="app-list settings-stack">
                  <div class="section-title"><div><h2>Indexes</h2><p>The indexes Browse searches. Anyone can publish one as a JSON file on GitHub.</p></div><button class="act secondary back-index">Back to Browse</button></div>
                  <div class="add-row">
                    <cupri-textfield class="add-field" value="{{IndexAddress}}" placeholder="GitHub address of an index file, or owner/name"></cupri-textfield>
                    <button class="go add-index">Add index</button>
                  </div>
                  <div class="startup-row" data-repeat="IndexSources">
                    <div class="row-initial" style="display:flex">{{Initial}}</div>
                    <div class="app-copy"><h3>{{Name}}</h3><p class="{{StateClass}}">{{Detail}}</p></div>
                    <button class="act secondary remove-index" data-url="{{Url}}">Remove</button>
                  </div>
                  <div class="review-actions">
                    <button class="act secondary restore-indexes" style="display:{{RestoreIndexesDisplay}}">Restore Wixely indexes</button>
                    <button class="act secondary refresh-indexes">Refresh all</button>
                  </div>
                  <p class="startup-note">An index is configuration, never a script: it says where each download comes from. Installers run only after their download is verified and you confirm. The format is described in indexes/README.md.</p>
                </div>
              </section>

              <section class="panel" style="display:{{DetailsDisplay}}">
                <div class="section-title">
                  <div class="detail-head">
                    <cupri-image class="app-icon-image" src="{{DetailIcon}}" alt="" style="display:{{DetailIconDisplay}}"></cupri-image>
                    <div class="app-icon" style="display:{{DetailInitialDisplay}}">{{DetailInitial}}</div>
                    <div><h2>{{DetailTitle}}</h2><p>{{DetailSubtitle}}</p></div>
                  </div>
                  <div class="title-actions"><span class="state {{DetailStateClass}}">{{DetailState}}</span><button class="act secondary detail-act" data-command="back">Back</button></div>
                </div>
                <div class="detail-actions">
                  <button class="act {{Style}} detail-act" data-repeat="DetailActions" data-command="{{Command}}" data-argument="{{Argument}}">{{Label}}</button>
                </div>
                <div class="app-list">
                  <div class="facts">
                    <div class="fact" data-repeat="DetailFacts"><span>{{Label}}</span><p>{{Value}}</p></div>
                  </div>
                  <h3 class="steps-title">Template</h3>
                  <p class="startup-note template-note">{{DetailTemplateNote}}</p>
                  <p class="template">{{DetailTemplate}}</p>
                </div>
              </section>

              <section class="panel" style="display:{{CollectionDisplay}}">
                <div class="section-title"><div><h2>Collections</h2><p>Folders, such as a USB key, that keep the newest installer of everything they collect. Choose what to collect in Browse.</p></div><div class="title-actions"><button class="act secondary update-all">Update all</button><button class="pill add-folder">Add folder</button></div></div>
                <div class="app-list">
                  <article class="folder-card" data-repeat="CollectionFolders">
                    <div class="folder-head">
                      <div class="app-icon">{{Initial}}</div>
                      <div class="app-copy"><h3>{{Name}}</h3><p>{{Detail}}</p><span class="{{ResultClass}}" style="display:{{ResultDisplay}}">{{Result}}</span></div>
                      <span class="state {{StateClass}}">{{State}}</span>
                    </div>
                    <div class="folder-actions">
                      <div class="keep" style="display:{{ActionsDisplay}}">
                        <button class="keep-step folder-act" data-path="{{Path}}" data-action="keep-less">-</button>
                        <span>{{Keep}}</span>
                        <button class="keep-step folder-act" data-path="{{Path}}" data-action="keep-more">+</button>
                      </div>
                      <div class="actions">
                        <button class="act secondary folder-act" data-path="{{Path}}" data-action="forget">Remove</button>
                        <button class="act secondary folder-act" data-path="{{Path}}" data-action="edit" style="display:{{ActionsDisplay}}">Edit collection.json</button>
                        <button class="act secondary folder-act" data-path="{{Path}}" data-action="open" style="display:{{ActionsDisplay}}">Open folder</button>
                        <button class="act secondary folder-act" data-path="{{Path}}" data-action="check" style="display:{{ActionsDisplay}}">Check</button>
                        <button class="act primary folder-act" data-path="{{Path}}" data-action="update" style="display:{{ActionsDisplay}}">Update</button>
                      </div>
                    </div>
                  </article>
                  <div class="empty" style="display:{{CollectionsEmptyDisplay}}">Add a folder, such as one on a USB key. Multitool keeps the newest download of everything it collects in its Latest folder, moves the ones they replace to Archive, and writes CONTENTS.txt beside them. Choose what to collect from Browse.</div>
                </div>
              </section>

              <section class="panel" style="display:{{HistoryDisplay}}">
                <div class="section-title"><div><h2>History</h2><p>Every change is journalled and can be recovered after an interruption.</p></div></div>
                <div class="app-list">
                  <article class="history-row" data-repeat="History">
                    <span class="when">{{When}}</span>
                    <div class="app-copy"><h3>{{Title}}</h3><p>{{Detail}}</p></div>
                    <span class="state {{ResultClass}}">{{Result}}</span>
                  </article>
                  <p class="empty" style="display:{{HistoryEmptyDisplay}}">No operations yet.</p>
                </div>
              </section>

              <section class="panel" style="display:{{SettingsDisplay}}">
                <div class="app-list settings-stack">
                  <cupri-image class="banner" src="Assets/multitool-banner.png" fit="cover" alt="Multitool"></cupri-image>
                  <div class="section-title"><div><h2>Settings</h2><p>Per-user installs only. Multitool never elevates or restarts Windows.</p></div><button class="pill advanced-toggle">{{AdvancedLabel}}</button></div>
                  <div class="startup">
                    <h3 class="steps-title">This Multitool</h3>
                    <div class="startup-row">
                      <cupri-image class="row-icon" src="Assets/multitool-icon.png" alt=""></cupri-image>
                      <div class="app-copy"><h3>{{SelfVersion}}</h3><p>{{SelfDetail}}</p></div>
                      <span class="state {{SelfStateClass}}">{{SelfState}}</span>
                    </div>
                    <div class="detail-actions">
                      <button class="act {{Style}} self-act" data-repeat="SelfActions" data-command="{{Command}}">{{Label}}</button>
                    </div>
                  </div>
                  <div class="startup">
                    <h3 class="steps-title">Background checks</h3>
                    <p class="startup-note">{{ChecksNote}}</p>
                    <div class="startup-row">
                      <div class="app-copy"><h3>Check for updates</h3><p>Finds out what is new; downloads nothing</p></div>
                      <div class="choice">
                        <button class="check-every {{CheckOff}}" data-hours="0">Off</button>
                        <button class="check-every {{CheckSixHours}}" data-hours="6">Every 6 hours</button>
                        <button class="check-every {{CheckDaily}}" data-hours="24">Daily</button>
                      </div>
                    </div>
                    <div class="startup-row">
                      <div class="app-copy"><h3>Notify me</h3><p>A Windows notification when a check finds an update</p></div>
                      <button class="startup-toggle notify-toggle {{NotifyClass}}">{{NotifyLabel}}</button>
                    </div>
                  </div>
                  <div class="startup" style="display:{{StartupDisplay}}">
                    <h3 class="steps-title">Start at sign-in</h3>
                    <p class="startup-note">{{StartupNote}}</p>
                    <div class="startup-row" data-repeat="Startup">
                      <cupri-image class="row-icon" src="{{IconSource}}" alt="" style="display:{{IconDisplay}}"></cupri-image>
                      <div class="row-initial" style="display:{{InitialDisplay}}">{{Initial}}</div>
                      <div class="app-copy"><h3>{{Name}}</h3><p>{{Detail}}</p></div>
                      <button class="startup-toggle {{StateClass}}" data-key="{{Key}}">{{Label}}</button>
                    </div>
                  </div>
                  <div class="startup" style="display:{{ShortcutsDisplay}}">
                    <h3 class="steps-title">Start menu</h3>
                    <p class="startup-note">{{ShortcutsNote}}</p>
                    <div class="startup-row" data-repeat="Shortcuts">
                      <cupri-image class="row-icon" src="{{IconSource}}" alt="" style="display:{{IconDisplay}}"></cupri-image>
                      <div class="row-initial" style="display:{{InitialDisplay}}">{{Initial}}</div>
                      <div class="app-copy"><h3>{{Name}}</h3><p>{{Detail}}</p></div>
                      <button class="startup-toggle shortcut-toggle {{StateClass}}" data-key="{{Key}}">{{Label}}</button>
                    </div>
                  </div>
                  <div class="facts">
                    <div class="fact" data-repeat="Settings"><span>{{Label}}</span><p>{{Value}}</p></div>
                  </div>
                  <div class="startup" style="display:{{AdvancedDisplay}}">
                    <h3 class="steps-title">Copies installed by hand</h3>
                    <p class="startup-note">Looks in Downloads, the Desktop, Documents, and Programs, and at running programs, for catalog applications Multitool does not manage yet. Each copy is checked against its published release, and only an identical one can be adopted. Adopting installs that same release under Multitool; your copy is left where it is.</p>
                    <div class="review-actions"><button class="act secondary choose-copy">Choose a program</button><button class="act secondary scan-copies">Look for copies</button></div>
                    <div class="startup-row" data-repeat="HandInstalls">
                      <cupri-image class="row-icon" src="{{IconSource}}" alt="" style="display:{{IconDisplay}}"></cupri-image>
                      <div class="row-initial" style="display:{{InitialDisplay}}">{{Initial}}</div>
                      <div class="app-copy"><h3>{{Name}}</h3><p>{{Detail}}</p></div>
                      <span class="state {{StateClass}}">{{State}}</span>
                      <button class="act primary adopt" data-key="{{Key}}" style="display:{{AdoptDisplay}}">Adopt</button>
                    </div>
                    <p class="startup-note" style="display:{{HandInstallsEmptyDisplay}}">No copies of catalog applications were found outside Multitool.</p>
                    <h3 class="steps-title">Diagnostics</h3>
                    <p class="startup-note">A zip of Multitool's settings, journals, and activity log for someone helping with a problem. Your user and computer names, folder paths, and anything like a token are removed, twice; a file that still names you is left out. Application settings are never included.</p>
                    <div class="review-actions"><button class="act secondary self-act" data-command="open-log">Open activity log</button><button class="act secondary export-diagnostics">Export diagnostics</button></div>
                    <p class="startup-note" style="display:{{DiagnosticsResultDisplay}}">{{DiagnosticsResult}}</p>
                  </div>
                </div>
              </section>

              <section class="panel" style="display:{{ReviewDisplay}}">
                <div class="section-title"><div><h2>{{ReviewTitle}}</h2><p>{{ReviewSubtitle}}</p></div><span class="channel">{{ReviewBadge}}</span></div>
                <div class="app-list">
                  <div class="facts">
                    <div class="fact" data-repeat="ReviewFacts"><span>{{Label}}</span><p>{{Value}}</p></div>
                  </div>
                  <h3 class="steps-title">Steps</h3>
                  <div class="step" data-repeat="ReviewSteps"><span class="step-state {{StateClass}}">{{StateLabel}}</span><p>{{Text}}</p></div>
                </div>
                <div class="review-actions">
                  <button class="cancel">Cancel</button>
                  <button class="confirm">{{ConfirmLabel}}</button>
                </div>
              </section>
            </section>

            <footer class="footer">
              <div class="progress" style="display:{{ProgressDisplay}}"><span class="led"></span><p>{{Progress}}</p></div>
              <p class="status">{{Status}}</p>
            </footer>
          </main>
        </body>
        """;

    public override string Css => """
        :root { --cupri-text:#e3f7da; --cupri-muted:#8fab8c; --cupri-surface:#021a03; --cupri-border:#2c5a26; --cupri-accent:#71f93b; --bg:#0a0c0d; --panel:#0d1310; --raised:#111a14; --screen:#021a03; --line:#1d2e21; --phosphor-line:#2c5a26; --text:#e3f7da; --muted:#8fab8c; --accent:#71f93b; --accent-soft:#4fc22a; --amber:#fad002; --bronze:#6e5534; --brass:#d9b98a; --bad:#ff8a66; }
        * { box-sizing:border-box; }
        body { margin:0; background:var(--bg); color:var(--text); font-family:"Segoe UI",sans-serif; }
        button { font-family:inherit; font-size:14px; }
        h1,h2,h3,p { margin:0; }
        h1,h2,.summary strong,.app-icon,.rail button,.channel { font-family:"Bahnschrift","Segoe UI",sans-serif; }

        /* The banner's CRT: a faint scanline raster over a green phosphor glow. */
        .shell { min-height:100vh; padding:28px; display:flex; flex-direction:column; gap:22px; background-color:var(--bg); background-image:linear-gradient(180deg,#71f93b07 0%,#71f93b07 50%,#00000000 50%,#00000000 100%),radial-gradient(ellipse at 50% -10%,#123c14 0%,#0c1a0f 38%,#0a0c0d 72%); background-size:100% 4px,100% 100%; }

        .topbar { display:flex; align-items:center; justify-content:space-between; gap:20px; }
        .brand { display:flex; align-items:center; gap:16px; }
        .mark { width:58px; height:58px; flex-shrink:0; }
        h1 { font-size:26px; font-weight:600; letter-spacing:0.24em; text-transform:uppercase; color:var(--accent); }
        .brand p { margin-top:2px; font-size:11px; letter-spacing:0.16em; text-transform:uppercase; color:var(--muted); }
        .section-title p,.app-copy p,.app-copy span,.status,.empty,.when { color:var(--muted); }

        .refresh,.act,.confirm,.cancel { min-height:42px; padding:0 16px; border:1px solid var(--phosphor-line); border-radius:11px; background:var(--screen); color:var(--accent); display:block; text-align:center; line-height:40px; }
        .refresh:hover,.act:hover,.confirm:hover { background:#063b08; border-color:var(--accent-soft); }
        .act.secondary,.cancel { border-color:var(--line); background:transparent; color:var(--muted); }
        .act.secondary:hover,.cancel:hover { background:var(--raised); color:var(--text); }
        .busy .refresh,.busy .act,.busy .confirm,.busy .cancel,.busy .nav { opacity:0.55; }

        .summary { display:grid; grid-template-columns:repeat(3,1fr); gap:14px; }
        .summary div { padding:18px; border:1px solid var(--line); border-radius:16px; background:var(--panel); display:flex; align-items:center; justify-content:space-between; }
        .summary span { color:var(--muted); font-size:12px; letter-spacing:0.12em; text-transform:uppercase; }
        .summary strong { font-size:28px; font-weight:600; color:var(--accent); }

        .content { min-height:0; display:flex; align-items:stretch; flex:1; gap:18px; }
        .rail { width:170px; padding:10px; border:1px solid var(--line); border-radius:16px; background:var(--panel); display:flex; flex-direction:column; gap:6px; }
        .rail button { min-height:44px; padding:0 14px; display:block; line-height:42px; border:1px solid #00000000; border-radius:10px; background:transparent; color:var(--muted); text-align:left; letter-spacing:0.12em; text-transform:uppercase; font-size:13px; }
        .rail button:hover { color:var(--text); }
        .rail .selected { background:var(--screen); border-color:var(--phosphor-line); color:var(--accent); }

        .panel { min-width:0; min-height:0; padding:20px; border:1px solid var(--line); border-radius:16px; background:var(--panel); flex:1; flex-direction:column; gap:16px; }
        .section-title { display:flex; align-items:center; justify-content:space-between; gap:20px; }
        .section-title h2 { margin-bottom:4px; font-weight:600; letter-spacing:0.06em; }
        .channel { padding:7px 12px; border:1px solid var(--bronze); border-radius:999px; color:var(--brass); font-size:11px; letter-spacing:0.12em; text-transform:uppercase; }
        .banner { width:100%; height:154px; flex-shrink:0; border:1px solid var(--line); border-radius:12px; }

        .app-list { min-height:0; overflow:auto; flex:1; display:flex; flex-direction:column; }
        .app-card,.history-row { min-height:84px; flex-shrink:0; margin-bottom:9px; padding:12px; border:1px solid var(--line); border-radius:14px; background:var(--raised); display:flex; align-items:center; gap:14px; }
        .history-row { min-height:64px; }
        .app-icon { width:48px; height:48px; flex-shrink:0; border:2px solid var(--bronze); border-radius:12px; background:var(--screen); color:var(--accent); display:flex; align-items:center; justify-content:center; font-size:22px; font-weight:600; }
        .app-icon-image { width:48px; height:48px; flex-shrink:0; border-radius:12px; }
        .settings-stack { gap:16px; }
        .section-title { flex-shrink:0; }
        .startup { flex-shrink:0; display:flex; flex-direction:column; gap:8px; }
        .startup .steps-title { margin:0; }
        .startup-note { color:var(--muted); font-size:12px; }
        .startup-row { flex-shrink:0; padding:10px 12px; border:1px solid var(--line); border-radius:12px; background:var(--raised); display:flex; align-items:center; gap:12px; }
        .row-icon { width:32px; height:32px; flex-shrink:0; border-radius:8px; }
        .row-initial { width:32px; height:32px; flex-shrink:0; border:2px solid var(--bronze); border-radius:8px; background:var(--screen); color:var(--accent); align-items:center; justify-content:center; font-family:"Bahnschrift","Segoe UI",sans-serif; font-weight:600; }
        .startup-toggle { min-width:72px; min-height:34px; padding:0 14px; flex-shrink:0; border:1px solid var(--line); border-radius:999px; background:transparent; color:var(--muted); display:block; text-align:center; line-height:32px; font-family:"Bahnschrift","Segoe UI",sans-serif; letter-spacing:0.12em; text-transform:uppercase; font-size:12px; }
        .startup-toggle:hover { color:var(--text); border-color:var(--phosphor-line); }
        .title-actions { display:flex; align-items:center; gap:10px; flex-shrink:0; }
        .add-app,.pill { min-height:34px; padding:0 14px; border:1px solid var(--phosphor-line); border-radius:999px; background:var(--screen); color:var(--accent); display:block; text-align:center; line-height:32px; font-size:12px; }
        .add-app:hover,.pill:hover { border-color:var(--accent-soft); }
        .index-filter { min-height:42px; padding:0 14px; flex-shrink:0; border:1px solid var(--line); border-radius:11px; background:transparent; color:var(--muted); display:block; text-align:center; line-height:40px; }
        .index-filter:hover { color:var(--text); }
        .index-filter.selected { background:var(--screen); border-color:var(--phosphor-line); color:var(--accent); }
        .app-copy p.warn { color:var(--bad); }
        .index-list { flex:1; min-height:0; }
        .choice { display:flex; align-items:center; gap:6px; flex-shrink:0; }
        .check-every { min-height:34px; padding:0 14px; flex-shrink:0; border:1px solid var(--line); border-radius:999px; background:transparent; color:var(--muted); display:block; text-align:center; line-height:32px; font-size:12px; }
        .check-every:hover { color:var(--text); }
        .check-every.selected { background:var(--screen); border-color:var(--accent-soft); color:var(--accent); }
        .lib-card:hover,.index-card:hover { border-color:var(--phosphor-line); }
        .detail-head { display:flex; align-items:center; gap:14px; min-width:0; }
        .detail-actions { flex-shrink:0; display:flex; flex-wrap:wrap; gap:8px; }
        .template-note { flex-shrink:0; }
        .template { flex-shrink:0; margin-top:8px; padding:12px 14px; border:1px solid var(--line); border-radius:12px; background:var(--screen); color:var(--text); font-family:"Cascadia Mono","Consolas",monospace; font-size:12px; white-space:pre-wrap; }
        .add-row { flex-shrink:0; display:flex; align-items:center; gap:10px; }
        .add-field { flex:1; min-width:0; }
        .add-form { flex-shrink:0; flex-direction:column; gap:6px; }
        .field-label { margin-top:6px; color:var(--muted); font-size:12px; }
        .detect,.go { min-height:42px; min-width:96px; padding:0 16px; border:1px solid var(--phosphor-line); border-radius:11px; background:var(--screen); color:var(--accent); display:block; text-align:center; line-height:40px; }
        .folder-card { flex-shrink:0; margin-bottom:9px; padding:12px; border:1px solid var(--line); border-radius:14px; background:var(--raised); display:flex; flex-direction:column; gap:12px; }
        .folder-head { display:flex; align-items:center; gap:14px; }
        .folder-actions { display:flex; align-items:center; justify-content:space-between; gap:12px; flex-wrap:wrap; }
        .keep { align-items:center; gap:8px; color:var(--muted); font-size:12px; }
        .keep-step { width:34px; height:34px; border:1px solid var(--line); border-radius:9px; background:transparent; color:var(--muted); display:block; padding:0; text-align:center; line-height:32px; }
        .keep-step:hover { color:var(--text); border-color:var(--phosphor-line); }
        .app-copy span.warn { color:var(--bad); }
        .app-copy span.update { color:var(--amber); }
        .app-copy span.ready { color:var(--accent); }
        .startup-toggle.on { background:var(--screen); border-color:var(--accent-soft); color:var(--accent); }
        .app-copy { min-width:0; flex:1; display:flex; flex-direction:column; gap:3px; }
        .app-copy h3 { font-size:16px; }
        .app-copy p,.app-copy span { font-size:12px; }
        .when { width:118px; flex-shrink:0; font-size:12px; }
        .state { min-width:92px; color:var(--muted); font-size:12px; text-align:right; }
        .state.ready { color:var(--accent); }
        .state.update { color:var(--amber); }
        .state.warn { color:var(--bad); }
        .actions { display:flex; align-items:center; gap:8px; flex-shrink:0; }
        .act.primary { min-width:92px; }
        .act.primary.locked { border-color:var(--line); background:transparent; color:var(--muted); }

        .facts { flex-shrink:0; display:flex; flex-direction:column; gap:8px; }
        .fact { padding:10px 12px; border:1px solid var(--line); border-radius:12px; background:var(--raised); display:flex; align-items:center; gap:14px; }
        .fact span { width:150px; flex-shrink:0; color:var(--muted); font-size:12px; }
        .fact p { min-width:0; flex:1; font-size:13px; }
        .steps-title { flex-shrink:0; margin-top:16px; margin-bottom:8px; font-size:14px; }
        .step { flex-shrink:0; padding:6px 0; display:flex; align-items:center; gap:12px; }
        .step p { font-size:13px; }
        .step-state { width:52px; flex-shrink:0; color:var(--muted); font-size:12px; }
        .step-state.done { color:var(--accent); }
        .review-actions { display:flex; justify-content:flex-end; gap:10px; }
        .confirm { min-width:132px; background:#0a4a0e; border-color:var(--accent); color:#eaffdf; }

        .footer { display:flex; flex-direction:column; gap:4px; }
        .progress { display:flex; align-items:center; gap:8px; color:var(--amber); font-size:12px; }
        .led { width:8px; height:8px; flex-shrink:0; border-radius:999px; background:var(--amber); box-shadow:0 0 8px #fad002aa; }
        .status { min-height:20px; font-size:12px; }
        .empty { flex-shrink:0; padding:24px 0; font-size:13px; }
        @media (max-width:760px) { .shell{padding:18px}.summary{grid-template-columns:1fr}.content{flex:none;flex-direction:column}.panel{flex:none;min-height:560px}.rail{width:100%;flex-direction:row}.rail button{flex:1}.app-card{flex-wrap:wrap}.app-copy{min-width:220px}.state{text-align:left}.fact{flex-wrap:wrap} }
        """;
}
