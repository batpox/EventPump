param([string]$MetalToolsPath = '../metalTools')
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$shared = (Resolve-Path (Join-Path $root $MetalToolsPath)).Path
$feed = Join-Path $shared 'artifacts/development-feed'
dotnet pack (Join-Path $shared 'metalTools.slnx') -c Release -o $feed
if ($LASTEXITCODE -ne 0) { throw 'metalTools packaging failed' }
dotnet nuget update source metalToolsDevelopment --source $feed
if ($LASTEXITCODE -ne 0) { dotnet nuget add source $feed --name metalToolsDevelopment }
if ($LASTEXITCODE -ne 0) { throw 'NuGet source setup failed' }
Write-Host 'Shared metalTools packages are ready. Restore/build the solution now.'
