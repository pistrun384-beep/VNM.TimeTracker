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
# Require the generated application password even on this disposable cluster.
$hba = Join-Path $cluster 'pg_hba.conf'
$rules = Get-Content $hba
@('host all vnm_user 127.0.0.1/32 scram-sha-256') + $rules | Set-Content $hba -Encoding ascii
Invoke-Checked pg_ctl @('-D',$cluster,'-l',"$cluster/server.log",'-o','-h 127.0.0.1 -p 55432','-w','start')
try {
    Invoke-Checked createdb @('-h','127.0.0.1','-p','55432','-U','postgres','vnm_ci')
    Invoke-Checked psql @('-h','127.0.0.1','-p','55432','-U','postgres','-d','vnm_ci','-c','SHOW server_version')
    $originalProfile = $env:LOCALAPPDATA
    try {
        $env:LOCALAPPDATA = Join-Path $env:RUNNER_TEMP ([guid]::NewGuid().ToString())
        $key = Join-Path $env:LOCALAPPDATA 'VNM.TimeTracker/local-55432.xml'
        $db = @('-X','-h','127.0.0.1','-p','55432','-U','postgres','-d','vnm_timetracker','-v','ON_ERROR_STOP=1','-Atc')
        foreach ($attempt in 1,2) {
            # Empty input is only for the temporary cluster's trusted postgres role.
            '' | pwsh -NoProfile -File ./setup.ps1 -Port 55432
            if ($LASTEXITCODE) { throw "Setup failed on attempt $attempt" }
            $hash = (Get-FileHash $key).Hash
            $count = Invoke-Checked psql ($db + 'SELECT count(*) FROM "__EFMigrationsHistory"')
            if ([int]$count -lt 1) { throw 'No migrations applied' }
            if ($attempt -eq 1) {
                $firstHash = $hash
                $firstCount = $count
                Invoke-Checked psql ($db + 'CREATE TABLE setup_probe AS SELECT 42 AS marker')
            } else {
                $marker = Invoke-Checked psql ($db + 'SELECT marker FROM setup_probe')
                if ($marker -ne '42' -or $hash -ne $firstHash -or $count -ne $firstCount) {
                    throw 'Repeated setup changed existing data, credentials or migrations'
                }
            }
        }
        ./database.ps1 -Status -Port 55432 -Bin $bin
        ./database.ps1 -Backup -Port 55432 -Bin $bin
        Invoke-Checked psql ($db + 'INSERT INTO "Order" ("Number","Designation","Name","IsCompleted") VALUES (''TEST-ci'',''CI'',''Sample'',false)')
        foreach ($answer in 'cancel','DELETE TEST-ci') {
            $answer | pwsh -NoProfile -File ./database.ps1 -ClearTestData -Number TEST-ci -Port 55432 -Bin $bin
            if ($LASTEXITCODE) { throw 'Cleanup failed' }
            $left = Invoke-Checked psql ($db + 'SELECT count(*) FROM "Order"')
            if ([int]$left -ne [int]($answer -eq 'cancel')) { throw 'Unexpected cleanup result' }
        }
        Write-Host 'OK: setup.ps1 first install and repeat with persisted key and data'
    } finally { $env:LOCALAPPDATA = $originalProfile }
    $project = 'tests/VNM.TimeTracker.DatabaseSmoke'
    Invoke-Checked dotnet @('build',$project,'-c','Release')
    foreach ($phase in 'write','read','offline') {
        Invoke-Checked dotnet @('run','--no-build','--project',$project,'-c','Release','--',$phase)
    }
} finally {
    Invoke-Checked pg_ctl @('-D',$cluster,'-w','stop')
}
