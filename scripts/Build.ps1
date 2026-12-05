# Builds HunterTools, runs the offline checks and stages the package:
# artifacts/package/nativePC/plugins/CSharp/HunterTools/HunterTools.dll,
# its manifest (artifacts/package/manifest.json) and the pointer artifacts/package.json.
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$dotnet = Join-Path $root '.tools\dotnet\dotnet.exe'
if (-not (Test-Path -LiteralPath $dotnet)) { throw 'Local .NET 8 SDK missing: copy one to .tools\dotnet (see README.md).' }
$env:DOTNET_CLI_HOME = Join-Path $root '.dotnet-home'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = '1'
$env:NUGET_PACKAGES = Join-Path $root '.nuget\packages'
$lock = Get-Content -Raw (Join-Path $root 'references.lock.json') | ConvertFrom-Json
foreach ($entry in $lock.vendor.sha256.PSObject.Properties) {
    $file = Join-Path $root "vendor\spl-2.0.0\$($entry.Name)"
    if (-not (Test-Path -LiteralPath $file)) { throw "Missing compile reference vendor\spl-2.0.0\$($entry.Name) (see README.md)." }
    if ((Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash.ToLower() -ne $entry.Value) { throw "Compile reference hash differs: $($entry.Name)" }
}
Push-Location $root
try {
    foreach ($project in 'src\HunterTools\HunterTools.csproj', 'tools\Checks\Checks.csproj') {
        & $dotnet restore $project --configfile (Join-Path $root 'NuGet.Config') --nologo
        if ($LASTEXITCODE -ne 0) { throw "Restore failed: $project" }
    }
    & $dotnet build 'src\HunterTools\HunterTools.csproj' --configuration Release --no-restore --nologo
    if ($LASTEXITCODE -ne 0) { throw 'Build failed.' }
    & $dotnet run --project 'tools\Checks\Checks.csproj' --configuration Release --no-restore
    if ($LASTEXITCODE -ne 0) { throw 'Offline checks failed.' }

    [xml]$csproj = Get-Content 'src\HunterTools\HunterTools.csproj'
    $version = $csproj.Project.PropertyGroup.Version
    $package = Join-Path $root 'artifacts\package'
    $pluginDir = Join-Path $package 'nativePC\plugins\CSharp\HunterTools'
    if (Test-Path -LiteralPath $package) { Remove-Item -LiteralPath $package -Recurse -Force }
    New-Item -ItemType Directory -Path $pluginDir -Force | Out-Null
    Copy-Item 'src\HunterTools\bin\Release\net8.0\HunterTools.dll' $pluginDir
    $files = Get-ChildItem -LiteralPath $package -Recurse -File | ForEach-Object {
        $hash = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLower()
        [ordered]@{ relative = $_.FullName.Substring($package.Length + 1).Replace('\', '/'); source = $_.FullName; hash = $hash; sha256 = $hash }
    }
    $manifest = [ordered]@{ schema = 1; packageKind = 'HunterTools'; version = $version; runtimeValidated = $false
        loaderRelease = '2.0.0'; loaderCoreSha256 = $lock.vendor.sha256.'SharpPluginLoader.Core.dll'; files = @($files) }
    [IO.File]::WriteAllText((Join-Path $package 'manifest.json'), ($manifest | ConvertTo-Json -Depth 5))
    [IO.File]::WriteAllText((Join-Path $root 'artifacts\package.json'), (@{ manifest = (Join-Path $package 'manifest.json') } | ConvertTo-Json))
    Write-Host "Staged HunterTools $version at $pluginDir"
} finally { Pop-Location }
