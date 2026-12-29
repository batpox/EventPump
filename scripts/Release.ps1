<#
.SYNOPSIS
Publishes a timestamped Windows x64 release or deploys it as a Windows service.
.EXAMPLE
.\scripts\Release.ps1 Publish
.EXAMPLE
.\scripts\Release.ps1 Deploy
.EXAMPLE
.\scripts\Release.ps1 Deploy -Release '2026-12-11_130000_000'
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory, Position = 0)][ValidateSet('Publish', 'Deploy')][string]$Action,
    
    [string]$ReleaseRoot = 'D:\Releases',
    [ValidatePattern('^\d{4}-\d{2}-\d{2}_\d{6}_\d{3}$')][string]$Release
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$components = [ordered]@{
    EventPump = @{ Executable = 'EventPump.Service'; Project = 'source/EventPump.Service/EventPump.Service.csproj'; ReleaseFolder = 'EventPump' }
}

function Assert-Published($Path, $Definition) {
    foreach ($file in @("$($Definition.Executable).exe", 'Microsoft.Extensions.Hosting.WindowsServices.dll')) {
        if (-not (Test-Path -LiteralPath (Join-Path $Path $file) -PathType Leaf)) {
            throw "Missing $file in $Path. Publish a complete release first."
        }
    }
}

function Publish-Release($Name, $Definition, $Root) {
    [void](New-Item -ItemType Directory -Path $Root -Force)
    $rootPath = (Resolve-Path -LiteralPath $Root).ProviderPath
    $staging = Join-Path $rootPath ('.publishing-' + [guid]::NewGuid().ToString('N'))
    try {
        $project = Join-Path $repo $Definition.Project
        & dotnet publish $project --configuration Release --runtime win-x64 --self-contained false --output $staging
        if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed with exit code $LASTEXITCODE." }
        Assert-Published $staging $Definition
        $destination = Join-Path $rootPath (Get-Date -Format 'yyyy-MM-dd_HHmmss_fff')
        [IO.Directory]::Move($staging, $destination)
        Write-Host "Published $Name to $destination"
    }
    finally {
        if (Test-Path -LiteralPath $staging) { Remove-Item -LiteralPath $staging -Recurse -Force }
    }
}

function Invoke-ServiceMethod($Service, $Method, $Arguments) {
    $result = if ($null -eq $Service) {
        Invoke-CimMethod -ClassName Win32_Service -MethodName $Method -Arguments $Arguments
    }
    else {
        Invoke-CimMethod -InputObject $Service -MethodName $Method -Arguments $Arguments
    }
    if ($result.ReturnValue -ne 0) { throw "SCM $Method failed with code $($result.ReturnValue)." }
}

function Stop-ReleaseService($Name) {
    $controller = Get-Service -Name $Name
    if ($controller.Status -ne 'Stopped') {
        Stop-Service -InputObject $controller
        $controller.WaitForStatus('Stopped', [TimeSpan]::FromSeconds(30))
    }
}

function Grant-Access($Path, $Sid, $Rights) {
    & icacls.exe $Path /grant "*${Sid}:(OI)(CI)($Rights)" | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "Could not grant service access to $Path." }
}

function Deploy-Release($Name, $Definition, $Root) {
    $filter = "Name = '$Name'"
    $service = Get-CimInstance -ClassName Win32_Service -Filter $filter
    $wasRunning = $null -ne $service -and $service.State -eq 'Running'
    if ($null -ne $service -and $service.State -notin @('Running', 'Stopped')) {
        throw "Wait for $Name to reach Running or Stopped before deploying."
    }

    $rootPath = (Resolve-Path -LiteralPath $Root).ProviderPath
    $servicesRoot = Join-Path $rootPath 'Services'
    [void](New-Item -ItemType Directory -Path $servicesRoot -Force)
    $candidates = @(Get-ChildItem -LiteralPath @($rootPath, $servicesRoot) -Directory |
        Where-Object { $_.Name -match '^\d{4}-\d{2}-\d{2}_\d{6}_\d{3}$' -and
            (-not $Release -or $_.Name -eq $Release) } |
        Sort-Object Name -Descending)
    if ($candidates.Count -eq 0) { throw "No matching timestamped release found under $rootPath." }
    $selected = $candidates[0]
    if ($candidates.Count -gt 1 -and $selected.Name -eq $candidates[1].Name) {
        throw "Two copies of $($selected.Name) exist. Resolve the duplicate first."
    }

    Assert-Published $selected.FullName $Definition
    $destination = Join-Path $servicesRoot $selected.Name
    $sourceExe = Join-Path $selected.FullName "$($Definition.Executable).exe"
    $data = Join-Path $servicesRoot 'ServiceData'
    $state = Join-Path $data 'State'
    [void](New-Item -ItemType Directory -Path $state -Force)

    $originalPath = if ($null -ne $service) { $service.PathName }
    $account = if ($null -ne $service) { $service.StartName } else { 'NT AUTHORITY\LocalService' }
    $sid = switch -Regex ($account) {
        '^(LocalSystem|NT AUTHORITY\\SYSTEM)$' { 'S-1-5-18'; break }
        '^(NT AUTHORITY\\)?Local ?Service$' { 'S-1-5-19'; break }
        '^(NT AUTHORITY\\)?Network ?Service$' { 'S-1-5-20'; break }
        default {
            $resolved = $account -replace '^\.\\', "$env:COMPUTERNAME\"
            [Security.Principal.NTAccount]::new($resolved).Translate([Security.Principal.SecurityIdentifier]).Value
        }
    }

    $arguments = ''
    if ($originalPath -match '^\s*(?:"[^"]+"|.*?\.exe)(?<Arguments>\s.*)?$') {
        $arguments = [string]$Matches['Arguments']
    }
    if ($arguments -notmatch '(?i)(?:^|\s)--ServiceData(?:\s|=)') {
        $arguments += ' --ServiceData "{0}"' -f $data
    }
    $binaryPath = '"{0}"{1}' -f (Join-Path $destination "$($Definition.Executable).exe"), $arguments

    $moved = $false
    $mustRestore = $false
    $created = $false
    try {
        if ($wasRunning) {
            $mustRestore = $true
            Stop-ReleaseService $Name
        }
        if ($selected.FullName -ne $destination) {
            [IO.Directory]::Move($selected.FullName, $destination)
            $moved = $true
        }
        Grant-Access $destination $sid 'RX'
        Grant-Access $data $sid 'RX'
        Grant-Access $state $sid 'M'

        if ($null -eq $service) {
            Invoke-ServiceMethod $null 'Create' @{
                Name = $Name; DisplayName = $Name; PathName = $binaryPath
                ServiceType = [byte]16; ErrorControl = [byte]1; StartMode = 'Manual'
                DesktopInteract = $false; StartName = $account
            }
            $created = $true
            $service = Get-CimInstance -ClassName Win32_Service -Filter $filter
        }
        else {
            $mustRestore = $true
            Invoke-ServiceMethod $service 'Change' @{ PathName = $binaryPath }
        }

        Start-Service -Name $Name
        $controller = Get-Service -Name $Name
        $controller.WaitForStatus('Running', [TimeSpan]::FromSeconds(30))
        $started = Get-CimInstance -ClassName Win32_Service -Filter $filter
        Start-Sleep -Seconds 5
        $running = Get-CimInstance -ClassName Win32_Service -Filter $filter
        if ($running.State -ne 'Running' -or $running.ProcessId -ne $started.ProcessId) {
            throw "$Name did not stay running. Check Windows Event Viewer."
        }
        if ($created) {
            & sc.exe failure $Name reset= 86400 actions= restart/5000/restart/15000/restart/60000 | Out-Null
            if ($LASTEXITCODE -ne 0) { throw "Could not configure service recovery for $Name." }
            Invoke-ServiceMethod $service 'Change' @{ StartMode = 'Automatic' }
        }
        Write-Host "$Name is running from $destination"
    }
    catch {
        $failure = $_
        try {
            if ($created -or $mustRestore) { Stop-ReleaseService $Name }
            if ($created) { Invoke-ServiceMethod $service 'Delete' @{} }
            if ($moved -and $originalPath -and
                $originalPath.IndexOf($sourceExe, [StringComparison]::OrdinalIgnoreCase) -ge 0) {
                [IO.Directory]::Move($destination, $selected.FullName)
            }
            if ($mustRestore) {
                Invoke-ServiceMethod $service 'Change' @{ PathName = $originalPath }
                if ($wasRunning) { Start-Service -Name $Name }
            }
        }
        catch { Write-Warning "Could not restore $Name after deployment failed. $($_.Exception.Message)" }
        throw $failure
    }
}

if ($Action -eq 'Deploy') {
    $principal = [Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent())
    if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
        throw 'Run Deploy in elevated Windows PowerShell on the service host.'
    }
}
elseif ($Release) {
    throw '-Release is only used with Deploy.'
}

foreach ($name in $components.Keys) {
    $definition = $components[$name]
    $root = Join-Path $ReleaseRoot $definition.ReleaseFolder
    if ($Action -eq 'Publish') {
        Publish-Release $name $definition $root
        continue
    }

    $mutex = [Threading.Mutex]::new($false, "Global\TimestampedRelease-$name")
    $locked = $false
    try {
        try { $locked = $mutex.WaitOne(0) }
        catch [Threading.AbandonedMutexException] { $locked = $true }
        if (-not $locked) { throw "Another deployment of $name is in progress." }
        Deploy-Release $name $definition $root
    }
    finally {
        if ($locked) { $mutex.ReleaseMutex() }
        $mutex.Dispose()
    }
}
