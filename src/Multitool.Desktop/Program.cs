using System.Diagnostics;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using CupriFace;
using CupriFace.Diagnostics;
using CupriFace.Shell;
using Multitool.App;
using Multitool.Core;
using Multitool.Desktop;
using Multitool.Engine;
using SkiaSharp;

const int ReviewWidth = 1120;
const int ReviewHeight = 760;
(int Width, int Height)[] viewports = [(ReviewWidth, ReviewHeight), (720, 900)];
var version = RunningVersion();

// Multitool is a Windows application, so it opens no console at sign-in; the review commands print to
// the terminal that ran them.
if (args.Any(argument => argument.ToLowerInvariant() is "--doctor" or "--snapshot" or "--version"))
    ParentConsole.Attach();

// The startup check an update runs against the new executable before it commits: the bundle extracts,
// the renderer and its native libraries load and draw, and Multitool's state files read. Nothing changes.
// It comes first, so whatever arguments the update carries cannot turn it into another role.
if (Option(SelfUpdater.VerifyRole) is { } verifyResult)
{
    try
    {
        using (var check = new MultitoolApp("library").CreateDocument())
        using (check.RenderToImage(ReviewWidth, ReviewHeight)) { }
        var checkPaths = Option("--data-root") is { } checkRoot ? MultitoolPaths.Isolated(Path.GetFullPath(checkRoot)) : MultitoolPaths.ForCurrentUser();
        _ = new CatalogLoader(checkPaths).Load();
        _ = new RegistryStore(checkPaths).Load();
        File.WriteAllText(verifyResult, $"ok {version}");
        return 0;
    }
    catch (Exception exception)
    {
        File.WriteAllText(verifyResult, $"failed {exception.GetType().Name}");
        return 1;
    }
}

if (args.Contains("--version", StringComparer.OrdinalIgnoreCase))
{
    Console.WriteLine($"Multitool {version}");
    return 0;
}

if (args.Contains("--doctor", StringComparer.OrdinalIgnoreCase))
{
    var clean = true;
    foreach (var view in ReviewData.Views)
    {
        var app = new MultitoolApp(view);
        var report = CupriDoctor.Check(app.Html, app.Css, viewports, model: app.Model, configure: app.Configure);
        Console.WriteLine($"[{view}] {report}");
        clean &= report.IsClean;
    }

    return clean ? 0 : 2;
}

var snapshotIndex = Array.FindIndex(args, argument => string.Equals(argument, "--snapshot", StringComparison.OrdinalIgnoreCase));
if (snapshotIndex >= 0)
{
    var output = snapshotIndex + 1 < args.Length ? args[snapshotIndex + 1] : Path.Combine("artifacts", "multitool.png");
    var view = Option("--view") ?? "library";
    var app = new MultitoolApp(view);
    var report = CupriDoctor.Check(app.Html, app.Css, viewports, model: app.Model, configure: app.Configure);
    Console.WriteLine(report);
    if (!report.IsClean)
        return 2;

    var fullPath = Path.GetFullPath(output);
    Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
    using var document = app.CreateDocument();
    using (document.RenderToImage(ReviewWidth, ReviewHeight)) { }
    using var image = document.RenderToImage(ReviewWidth, ReviewHeight);
    using var data = image.Encode(SKEncodedImageFormat.Png, 95);
    using var file = File.Create(fullPath);
    data.SaveTo(file);
    File.WriteAllText(Path.ChangeExtension(fullPath, ".tree.txt"), document.DumpTree());
    Console.WriteLine($"Snapshot: {fullPath}");
    return 0;
}

// --data-root keeps all state, installs, and config roots under one folder for trials and demos.
var dataRoot = Option("--data-root");
var paths = dataRoot is null ? MultitoolPaths.ForCurrentUser() : MultitoolPaths.Isolated(Path.GetFullPath(dataRoot));

using var http = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = true, MaxAutomaticRedirections = 5 });
http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Multitool", ReleaseVersion.TryParse(version, out var userAgent) ? userAgent.Number.ToString(3) : "0.0.0"));

var providers = new ReleaseProviderFactory(http);
var processes = new ProcessController();
var engine = new TransactionEngine(paths, providers, new HealthChecker(http, processes), processes, Architecture());

// Sign-in entries, updates, and the restart after one run this executable again, carrying --data-root
// so a trial setup stays a trial.
string[] launcherArguments = dataRoot is null ? [] : ["--data-root", Path.GetFullPath(dataRoot)];
var identity = new MultitoolIdentity(version, Environment.ProcessPath, IsRelease(), launcherArguments);

// The apply role: a verified copy of Multitool.exe, started by the normal process just before it exits,
// replaces the installed executable, checks that it starts, and opens it (or the restored old one).
if (Option(SelfUpdater.ApplyRole) is { } journalPath)
{
    var updater = new SelfUpdater(paths, providers, identity, new ProcessProgramHost(), Architecture(), new ActivityLog(paths, Redactor.ForCurrentUser(paths)));
    return await updater.ApplyAsync(Path.GetFullPath(journalPath), Environment.ProcessPath!, CancellationToken.None);
}

var startup = new StartupEntries(new WindowsStartupRegistry(), Environment.ProcessPath!, launcherArguments);
var service = new MultitoolService(paths, engine, providers, processes, startup, http, identity, new ProcessProgramHost(), new WindowsShortcutStore());
var minimized = args.Contains("--minimized", StringComparer.OrdinalIgnoreCase);

// The sign-in role: start an installed application's active version, put it out of the way, and exit
// without showing Multitool. Going through Multitool keeps the entry right across updates and rollbacks.
if (Option("--launch") is { } launchId)
{
    service.Start();
    try
    {
        var processId = service.Launch(launchId);
        if (minimized && processId is { } id && service.CatalogEntry(launchId) is { Elevated: false } entry)
            WindowMinimizer.Apply(id, entry.StartMinimized, TimeSpan.FromSeconds(30));
        return 0;
    }
    catch (OperationFailedException)
    {
        return 1;
    }
}

if (minimized)
    _ = Task.Run(() => WindowMinimizer.Apply(Environment.ProcessId, MinimizeMode.Taskbar, TimeSpan.FromSeconds(30)));

using var desktop = new WindowsDesktop();
DesktopHost.Run(new MultitoolApp(service, desktop, minimized));
return 0;

string? Option(string name)
{
    var index = Array.FindIndex(args, argument => string.Equals(argument, name, StringComparison.OrdinalIgnoreCase));
    return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
}

// The version in the executable's version resource, which is what an update checks on a download
// before running it; the assembly version is the fallback when running from source.
static string RunningVersion()
{
    if (Environment.ProcessPath is { } path && FileVersionInfo.GetVersionInfo(path).ProductVersion is { Length: > 0 } product &&
        ReleaseVersion.TryParse(product, out var parsed))
        return parsed.ToString();
    return typeof(Program).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";
}

// eng/Package.ps1 builds the release with -p:MultitoolRelease=true. Only that build replaces itself.
static bool IsRelease()
{
#if MULTITOOL_RELEASE
    return true;
#else
    return false;
#endif
}

static string Architecture() => RuntimeInformation.OSArchitecture switch
{
    System.Runtime.InteropServices.Architecture.Arm64 => "win-arm64",
    System.Runtime.InteropServices.Architecture.X86 => "win-x86",
    _ => "win-x64"
};
