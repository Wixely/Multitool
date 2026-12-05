[CmdletBinding()]
param(
    # The release version, such as 0.1.0 from the tag v0.1.0. Defaults to the version in the desktop project.
    [string] $Version,
    [switch] $SkipSmokeTest
)

# Publishes the release: one trimmed, self-contained Multitool.exe. It then runs the published file
# the way an update does (--version, the startup check, the doctor, a snapshot) and writes the
# release asset with its SHA-256 beside it.
$ErrorActionPreference = 'Stop'
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
Push-Location $repoRoot
try {
    $project = 'src/Multitool.Desktop/Multitool.Desktop.csproj'
    if (-not $Version) { $Version = (dotnet msbuild $project -getProperty:Version).Trim() }
    if ($Version -notmatch '^\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?$') { throw "'$Version' is not a release version such as 0.1.0." }
    $numeric = ($Version -split '-')[0]
    $publish = Join-Path $repoRoot 'artifacts/publish/win-x64'
    $release = Join-Path $repoRoot 'artifacts/release'
    Remove-Item -Recurse -Force $publish, $release -ErrorAction SilentlyContinue

    dotnet publish $project -c Release -r win-x64 --self-contained -o $publish `
        -p:Trim=true -p:MultitoolRelease=true -p:DebugType=None `
        "-p:Version=$Version" "-p:AssemblyVersion=$numeric.0" "-p:FileVersion=$numeric.0"
    if ($LASTEXITCODE -ne 0) { throw 'Publish failed.' }

    $exe = Join-Path $publish 'Multitool.exe'
    $unexpected = Get-ChildItem $publish | Where-Object { $_.Name -ne 'Multitool.exe' }
    if ($unexpected) { throw "The publish folder holds more than Multitool.exe: $($unexpected.Name -join ', ')" }

    if (-not $SkipSmokeTest) {
        $evidence = Join-Path $repoRoot 'artifacts/test-results'
        New-Item -ItemType Directory -Force $evidence | Out-Null

        # An update reads this version from the file before running it, and the startup check reports it.
        $product = (Get-Item $exe).VersionInfo.ProductVersion -replace '\+.*$', ''
        if ($product -ne $Version) { throw "The executable says it is version '$product', not $Version." }
        $printed = (& $exe --version | Out-String).Trim()
        if ($printed -ne "Multitool $Version") { throw "--version printed '$printed'." }

        $startup = Join-Path $evidence 'verify-startup.txt'
        $check = Start-Process $exe -ArgumentList @('--verify-startup', $startup) -Wait -PassThru
        if ($check.ExitCode -ne 0 -or (Get-Content $startup -Raw).Trim() -ne "ok $Version") { throw "The startup check failed: $(Get-Content $startup -Raw)" }

        # Multitool.exe is a Windows-subsystem program: PowerShell waits for it only when its output is piped.
        & $exe --doctor | Out-Host
        if ($LASTEXITCODE -ne 0) { throw 'The published doctor reported problems.' }
        & $exe --snapshot (Join-Path $evidence 'multitool.png') | Out-Host
        if ($LASTEXITCODE -ne 0) { throw 'The published snapshot failed.' }
    }

    New-Item -ItemType Directory -Force $release | Out-Null
    $binary = Join-Path $release "multitool-v$Version-win-x64.exe"
    Copy-Item $exe $binary
    $hash = (Get-FileHash $binary -Algorithm SHA256).Hash.ToLowerInvariant()
    Set-Content -Path "$binary.sha256" -Value "$hash  $([IO.Path]::GetFileName($binary))" -Encoding ascii
    Get-ChildItem $release | ForEach-Object { '{0,12:N0}  {1}' -f $_.Length, $_.Name }
}
finally {
    Pop-Location
}
