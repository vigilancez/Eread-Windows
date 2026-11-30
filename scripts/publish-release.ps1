param(
    [string]$Version = "",
    [switch]$SkipTests
)

$ErrorActionPreference = "Stop"

$repoRoot = Split-Path -Parent $PSScriptRoot
$appProject = Join-Path $repoRoot "EreadWindows\EreadWindows.csproj"
$testProject = Join-Path $repoRoot "EreadWindows.Tests\EreadWindows.Tests.csproj"
$launcherSource = Join-Path $PSScriptRoot "EreadLauncher.cs"
$appIcon = Join-Path $repoRoot "EreadWindows\Assets\AppIcon.ico"
$appManifest = Join-Path $repoRoot "EreadWindows\app.manifest"

if ([string]::IsNullOrWhiteSpace($Version)) {
    [xml]$csproj = Get-Content -Path $appProject -Encoding UTF8
    $Version = ($csproj.Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1)
    if ([string]::IsNullOrWhiteSpace($Version)) {
        $Version = "1.0.0"
    }
}

$env:DOTNET_CLI_TELEMETRY_OPTOUT = "1"

if (-not $SkipTests) {
    Write-Host "[1/5] Running unit tests..." -ForegroundColor Cyan
    & dotnet test $testProject -c Release
    if ($LASTEXITCODE -ne 0) {
        throw "Unit tests failed with exit code $LASTEXITCODE."
    }
}

$distRoot = Join-Path $repoRoot "dist"
$packageName = "Eread-v$Version-win-x64"
$stageDir = Join-Path $distRoot $packageName
$appDir = Join-Path $stageDir "app"
$zipPath = Join-Path $distRoot "$packageName.zip"

if (Test-Path $stageDir) {
    Remove-Item -Path $stageDir -Recurse -Force
}
if (Test-Path $zipPath) {
    Remove-Item -Path $zipPath -Force
}
New-Item -ItemType Directory -Path $appDir -Force | Out-Null

Write-Host "[2/5] Publishing self-contained win-x64 Release build into app/..." -ForegroundColor Cyan
& dotnet publish $appProject `
    -c Release `
    -r win-x64 `
    --self-contained true `
    -p:Platform=x64 `
    -p:WindowsAppSDKSelfContained=true `
    -p:DebugType=None `
    -p:DebugSymbols=false `
    -o $appDir

if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish failed with exit code $LASTEXITCODE."
}

Write-Host "[3/5] Trimming unused locale folders and debug symbols..." -ForegroundColor Cyan
$keepLocales = @("zh-CN", "zh-Hans", "en-US")
Get-ChildItem -Path $appDir -Directory | ForEach-Object {
    # Match BCP-47 culture directories (e.g. fr-FR, ar-SA, sr-Latn-RS, zh-TW)
    if ($_.Name -match '^[a-z]{2,3}(-[A-Za-z0-9]+)+$' -and ($keepLocales -notcontains $_.Name)) {
        Remove-Item -Path $_.FullName -Recurse -Force
    }
}

Get-ChildItem -Path $appDir -Recurse -File -Include *.pdb,*.xml | ForEach-Object {
    if ($_.Extension -eq ".pdb") {
        Remove-Item -Path $_.FullName -Force
    }
    elseif ($_.Extension -eq ".xml") {
        $siblingDll = [System.IO.Path]::ChangeExtension($_.FullName, ".dll")
        if (Test-Path $siblingDll) {
            Remove-Item -Path $_.FullName -Force
        }
    }
}

Write-Host "[4/5] Compiling clean root launcher Eread.exe..." -ForegroundColor Cyan
$cscPath = Join-Path $env:WINDIR "Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if (-not (Test-Path $cscPath)) {
    throw "Windows .NET Framework C# compiler not found at $cscPath."
}

$versionParts = ($Version -split '[^0-9]+' | Where-Object { $_ -ne '' })
while ($versionParts.Count -lt 4) { $versionParts += "0" }
$assemblyVersion = ($versionParts[0..3] -join '.')

$tempVersionFile = Join-Path $env:TEMP "EreadLauncherVersion_$PID.cs"
@"
using System.Reflection;
[assembly: AssemblyVersion("$assemblyVersion")]
[assembly: AssemblyFileVersion("$assemblyVersion")]
[assembly: AssemblyInformationalVersion("$Version")]
"@ | Set-Content -Path $tempVersionFile -Encoding UTF8

try {
    $rootLauncherExe = Join-Path $stageDir "Eread.exe"
    & $cscPath `
        /nologo `
        /target:winexe `
        /platform:x64 `
        /optimize+ `
        /utf8output `
        "/win32icon:$appIcon" `
        "/win32manifest:$appManifest" `
        "/out:$rootLauncherExe" `
        $launcherSource `
        $tempVersionFile

    if ($LASTEXITCODE -ne 0) {
        throw "Failed to compile root launcher Eread.exe (exit code $LASTEXITCODE)."
    }
}
finally {
    if (Test-Path $tempVersionFile) {
        Remove-Item -Path $tempVersionFile -Force -ErrorAction SilentlyContinue
    }
}

foreach ($docFile in @("LICENSE", "README.md")) {
    $src = Join-Path $repoRoot $docFile
    if (Test-Path $src) {
        Copy-Item -Path $src -Destination (Join-Path $stageDir $docFile) -Force
    }
}

Write-Host "[5/5] Compressing release archive..." -ForegroundColor Cyan
$ProgressPreference = "SilentlyContinue"
Compress-Archive -Path $stageDir -DestinationPath $zipPath -CompressionLevel Optimal

$stagedFiles = Get-ChildItem -Path $stageDir -Recurse -File
$stagedMB = [math]::Round((($stagedFiles | Measure-Object Length -Sum).Sum / 1MB), 1)
$zipMB = [math]::Round(((Get-Item $zipPath).Length / 1MB), 1)

Write-Host ""
Write-Host "Release package created successfully!" -ForegroundColor Green
Write-Host "  Root   : $stageDir"
Write-Host "  Total  : $($stagedFiles.Count) files, $stagedMB MB"
Write-Host "  Archive: $zipPath ($zipMB MB)"
