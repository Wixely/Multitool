[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')]
    [string] $Configuration = 'Release'
)

# Restores with a vulnerability audit, builds, runs the tests, and runs the interface doctor over every
# review view. CI and the release workflow run exactly this.
$ErrorActionPreference = 'Stop'
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
Push-Location $repoRoot
try {
    dotnet restore Multitool.slnx -p:NuGetAudit=true -p:NuGetAuditMode=all
    if ($LASTEXITCODE -ne 0) { throw 'Restore or NuGet audit failed.' }

    dotnet build Multitool.slnx -c $Configuration --no-restore
    if ($LASTEXITCODE -ne 0) { throw 'Build failed.' }

    dotnet test --project tests/Multitool.Tests/Multitool.Tests.csproj -c $Configuration --no-build
    if ($LASTEXITCODE -ne 0) { throw 'Tests failed.' }

    dotnet run --project src/Multitool.Desktop -c $Configuration --no-build -- --doctor
    if ($LASTEXITCODE -ne 0) { throw 'The interface doctor reported problems.' }
}
finally {
    Pop-Location
}
