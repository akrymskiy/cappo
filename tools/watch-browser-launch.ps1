#Requires -RunAsAdministrator
<#
.SYNOPSIS
    Records which process opens the browser when Windows finds a captive portal.

.DESCRIPTION
    Run it in an elevated PowerShell BEFORE joining a network with a sign-in page, then join it. Every process that
    starts is written to the log with its parent, the parent's command line and, for svchost, the services it hosts.
    Browser starts (and anything mentioning msftconnecttest) are marked with *** and get their whole chain of ancestors.
    When it ends (after -Minutes, or Ctrl+C), Windows' NCSI events from the same time are added.

    Needs admin for Win32_ProcessStartTrace, which sees every start, even processes that last a fraction of a second
    (the browser launcher that hands a URL to an Edge already running in the background).

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File .\watch-browser-launch.ps1 -Minutes 10
#>
param(
    [int]$Minutes = 10,
    [string]$OutFile = (Join-Path ([Environment]::GetFolderPath('MyDocuments')) ("browser-launch-{0:yyyyMMdd-HHmmss}.log" -f (Get-Date)))
)

$ErrorActionPreference = 'Continue'
$browsers = 'msedge.exe', 'chrome.exe', 'firefox.exe', 'brave.exe', 'opera.exe', 'vivaldi.exe', 'iexplore.exe'
$started = Get-Date

function Write-Line([string]$text) {
    $line = '{0:HH:mm:ss.fff} {1}' -f (Get-Date), $text
    Add-Content -Path $OutFile -Value $line -Encoding UTF8
    Write-Host $line
}

function Get-ProcessInfo([uint32]$id) {
    $p = Get-CimInstance Win32_Process -Filter "ProcessId=$id" -ErrorAction SilentlyContinue
    if (-not $p) { return $null }
    $services = ''
    if ($p.Name -eq 'svchost.exe') {
        $names = (Get-CimInstance Win32_Service -Filter "ProcessId=$id" -ErrorAction SilentlyContinue | ForEach-Object Name) -join ','
        if ($names) { $services = " [services: $names]" }
    }
    [pscustomobject]@{ Id = $id; Name = $p.Name; Parent = $p.ParentProcessId; CommandLine = $p.CommandLine; Services = $services }
}

function Describe($info) {
    if (-not $info) { return '(gone)' }
    "$($info.Name) pid $($info.Id)$($info.Services): $($info.CommandLine)"
}

Write-Line "Watching process starts for $Minutes minutes. Log: $OutFile"
$os = Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion'
Write-Line "Windows $($os.DisplayVersion), build $($os.CurrentBuild).$($os.UBR)"
$http = (Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\Shell\Associations\UrlAssociations\http\UserChoice' -ErrorAction SilentlyContinue).ProgId
Write-Line "Default browser for http (this account's): $http"
$edge = @(Get-Process msedge -ErrorAction SilentlyContinue).Count
Write-Line "Edge processes already running: $edge"

Register-CimIndicationEvent -ClassName Win32_ProcessStartTrace -SourceIdentifier CapPoBrowserWatch | Out-Null
try {
    $until = $started.AddMinutes($Minutes)
    while ((Get-Date) -lt $until) {
        $evt = Wait-Event -SourceIdentifier CapPoBrowserWatch -Timeout 1
        if (-not $evt) { continue }
        Remove-Event -EventIdentifier $evt.EventIdentifier
        $e = $evt.SourceEventArgs.NewEvent
        $id = [uint32]$e.ProcessID
        $parentId = [uint32]$e.ParentProcessID
        $self = Get-ProcessInfo $id
        $parent = Get-ProcessInfo $parentId
        $commandLine = if ($self) { $self.CommandLine } else { '' }
        $interesting = ($browsers -contains $e.ProcessName.ToLower()) -or ($commandLine -match 'msftconnecttest')
        # Edge starts dozens of helper processes (renderers, GPU) per tab: only its main ones say anything.
        if ($e.ProcessName -eq 'msedge.exe' -and $commandLine -match '--type=') { continue }
        $mark = if ($interesting) { '*** ' } else { '' }
        Write-Line ("{0}START {1} pid {2}: {3}" -f $mark, $e.ProcessName, $id, $commandLine)
        Write-Line ("      parent pid {0}: {1}" -f $parentId, (Describe $parent))
        if ($interesting -and $parent) {
            $up = $parent.Parent
            for ($i = 0; $i -lt 6 -and $up; $i++) {
                $ancestor = Get-ProcessInfo $up
                Write-Line ("      ancestor: {0}" -f (Describe $ancestor))
                if (-not $ancestor) { break }
                $up = $ancestor.Parent
            }
        }
    }
}
finally {
    Unregister-Event -SourceIdentifier CapPoBrowserWatch -ErrorAction SilentlyContinue
    Write-Line 'NCSI events while watching:'
    Get-WinEvent -LogName 'Microsoft-Windows-NCSI/Operational' -MaxEvents 200 -ErrorAction SilentlyContinue |
        Where-Object TimeCreated -ge $started | Sort-Object TimeCreated | ForEach-Object {
            Write-Line ("      {0:HH:mm:ss.fff} {1} {2}" -f $_.TimeCreated, $_.Id, ($_.Message -replace '\s+', ' '))
        }
    Write-Line "Done. Log: $OutFile"
}
