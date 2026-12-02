namespace Multitool.Core;

/// <summary>The release a plan installs, as resolved from the catalog and the provider.</summary>
public sealed record ReleaseTarget(
    string Id,
    string Name,
    Version Version,
    string ArtifactSha256,
    long ArtifactLength,
    bool HasHealthCheck = true,
    bool CarriesConfiguration = true);

public sealed record InstalledApp(
    string Id,
    Version Version,
    bool IsRunning = false);

public enum OperationKind
{
    Install,
    Update,
    Repair,
    Rollback,
    Uninstall
}

public enum OperationStepKind
{
    Download,
    VerifyPackage,
    StopApplication,
    BackUpConfiguration,
    ExtractToStaging,
    CarryConfiguration,
    ValidateStaging,
    SwitchActiveVersion,
    StartApplication,
    RunHealthCheck,
    Commit,
    RetainRollback
}

public sealed record OperationStep(OperationStepKind Kind, bool IsRollbackBoundary = false);

public sealed record OperationPlan(
    OperationKind Kind,
    string AppId,
    Version TargetVersion,
    IReadOnlyList<OperationStep> Steps);
