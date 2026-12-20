# Windows PowerShell 5.1 or PowerShell 7. Run as a normal Windows user.
[CmdletBinding()]
param([string]$Bin)

$ErrorActionPreference = 'Stop'
if (!$Bin) {
    foreach ($major in @(19,17,18)) {
        $candidate = Join-Path $env:ProgramFiles "PostgreSQL\$major\bin"
        if (Test-Path -LiteralPath "$candidate\initdb.exe") { $Bin = $candidate; break }
    }
}
if (!$Bin) { throw 'PostgreSQL tools missing. Use -Bin with your PostgreSQL bin folder.' }
$Bin = (Resolve-Path -LiteralPath $Bin).Path
foreach ($tool in 'initdb','pg_ctl','createdb','psql') {
    if (!(Test-Path -LiteralPath "$Bin\$tool.exe" -PathType Leaf)) { throw "Missing $tool.exe in $Bin" }
}

function Invoke-VnmCheck([string]$Program, [string[]]$Arguments) {
    & $Program @Arguments
    if ($LASTEXITCODE -ne 0) { throw "$Program failed ($LASTEXITCODE)" }
}

$previous = @{}
foreach ($item in (Get-ChildItem Env:)) {
    if ($item.Name -like 'PG*' -or $item.Name -eq 'VNM_CONNECTION') {
        $previous[$item.Name] = $item.Value
    }
}
$work = Join-Path ([IO.Path]::GetTempPath()) ('vnm-check-' + [guid]::NewGuid().ToString('N'))
$data = Join-Path $work 'data'
$log = Join-Path $work 'postgres.log'
$key = Join-Path $work 'init.txt'
$created = $false
$passed = $false
Push-Location (Split-Path -Parent $PSScriptRoot)
try {
    foreach ($name in $previous.Keys) { [Environment]::SetEnvironmentVariable($name, $null, 'Process') }
    Invoke-VnmCheck dotnet @('build','tools/Setup','-c','Release')
    $setup = 'tools/Setup/bin/Release/net10.0/Setup.dll'
    New-Item -ItemType Directory -Path $work | Out-Null
    $created = $true
    $password = [guid]::NewGuid().ToString('N') + [guid]::NewGuid().ToString('N')
    try {
        [IO.File]::WriteAllText($key, $password + [Environment]::NewLine, [Text.Encoding]::ASCII)
        Invoke-VnmCheck "$Bin\initdb.exe" @('-D',$data,'-U','postgres','--no-locale','-E','UTF8','--auth=scram-sha-256',"--pwfile=$key")
    } finally { Remove-Item -LiteralPath $key -Force -ErrorAction SilentlyContinue }

    $listener = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0)
    try { $listener.Start(); $port = $listener.LocalEndpoint.Port } finally { $listener.Stop() }
    $startArgs = @('-D',$data,'-l',$log,'-o',"-h 127.0.0.1 -p $port",'-w','start')
    $stopArgs = @('-D',$data,'-m','fast','-w','stop')
    $server = @('-h','127.0.0.1','-p',"$port",'-U','postgres','-w')
    $env:PGPASSWORD = $password
    $env:VNM_CONNECTION = "Host=127.0.0.1;Port=$port;Database=vnm_ci;Username=postgres;Password=$password;Timeout=5"
    Invoke-VnmCheck "$Bin\pg_ctl.exe" $startArgs
    Invoke-VnmCheck "$Bin\createdb.exe" ($server + 'vnm_ci')
    Invoke-VnmCheck "$Bin\psql.exe" ($server + @('-X','-d','vnm_ci','-c','SHOW server_version'))
    Invoke-VnmCheck dotnet @($setup,'--test')
    Invoke-VnmCheck "$Bin\pg_ctl.exe" $stopArgs
    Invoke-VnmCheck "$Bin\pg_ctl.exe" $startArgs
    Invoke-VnmCheck dotnet @($setup,'--verify')
    $passed = $true
} finally {
    try {
        if ($created -and (Test-Path -LiteralPath "$data\postmaster.pid")) {
            Invoke-VnmCheck "$Bin\pg_ctl.exe" $stopArgs
        }
        if ($created -and $passed -and !(Test-Path -LiteralPath "$data\postmaster.pid")) {
            Remove-Item -LiteralPath $work -Recurse -Force
        }
    } finally {
        if ($created -and (Test-Path -LiteralPath $work)) { Write-Warning "Temporary files retained: $work" }
        foreach ($name in @('PGPASSWORD','VNM_CONNECTION')) { [Environment]::SetEnvironmentVariable($name, $null, 'Process') }
        foreach ($name in $previous.Keys) { [Environment]::SetEnvironmentVariable($name, $previous[$name], 'Process') }
        Pop-Location
    }
}
Write-Host 'OK: PostgreSQL write, server restart, read and totals 88 / 90.5 h'
