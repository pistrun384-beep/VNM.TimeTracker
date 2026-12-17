[CmdletBinding(DefaultParameterSetName='Status')]
param(
    [Parameter(ParameterSetName='Status')][switch]$Status,
    [Parameter(ParameterSetName='Backup',Mandatory)][switch]$Backup,
    [Parameter(ParameterSetName='Clear',Mandatory)][switch]$ClearTestData,
    [Parameter(ParameterSetName='Clear',Mandatory)][ValidatePattern('(?-i)^TEST-[A-Za-z0-9_-]+$')][string]$Number,
    [ValidateRange(1,65535)][int]$Port=5432,
    [string]$Bin="$env:ProgramFiles\PostgreSQL\19\bin"
)
$ErrorActionPreference='Stop'
$server=@('-h','127.0.0.1','-p',"$Port",'-U','postgres')
function Invoke-VnmSql([string]$sql) {
    $sql | & "$Bin\psql.exe" @server -X -v ON_ERROR_STOP=1 -At -d vnm_timetracker
    if ($LASTEXITCODE) { throw 'PostgreSQL command failed' }
}
function Save-VnmBackup {
    $folder=Join-Path $env:LOCALAPPDATA 'VNM.Backups'
    New-Item -ItemType Directory -Force -Path $folder | Out-Null
    $file=Join-Path $folder ("vnm-"+[guid]::NewGuid().ToString('N')+".dump")
    & "$Bin\pg_dump.exe" @server -Fc -f $file vnm_timetracker
    if ($LASTEXITCODE) { throw 'Backup failed' }
    & "$Bin\pg_restore.exe" -l $file | Out-Null
    if ($LASTEXITCODE) { throw 'Invalid backup' }
    Write-Host "Backup: $file"
}
if ($Backup) { Save-VnmBackup; return }
if (!$ClearTestData) {
    Invoke-VnmSql 'SELECT current_database(), current_setting(''server_version''), inet_server_port();
    SELECT ''Orders'', count(*) FROM public."Order";
    SELECT ''Works'', count(*) FROM public."Work";'
    return
}
# Strict ASCII allowlist above. Never accept patterns or arbitrary SQL.
$preview=@'
SELECT o."Number", o."Name", count(w."Id"), coalesce(sum(w."Hours"),0)
FROM public."Order" o LEFT JOIN public."Work" w ON w."OrderNumber"=o."Number"
WHERE o."Number"='{0}' GROUP BY o."Number", o."Name";
'@
$row=Invoke-VnmSql ($preview -f $Number)
if (!$row) { throw 'No matching test order' }
Write-Host "Order | Name | Works | Hours (all states): $row"
if ((Read-Host "Delete order AND all its works? Type DELETE $Number") -cne "DELETE $Number") {
    Write-Host 'Cancelled'
    return
}
Save-VnmBackup
$delete=@'
BEGIN;
DELETE FROM public."Work" WHERE "OrderNumber"='{0}';
DELETE FROM public."Order" WHERE "Number"='{0}' RETURNING "Number";
COMMIT;
'@
Invoke-VnmSql ($delete -f $Number)
