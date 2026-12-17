param([ValidateRange(1,65535)][int]$Port=5432, [switch]$Run)
$ErrorActionPreference = 'Stop'
$folder = Join-Path $env:LOCALAPPDATA 'VNM.TimeTracker'
$file = Join-Path $folder "local-$Port.xml"
Push-Location $PSScriptRoot
try {
    if (!(Test-Path $file)) {
        if ($Run) { throw 'Run setup.ps1 first' }
        New-Item -ItemType Directory -Force -Path $folder | Out-Null
        $bytes = New-Object byte[] 32
        $rng = [Security.Cryptography.RandomNumberGenerator]::Create()
        $rng.GetBytes($bytes)
        $rng.Dispose()
        $hex = [BitConverter]::ToString($bytes).Replace('-', '')
        $secure = ConvertTo-SecureString $hex -AsPlainText -Force
        [PSCredential]::new('vnm_user', $secure) | Export-Clixml -Path $file -NoClobber
    }
    $credential = Import-Clixml $file
    $previous = $env:VNM_CONNECTION
    try {
        $env:VNM_CONNECTION = "Host=127.0.0.1;Port=$Port;Database=vnm_timetracker;Username=vnm_user;Password=$($credential.GetNetworkCredential().Password)"
        if ($Run) {
            dotnet run --project src/VNM.TimeTracker.Desktop
        } else {
            dotnet run --project tools/Setup -- --local
        }
        if ($LASTEXITCODE -ne 0) { throw 'Operation failed. Check PostgreSQL, port and credentials.' }
    } finally { $env:VNM_CONNECTION = $previous }
} finally { Pop-Location }
