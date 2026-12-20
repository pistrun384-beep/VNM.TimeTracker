[CmdletBinding(DefaultParameterSetName='Status')]
param(
    [Parameter(ParameterSetName='Status')][switch]$Status,
    [Parameter(ParameterSetName='Verify',Mandatory)][string]$VerifyBackup,
    [Parameter(ParameterSetName='Backup',Mandatory)][switch]$Backup,
    [Parameter(ParameterSetName='Clear',Mandatory)][switch]$ClearTestData,
    [Parameter(ParameterSetName='Clear',Mandatory)][ValidatePattern('(?-i)^TEST-[A-Za-z0-9_-]+\z')][string]$Number,
    [ValidateRange(1,65535)][int]$Port=5432,
    [string]$Bin="$env:ProgramFiles\PostgreSQL\19\bin"
)
$ErrorActionPreference='Stop'
$server=@('-h','127.0.0.1','-p',"$Port",'-U','postgres')
function Invoke-VnmSql([string]$sql) {
    $sql | & "$Bin\psql.exe" @server -X -v ON_ERROR_STOP=1 -At -d vnm_timetracker
    if ($LASTEXITCODE) { throw 'PostgreSQL command failed' }
}
function Test-VnmBackup([string]$Path) {
    $expected=(Get-Content -LiteralPath "$Path.sha256" -Raw).Trim()
    if ($expected -notmatch '^[0-9a-f]{64}$' -or
        (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash -ne $expected) {
        throw 'Backup checksum mismatch'
    }
    & "$Bin\pg_restore.exe" --exit-on-error -f NUL $Path
    if ($LASTEXITCODE) { throw 'Unreadable backup' }
    Write-Host "SHA256: $expected"
}
if ($PSCmdlet.ParameterSetName -eq 'Verify') {
    Test-VnmBackup (Resolve-Path -LiteralPath $VerifyBackup).Path
    return
}
function Save-VnmBackup {
    $folder=Join-Path $env:LOCALAPPDATA 'VNM.Backups'
    New-Item -ItemType Directory -Force -Path $folder | Out-Null
    $file=Join-Path $folder ("vnm-"+[guid]::NewGuid().ToString('N')+".dump")
    $temp="$file.partial"
    try {
        & "$Bin\pg_dump.exe" @server -Fc -f $temp vnm_timetracker
        if ($LASTEXITCODE) { throw 'Backup failed' }
        $hash=(Get-FileHash -LiteralPath $temp -Algorithm SHA256).Hash
        Set-Content -LiteralPath "$temp.sha256" -Value $hash -Encoding ascii
        Test-VnmBackup $temp
        [IO.File]::Move("$temp.sha256","$file.sha256")
        [IO.File]::Move($temp,$file)
        Write-Host "Backup: $file"
    } finally {
        Remove-Item -LiteralPath $temp,"$temp.sha256" -Force -ErrorAction SilentlyContinue
        if (!(Test-Path -LiteralPath $file)) {
            Remove-Item -LiteralPath "$file.sha256" -Force -ErrorAction SilentlyContinue
        }
    }
}
if ($Backup) { Save-VnmBackup; return }
if (!$ClearTestData) {
    Invoke-VnmSql 'SELECT current_database(), current_setting(''server_version''), inet_server_port();
    SELECT ''Orders'', count(*) FROM public."Order";
    SELECT ''Works'', count(*) FROM public."Work";'
    return
}
# Reuse one snapshot expression for preview and the locked recheck.
$snapshot=@'
SELECT encode(sha256(convert_to(jsonb_build_array(to_jsonb(o),
    (SELECT jsonb_agg(to_jsonb(w) ORDER BY w."Id")
     FROM public."Work" w WHERE w."OrderNumber"=o."Number"))::text,'UTF8')),'hex') AS fingerprint,
    o."Number", o."Name",
    (SELECT count(*) FROM public."Work" WHERE "OrderNumber"=o."Number") AS works,
    (SELECT coalesce(sum("Hours"),0) FROM public."Work" WHERE "OrderNumber"=o."Number") AS hours
FROM public."Order" o WHERE o."Number"='{0}'
'@
$query=$snapshot -f $Number
$row=Invoke-VnmSql "$query;"
if (!$row -or $row -is [array] -or $row -cnotmatch '^([a-f0-9]{64})\|(.+)$') {
    throw 'Missing or invalid test order preview'
}
$expected=$Matches[1]
Write-Host "Order | Name | Works | Hours (all states): $($Matches[2])"
if ((Read-Host "Delete order AND all its works? Type DELETE $Number") -cne "DELETE $Number") {
    Write-Host 'Cancelled'
    return
}

# psql waits for each child while keeping its transaction and row locks.
# Require a successful shell status explicitly, including on older psql clients.
$folder=Join-Path $env:LOCALAPPDATA 'VNM.Backups'
New-Item -ItemType Directory -Force -Path $folder | Out-Null
$file=Join-Path $folder ("vnm-"+[guid]::NewGuid().ToString('N')+".dump")
$delete=@'
BEGIN ISOLATION LEVEL READ COMMITTED;
SET LOCAL lock_timeout='10s';
SELECT 1 FROM public."Order" WHERE "Number"='{0}' FOR UPDATE;
SELECT 1 FROM public."Work" WHERE "OrderNumber"='{0}' ORDER BY "Id" FOR UPDATE;
DO $guard$
BEGIN
    IF (SELECT fingerprint FROM ({1}) snapshot) IS DISTINCT FROM '{2}' THEN
        RAISE EXCEPTION 'Data changed. Preview the order again.';
    END IF;
END $guard$;
\! @"%VNM_CLEAN_BIN%\pg_dump.exe" -h 127.0.0.1 -p {3} -U postgres -Fc -f "%VNM_CLEAN_FILE%" vnm_timetracker
SELECT (:'SHELL_EXIT_CODE'::integer = 0) AS command_ok \gset
\if :command_ok
\else
DO $fail$ BEGIN RAISE EXCEPTION 'pg_dump failed. No data deleted.'; END $fail$;
\endif
\! @"%VNM_CLEAN_BIN%\pg_restore.exe" -f NUL "%VNM_CLEAN_FILE%"
SELECT (:'SHELL_EXIT_CODE'::integer = 0) AS command_ok \gset
\if :command_ok
\else
DO $fail$ BEGIN RAISE EXCEPTION 'pg_restore failed. No data deleted.'; END $fail$;
\endif
DO $remove$
BEGIN
    DELETE FROM public."Work" WHERE "OrderNumber"='{0}';
    DELETE FROM public."Order" WHERE "Number"='{0}';
    IF NOT FOUND THEN RAISE EXCEPTION 'Order not deleted'; END IF;
END $remove$;
COMMIT;
SELECT 'cleanup-committed';
'@
$oldBin=$env:VNM_CLEAN_BIN
$oldFile=$env:VNM_CLEAN_FILE
try {
    $env:VNM_CLEAN_BIN=(Resolve-Path -LiteralPath $Bin).Path
    $env:VNM_CLEAN_FILE=$file
    $result=Invoke-VnmSql ($delete -f $Number,$query,$expected,$Port)
    if (@($result)[-1] -ne 'cleanup-committed') { throw 'Cleanup not confirmed' }
    Write-Host "Deleted $Number. Backup: $file"
} finally {
    $env:VNM_CLEAN_BIN=$oldBin
    $env:VNM_CLEAN_FILE=$oldFile
}
