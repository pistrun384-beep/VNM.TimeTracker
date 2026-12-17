$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true') { throw 'CI only' }
$bin = Get-ChildItem "$env:ProgramFiles\PostgreSQL\*\bin\initdb.exe" |
    Sort-Object FullName -Descending | Select-Object -First 1 -ExpandProperty DirectoryName
if (!$bin) { throw 'PostgreSQL binaries missing' }
$env:Path = "$bin;$env:Path"
$cluster = Join-Path $env:RUNNER_TEMP ([guid]::NewGuid().ToString())
function Invoke-Checked([string]$program, [string[]]$parameters) {
    & $program @parameters
    if ($LASTEXITCODE) { throw "$program failed" }
}
Invoke-Checked initdb @('-D',$cluster,'-U','postgres','-A','trust','-E','UTF8','--locale=C')
Invoke-Checked pg_ctl @('-D',$cluster,'-l',"$cluster/server.log",'-o','-h 127.0.0.1 -p 55432','-w','start')
try {
    Invoke-Checked createdb @('-h','127.0.0.1','-p','55432','-U','postgres','vnm_ci')
    Invoke-Checked psql @('-h','127.0.0.1','-p','55432','-U','postgres','-d','vnm_ci','-c','SHOW server_version')
    $project = 'tests/VNM.TimeTracker.DatabaseSmoke'
    Invoke-Checked dotnet @('build',$project,'-c','Release')
    foreach ($phase in 'write','read','offline') {
        Invoke-Checked dotnet @('run','--no-build','--project',$project,'-c','Release','--',$phase)
    }
} finally {
    Invoke-Checked pg_ctl @('-D',$cluster,'-w','stop')
}
