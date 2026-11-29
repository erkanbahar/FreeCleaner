param(
    [ValidateSet('win-x64', 'win-arm64')]
    [string]$Runtime = 'win-x64',
    [switch]$IncludePortableFlag,
    [switch]$ReadyToRun,
    [switch]$GenerateWingetManifests
)

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
$projPath = Join-Path $repoRoot 'FreeCleaner\FreeCleaner.csproj'
$outDirName = if ($Runtime -eq 'win-arm64') { 'portable-arm64' } else { 'portable' }
$outDir = Join-Path $repoRoot (Join-Path 'artifacts' $outDirName)

$publishArgs = @(
    'publish', $projPath,
    '-c', 'Release',
    '-r', $Runtime,
    '--self-contained', 'true',
    '-p:PublishSingleFile=true',
    '-p:IncludeNativeLibrariesForSelfExtract=true',
    '-p:EnableCompressionInSingleFile=true',
    '-p:TreatWarningsAsErrors=true',
    '-o', $outDir
)

if ($ReadyToRun) {
    $publishArgs += '-p:PublishReadyToRun=true'
}

Write-Host "Publishing FreeCleaner Pro (Single-File Portable $Runtime .NET 10, ReadyToRun=$ReadyToRun) -> $outDir" -ForegroundColor Cyan
& dotnet @publishArgs
if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish failed with exit code $LASTEXITCODE"
}

if ($IncludePortableFlag) {
    $flagPath = Join-Path $outDir 'portable.flag'
    "FreeCleaner Pro Portable Mode enabled" | Set-Content -Path $flagPath -Encoding UTF8
    Write-Host "Created portable.flag -> $flagPath" -ForegroundColor Yellow
}

$exePath = Join-Path $outDir 'FreeCleaner.exe'
$sha256 = ''
if (Test-Path $exePath) {
    $sha256 = (Get-FileHash -Path $exePath -Algorithm SHA256).Hash.ToLowerInvariant()
    Write-Host "SHA-256 (FreeCleaner.exe): $sha256" -ForegroundColor Cyan
}

if ($GenerateWingetManifests) {
    [xml]$csprojXml = Get-Content -Path $projPath -Encoding UTF8
    $ver = $csprojXml.Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
    if ([string]::IsNullOrWhiteSpace($ver)) { $ver = '5.3.0' }
    $tag = "v$ver"
    $wingetSourceDir = Join-Path $repoRoot 'installer\winget'
    $wingetOutDir = Join-Path $outDir 'winget'
    New-Item -ItemType Directory -Force -Path $wingetOutDir | Out-Null

    $shaUpper = if ($Runtime -eq 'win-x64' -and -not [string]::IsNullOrWhiteSpace($sha256)) { $sha256.ToUpperInvariant() } else { 'REPLACE_WITH_RELEASE_SHA256' }
    $arm64ZipHashUpper = 'REPLACE_WITH_ARM64_ZIP_SHA256'
    if ($Runtime -eq 'win-arm64' -and (Test-Path $exePath)) {
        $arm64ZipPreview = Join-Path $outDir "FreeCleaner-Portable-win-arm64-$tag.zip"
        Compress-Archive -Path $exePath -DestinationPath $arm64ZipPreview -Force
        $arm64ZipHashUpper = (Get-FileHash -Path $arm64ZipPreview -Algorithm SHA256).Hash.ToUpperInvariant()
    }
    foreach ($manifest in Get-ChildItem -Path $wingetSourceDir -Filter '*.yaml') {
        $content = (Get-Content -Path $manifest.FullName -Raw -Encoding UTF8) `
            -replace 'REPLACE_WITH_RELEASE_SHA256', $shaUpper `
            -replace 'REPLACE_WITH_ARM64_ZIP_SHA256', $arm64ZipHashUpper `
            -replace 'FreeCleaner-Portable-win-arm64-v\d+\.\d+\.\d+\.zip', "FreeCleaner-Portable-win-arm64-$tag.zip" `
            -replace '(?m)^PackageVersion:\s*\d+\.\d+\.\d+', "PackageVersion: $ver" `
            -replace '/releases/download/v\d+\.\d+\.\d+/', "/releases/download/$tag/" `
            -replace '/releases/tag/v\d+\.\d+\.\d+', "/releases/tag/$tag"
        Set-Content -Path (Join-Path $wingetOutDir $manifest.Name) -Value $content -Encoding UTF8 -NoNewline
    }
    Write-Host "Generated Winget manifests ($ver) -> $wingetOutDir" -ForegroundColor Yellow
}

Write-Host "Portable build complete!" -ForegroundColor Green
