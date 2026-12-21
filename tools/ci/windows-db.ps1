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
# Print per-operation allocation measurements for the two in-memory paths.
Invoke-Checked dotnet @('test','tests/VNM.TimeTracker.PostgresTests','-c','Release',
    '--filter','FullyQualifiedName~BackendAllocationTests','--logger','console;verbosity=detailed')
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
        $missing = pwsh -NoProfile -File ./setup.ps1 -Port 55432 -Run 2>&1 | Out-String
        if (!$LASTEXITCODE -or $missing -notmatch 'KEY_MISSING' -or (Test-Path $key)) {
            throw 'Missing key diagnostic failed'
        }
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
        $badKey = Join-Path $env:LOCALAPPDATA 'VNM.TimeTracker/local-55433.xml'
        Set-Content -LiteralPath $badKey -Value 'invalid'
        $invalid = pwsh -NoProfile -File ./setup.ps1 -Port 55433 -Run 2>&1 | Out-String
        if (!$LASTEXITCODE -or $invalid -notmatch 'KEY_INVALID') { throw 'Invalid key diagnostic failed' }
        Write-Host 'OK: missing and corrupt key diagnostics'
        # Only the disposable cluster above is used. A newer schema must stop local setup.
        $future = '99991231000000_Future'
        Invoke-Checked psql ($db + ('INSERT INTO "__EFMigrationsHistory" VALUES (''{0}'',''10.0.0'')' -f $future))
        try {
            '' | pwsh -NoProfile -File ./setup.ps1 -Port 55432
            if ($LASTEXITCODE -eq 0) { throw 'Local setup accepted a newer migration history' }
            $marker = Invoke-Checked psql ($db + 'SELECT marker FROM setup_probe')
            if ($marker -ne '42') { throw 'Incompatible setup changed data' }
        } finally {
            Invoke-Checked psql ($db + ('DELETE FROM "__EFMigrationsHistory" WHERE "MigrationId"=''{0}''' -f $future))
        }
        ./database.ps1 -Status -Port 55432 -Bin $bin
        ./database.ps1 -Backup -Port 55432 -Bin $bin
        $saved=@(Get-ChildItem "$env:LOCALAPPDATA/VNM.Backups/*.dump")
        if ($saved.Count -ne 1) { throw 'Expected a single manual backup' }
        $path=$saved[0].FullName
        ./database.ps1 -VerifyBackup $path -Bin $bin
        $bad=Join-Path $cluster 'broken.dump'
        # Damage only the tail of a copy. The directory must remain readable.
        Copy-Item -LiteralPath $path -Destination $bad
        $stream = [IO.File]::OpenWrite($bad)
        try { $stream.SetLength($stream.Length - 8) } finally { $stream.Dispose() }
        Invoke-Checked pg_restore @('-l',$bad) | Out-Null
        Set-Content -LiteralPath "$bad.sha256" -Value (Get-FileHash $bad).Hash -Encoding ascii
        try {
            ./database.ps1 -VerifyBackup $bad -Bin $bin
            throw 'Truncated data accepted despite a readable directory'
        } catch { if ($_.Exception.Message -ne 'Unreadable backup') { throw } }

        $server = @('-h','127.0.0.1','-p','55432','-U','postgres')
        Invoke-Checked createdb ($server + 'manual_restore')
        Invoke-Checked pg_restore ($server + @('-e','-d','manual_restore',$path))
        $probe = Invoke-Checked psql ($server + @('-X','-d','manual_restore','-Atc','SELECT marker FROM setup_probe'))
        if ($probe -ne '42') { throw 'Original manual backup lost its marker' }
        Write-Host 'OK: truncated archive rejected after listing, original restored into manual_restore'

        Copy-Item -LiteralPath "$path.sha256" -Destination "$bad.sha256"
        [IO.File]::WriteAllText($bad,'corrupt')
        try {
            ./database.ps1 -VerifyBackup $bad -Bin $bin
            throw 'Checksum mismatch accepted'
        } catch { if ($_.Exception.Message -ne 'Backup checksum mismatch') { throw } }
        Set-Content -LiteralPath "$bad.sha256" -Value (Get-FileHash $bad).Hash -Encoding ascii
        try {
            ./database.ps1 -VerifyBackup $bad -Bin $bin
            throw 'Invalid archive accepted'
        } catch { if ($_.Exception.Message -ne 'Unreadable backup') { throw } }
        Invoke-Checked psql ($db + 'INSERT INTO "Order" ("Number","Designation","Name","IsCompleted") VALUES (''TEST-ci'',''CI'',''Sample'',false)')
        Invoke-Checked psql ($db + 'INSERT INTO "Work" ("Name","WorkTypeId","Hours","OrderNumber","EmployeeId","State","Started","Finished") VALUES (''Sample'',1,2,''TEST-ci'',1,2,current_date,current_date)')
        # Change only a text field between preview and confirmation.
        & {
            function Read-Host {
                Invoke-Checked psql ($db + 'UPDATE "Work" SET "Name"=''Revised'' WHERE "OrderNumber"=''TEST-ci''') | Out-Null
                return 'DELETE TEST-ci'
            }
            $failed=$false
            try { ./database.ps1 -ClearTestData -Number TEST-ci -Port 55432 -Bin $bin }
            catch { $failed=$true }
            if (!$failed) { throw 'Stale preview accepted' }
        }
        if ((Invoke-Checked psql ($db + 'SELECT "Name" FROM "Work" WHERE "OrderNumber"=''TEST-ci''')) -ne 'Revised') {
            throw 'Concurrent change lost'
        }
        # Stall only this disposable cluster's dump on an unrelated table.
        $blocker=Start-Job -ScriptBlock {
            $env:PGAPPNAME='cleanup-probe'
            psql -X -h 127.0.0.1 -p 55432 -U postgres -d vnm_timetracker -c 'BEGIN; LOCK TABLE setup_probe IN ACCESS EXCLUSIVE MODE; SELECT pg_sleep(60); ROLLBACK'
        }
        function Wait-Probe([string]$condition) {
            for ($i=0; $i -lt 100; $i++) {
                $pidText=Invoke-Checked psql ($db + "SELECT pid FROM pg_stat_activity WHERE datname='vnm_timetracker' AND $condition")
                if ($pidText) { return [int]$pidText }
                Start-Sleep -Milliseconds 100
            }
            throw "Probe did not reach $condition"
        }
        try {
            $probeId=Wait-Probe "application_name='cleanup-probe' AND wait_event='PgSleep'"
            $cleanup=Start-Job -ArgumentList $bin,$PWD.Path -ScriptBlock {
                param($tools,$root)
                Set-Location $root
                'DELETE TEST-ci' | pwsh -NoProfile -File ./database.ps1 -ClearTestData -Number TEST-ci -Port 55432 -Bin $tools 2>&1 | Out-Host
                $LASTEXITCODE
            }
            $dumpId=Wait-Probe "application_name='pg_dump' AND wait_event_type='Lock'"
            $attemptWrite='SET lock_timeout=500; INSERT INTO "Work" ("Name","WorkTypeId","Hours","OrderNumber","EmployeeId","State","Started","Finished") VALUES (''Late'',1,2,''TEST-ci'',1,2,current_date,current_date)'
            $failure=& psql @db $attemptWrite 2>&1
            if (!$LASTEXITCODE -or "$failure" -notmatch 'lock timeout') { throw "Expected blocked insert: $failure" }
            Invoke-Checked psql ($db + "SELECT pg_terminate_backend($dumpId)") | Out-Null
            if (!(Wait-Job $cleanup -Timeout 20) -or (Receive-Job $cleanup) -ne 1) { throw 'Expected backup failure' }
        } finally {
            if ($probeId) { Invoke-Checked psql ($db + "SELECT pg_terminate_backend($probeId)") | Out-Null }
            if ($cleanup) { Remove-Job $cleanup -Force }
            Remove-Job $blocker -Force
        }
        if ((Invoke-Checked psql ($db + 'SELECT "Name" FROM "Work" WHERE "OrderNumber"=''TEST-ci''')) -ne 'Revised') {
            throw 'Backup failure changed work'
        }
        $prior=@(Get-ChildItem "$env:LOCALAPPDATA/VNM.Backups/*.dump")
        foreach ($answer in 'cancel','DELETE TEST-ci') {
            $answer | pwsh -NoProfile -File ./database.ps1 -ClearTestData -Number TEST-ci -Port 55432 -Bin $bin
            if ($LASTEXITCODE) { throw 'Cleanup failed' }
            $left = Invoke-Checked psql ($db + 'SELECT count(*) FROM "Order"')
            if ([int]$left -ne [int]($answer -eq 'cancel')) { throw 'Unexpected cleanup result' }
        }
        $archive=@(Get-ChildItem "$env:LOCALAPPDATA/VNM.Backups/*.dump" | Where-Object FullName -NotIn $prior.FullName)
        if ($archive.Count -ne 1) { throw 'Expected one cleanup archive' }
        $connection=@('-h','127.0.0.1','-p','55432','-U','postgres')
        Invoke-Checked createdb ($connection + 'cleanup_restore')
        Invoke-Checked pg_restore ($connection + @('-e','-d','cleanup_restore',$archive[0].FullName))
        $restored=Invoke-Checked psql ($connection + @('-d','cleanup_restore','-Atc','SELECT w."Name" FROM "Work" w JOIN "Order" o ON o."Number"=w."OrderNumber" WHERE o."Number"=''TEST-ci'''))
        if ($restored -ne 'Revised') { throw 'Incomplete cleanup backup' }
        Write-Host 'OK: setup.ps1 first install and repeat with persisted key and data'
    } finally { $env:LOCALAPPDATA = $originalProfile }
    $project = 'tests/VNM.TimeTracker.DatabaseSmoke'
    Invoke-Checked dotnet @('build',$project,'-c','Release')
    foreach ($phase in 'write','read','offline') {
        Invoke-Checked dotnet @('run','--no-build','--project',$project,'-c','Release','--',$phase)
    }
    # Verify actual Desktop exports after restarting WPF. The checker needs no database.
    Invoke-Checked dotnet @('build','tools/Setup','-c','Release')
    $checker = 'tools/Setup/bin/Release/net10.0/Setup.dll'
    $reactor = Join-Path $env:RUNNER_TEMP 'vnm-reactor.json'
    $all = Join-Path $env:RUNNER_TEMP 'vnm-all.json'
    $bad = Join-Path $env:RUNNER_TEMP 'vnm-invalid.json'
    Invoke-Checked dotnet @($checker,'--check-report',$all)
    Invoke-Checked dotnet @($checker,'--check-report',$reactor,'--reactor')
    function Assert-RejectedReport([string]$json, [int]$expected, [switch]$General) {
        [IO.File]::WriteAllText($bad, $json)
        $options = @()
        if (!$General) { $options += '--reactor' }
        & dotnet $checker --check-report $bad @options
        if ($LASTEXITCODE -ne $expected) { throw "Expected $expected, got $LASTEXITCODE" }
    }
    $full = Get-Content -Raw -LiteralPath $all
    foreach ($change in 'orderTotal','duplicateAcrossOrders','wrongDate') {
        $wrong = $full | ConvertFrom-Json -AsHashtable -DateKind String
        $groups = @($wrong.orders | Where-Object { $_.Rows.Count -gt 0 })
        if ($groups.Count -ne 2) { throw 'Expected two populated orders' }
        $first = $groups[0].Rows[0].Work
        switch ($change) {
            orderTotal { $groups[0].TotalHours += 1 }
            duplicateAcrossOrders { $groups[1].Rows[0].Work.Id = $first.Id }
            wrongDate { $first.Finished = '2025-01-01' }
        }
        Assert-RejectedReport ($wrong | ConvertTo-Json -Depth 12) 1 -General
    }
    Assert-RejectedReport '{' 2 -General
    Write-Host 'OK: general JSON rejects order total, duplicate across orders, reversed date and malformed JSON'
    $source = Get-Content -Raw -LiteralPath $reactor
    # Keep 88 hours to prove that comparing totals alone would miss this error.
    $wrong = $source | ConvertFrom-Json -AsHashtable -DateKind String
    $rows = $wrong.orders[0].Rows
    $rows[0].Work.Hours = 21
    $rows[1].Work.Hours = 63
    Assert-RejectedReport ($wrong | ConvertTo-Json -Depth 12) 1
    foreach ($change in 'duplicate','cancelled','wrongOrder','wrongTotal','wrongDate') {
        $wrong = $source | ConvertFrom-Json -AsHashtable -DateKind String
        $rows = $wrong.orders[0].Rows
        switch ($change) {
            duplicate  { $rows[1].Work.Id = $rows[0].Work.Id }
            cancelled  { $rows[1].Work.State = 3 }
            wrongOrder { $rows[0].Work.OrderNumber = '2' }
            wrongTotal { $wrong.totalHours = 89 }
            wrongDate  { $rows[0].Work.Finished = '2025-01-01' }
        }
        Assert-RejectedReport ($wrong | ConvertTo-Json -Depth 12) 1
    }
    Assert-RejectedReport '{' 2
    Write-Host 'OK: JSON report checks, including invalid details with a correct total'
} finally {
    Invoke-Checked pg_ctl @('-D',$cluster,'-w','stop')
}
