using Multitool.Core;
using Xunit;

namespace Multitool.Tests;

public sealed class UpgradePlannerTests
{
    private const string Digest = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
    private readonly UpgradePlanner planner = new();

    [Fact]
    public void Update_backs_up_and_carries_settings_before_switching_versions()
    {
        var target = new ReleaseTarget("wixely.bantz", "Bantz", new Version(2, 0), Digest, 1024);
        var installed = new InstalledApp("wixely.bantz", new Version(1, 5), IsRunning: true);

        var plan = planner.Plan(target, installed);
        var steps = plan.Steps.Select(step => step.Kind).ToArray();

        Assert.Equal(OperationKind.Update, plan.Kind);
        Assert.True(Array.IndexOf(steps, OperationStepKind.BackUpConfiguration) < Array.IndexOf(steps, OperationStepKind.CarryConfiguration));
        Assert.True(Array.IndexOf(steps, OperationStepKind.CarryConfiguration) < Array.IndexOf(steps, OperationStepKind.SwitchActiveVersion));
        Assert.True(Array.IndexOf(steps, OperationStepKind.SwitchActiveVersion) < Array.IndexOf(steps, OperationStepKind.RunHealthCheck));
    }

    [Fact]
    public void Install_has_no_backup_or_carried_settings()
    {
        var target = new ReleaseTarget("wixely.kino", "Kino", new Version(1, 0), Digest, 2048);

        var plan = planner.Plan(target, installed: null);

        Assert.Equal(OperationKind.Install, plan.Kind);
        Assert.DoesNotContain(plan.Steps, step => step.Kind is OperationStepKind.BackUpConfiguration or OperationStepKind.CarryConfiguration);
    }

    [Fact]
    public void Health_is_checked_only_when_Multitool_restarts_the_app()
    {
        var target = new ReleaseTarget("wixely.shade", "Shade", new Version(2, 0), Digest, 512);

        var closed = planner.Plan(target, new InstalledApp("wixely.shade", new Version(1, 0), IsRunning: false));
        var running = planner.Plan(target, new InstalledApp("wixely.shade", new Version(1, 0), IsRunning: true));

        Assert.DoesNotContain(closed.Steps, step => step.Kind is OperationStepKind.StartApplication or OperationStepKind.RunHealthCheck);
        Assert.Contains(running.Steps, step => step.Kind == OperationStepKind.RunHealthCheck);
    }

    [Fact]
    public void Downgrade_is_refused()
    {
        var target = new ReleaseTarget("wixely.shade", "Shade", new Version(1, 0), Digest, 512);
        var installed = new InstalledApp("wixely.shade", new Version(2, 0));

        var error = Assert.Throws<InvalidOperationException>(() => planner.Plan(target, installed));

        Assert.Contains("Downgrades", error.Message);
    }

    [Fact]
    public void Package_is_verified_before_anything_from_it_runs()
    {
        var target = new ReleaseTarget("wixely.bantz", "Bantz", new Version(2, 0), Digest, 1024);
        var installed = new InstalledApp("wixely.bantz", new Version(1, 5), IsRunning: true);

        var steps = planner.Plan(target, installed).Steps.Select(step => step.Kind).ToList();
        var verify = steps.IndexOf(OperationStepKind.VerifyPackage);

        Assert.True(verify > steps.IndexOf(OperationStepKind.Download));
        Assert.True(verify < steps.IndexOf(OperationStepKind.ExtractToStaging));
        Assert.True(verify < steps.IndexOf(OperationStepKind.CarryConfiguration));
        Assert.True(verify < steps.IndexOf(OperationStepKind.StartApplication));
        Assert.True(verify < steps.IndexOf(OperationStepKind.RunHealthCheck));
    }

    [Fact]
    public void Package_without_sha256_is_refused()
    {
        var target = new ReleaseTarget("wixely.mcphub", "MCPHub", new Version(1, 0), "missing", 512);

        Assert.Throws<InvalidOperationException>(() => planner.Plan(target, installed: null));
    }
}
