[CmdletBinding()]
param([switch]$Local, [ValidateSet('17','18','19')][string]$PgMajor)

$ErrorActionPreference = 'Stop'
if (!$Local -and $env:GITHUB_ACTIONS -ne 'true') { throw 'Use -Local for a local Windows build.' }
if (!$Local) { $PgMajor = '17' }
if ($Local -and !$PgMajor) {
    $marker = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'VNM.TimeTracker\portable\data\PG_VERSION'
    if (Test-Path -LiteralPath $marker -PathType Leaf) {
        $existing = [IO.File]::ReadAllText($marker).Trim()
        if ($existing -in @('17','18','19') -and (Test-Path -LiteralPath "$env:ProgramFiles\PostgreSQL\$existing\bin\postgres.exe")) {
            $PgMajor = $existing
            Write-Host "Matching local data: PostgreSQL $PgMajor"
        } else {
            Write-Warning 'Matching PostgreSQL tools not found. The EXE will ask before opening a separate database.'
        }
    }
}
if (!$PgMajor) {
    foreach ($candidate in @(19,17,18)) {
        if (Test-Path "$env:ProgramFiles\PostgreSQL\$candidate\bin\postgres.exe") {
            $PgMajor = "$candidate"
            break
        }
    }
}
if (!$PgMajor) { throw 'PostgreSQL 19, 17 or 18 is required on the build PC.' }
$pg = Join-Path $env:ProgramFiles "PostgreSQL\$PgMajor"
if (!(Test-Path -LiteralPath "$pg\bin\postgres.exe")) { throw "Missing $pg\bin\postgres.exe" }
Push-Location (Resolve-Path "$PSScriptRoot\..\..").Path
$stage = $null
try {
$sha = (git rev-parse HEAD).Trim()
if ($LASTEXITCODE -or $sha -notmatch '^[0-9a-f]{40}$') { throw 'Cannot identify commit' }
$version = if ($Local) { '1.0.0-rc' } elseif ($env:GITHUB_REF_TYPE -eq 'tag' -and $env:GITHUB_REF_NAME -match '^v(\d+\.\d+\.\d+)
$info = "$version+$sha"
$package = "VNM.TimeTracker-win-x64-$version-$($sha.Substring(0,8))"
if ($Local) {
    $stage = Join-Path ([IO.Path]::GetTempPath()) ('vnm-publish-' + [guid]::NewGuid().ToString('N'))
    $out = Join-Path $stage 'app'
} else { $out = Join-Path $env:RUNNER_TEMP 'vnm-portable' }
New-Item -ItemType Directory -Path $out | Out-Null
dotnet publish src/VNM.TimeTracker.Desktop -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:PublishTrimmed=false `
    -o $out "-p:VnmPgMajor=$PgMajor" "-p:Version=$version" "-p:InformationalVersion=$info" `
    -p:IncludeSourceRevisionInInformationalVersion=false -p:DebugType=None -p:DebugSymbols=false
if ($LASTEXITCODE) { throw 'Publish failed' }

$exe = Join-Path $out 'VNM.TimeTracker.Desktop.exe'
if (!(Test-Path -LiteralPath $exe -PathType Leaf)) { throw "Missing $exe" }

function Assert-VnmPackageLayout([string]$Folder) {
    $rootFiles = @('VNM.TimeTracker.Desktop.exe','START.txt','VERSION.txt')
    $required = $rootFiles + @('postgres/bin/postgres.exe','postgres/bin/initdb.exe','postgres/bin/pg_ctl.exe')
    foreach ($item in $required) {
        if (!(Test-Path -LiteralPath (Join-Path $Folder $item) -PathType Leaf)) { throw "Incomplete package: $item" }
    }
    foreach ($entry in Get-ChildItem -LiteralPath $Folder -Force) {
        if ($entry.PSIsContainer -and $entry.Name -eq 'postgres') { continue }
        if (!$entry.PSIsContainer -and $entry.Name -in $rootFiles) { continue }
        throw "Unexpected file or directory in package root: $($entry.Name)"
    }
}
if ((Get-Item $exe).VersionInfo.ProductVersion -ne $info) { throw 'Incorrect EXE product version' }
# Check the actual Windows apphost, not only the managed resource.
Add-Type -AssemblyName System.Drawing
$embedded = [Drawing.Icon]::ExtractAssociatedIcon($exe)
$source = [Drawing.Icon]::new((Resolve-Path 'src/VNM.TimeTracker.Desktop/Assets/Vnm.ico').Path, $embedded.Size)
try {
    $actual = $embedded.ToBitmap()
    $expected = $source.ToBitmap()
    try {
        $different = 0
        for ($y=0; $y -lt $expected.Height; $y++) {
            for ($x=0; $x -lt $expected.Width; $x++) {
                $pixel = $expected.GetPixel($x,$y)
                if ($pixel.A -eq 255 -and $actual.GetPixel($x,$y).ToArgb() -ne $pixel.ToArgb()) { $different++ }
            }
        }
        if ($different -gt 0) { throw "Incorrect EXE icon: $different opaque pixels differ" }
        Write-Host "OK: EXE icon matches source ($($actual.Width) px)"
    } finally { $expected.Dispose(); $actual.Dispose() }
} finally { $source.Dispose(); $embedded.Dispose() }
$origin = if ($Local) { 'Local Windows build' } else {
    "Build $env:GITHUB_SERVER_URL/$env:GITHUB_REPOSITORY/actions/runs/$env:GITHUB_RUN_ID"
}
@("VNM.TimeTracker $version", "Commit $sha", $origin) | Set-Content "$out/VERSION.txt" -Encoding utf8
Copy-Item tools/ci/START.txt $out

# Stage only runtime files, never the source cluster or profile.
$runtime = Join-Path $out 'postgres'
New-Item -ItemType Directory -Path "$runtime/bin" -Force | Out-Null
foreach ($file in 'postgres.exe','initdb.exe','pg_ctl.exe','psql.exe','createdb.exe','pg_dump.exe','pg_restore.exe','*.dll') {
    Copy-Item "$pg/bin/$file" "$runtime/bin/"
}
foreach ($folder in 'lib','share') { Copy-Item "$pg/$folder" $runtime -Recurse }
Copy-Item tools/ci/POSTGRES-COPYRIGHT.txt $runtime
Get-ChildItem $pg -File | Where-Object Name -Match 'license|copyright|notice|readme' |
    Copy-Item -Destination $runtime
$pgVersion = & "$runtime/bin/postgres.exe" --version
if ($LASTEXITCODE -or $pgVersion -notmatch "PostgreSQL.* $PgMajor\.") { throw "Expected PostgreSQL $PgMajor" }
Add-Content "$out/VERSION.txt" $pgVersion -Encoding utf8
Write-Host $pgVersion
Assert-VnmPackageLayout $out

if ($Local) {
    # Never start the desktop here. The operator's local cluster must stay untouched.
    $forbidden = Get-ChildItem -LiteralPath $out -File -Recurse -Force | Where-Object {
        $_.Name -match '^(PG_VERSION|postmaster\.pid|credentials\.bin|bootstrap\.tmp|pgpass\.conf|\.pgpass|postgresql\.conf|pg_hba\.conf|\.env)$|\.(dump|backup|pfx|key|pem)$'
    }
    if ($forbidden) { throw "Unexpected private or data file: $($forbidden[0].Name)" }
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zip = Join-Path $stage 'candidate.zip'
    [IO.Compression.ZipFile]::CreateFromDirectory($out, $zip)
    $expanded = Join-Path $stage 'unpacked'
    [IO.Compression.ZipFile]::ExtractToDirectory($zip, $expanded)
    Assert-VnmPackageLayout $expanded
    & "$PSScriptRoot\..\check-local-db.ps1" -Bin "$expanded\postgres\bin"
    $dest = Join-Path (Get-Location).Path 'artifacts'
    New-Item -ItemType Directory -Path $dest -Force | Out-Null
    $name = "$package-pg$PgMajor-$(Get-Date -Format yyyyMMdd-HHmmss).zip"
    $target = Join-Path $dest $name
    [IO.File]::Copy($zip, $target, $false)
    Write-Host "OK ZIP: $target"
    Write-Host "SHA256: $((Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash)"
    return
}

# Launch outside the checkout with no inherited connection or global runtime lookup.
Remove-Item Env:VNM_CONNECTION -ErrorAction SilentlyContinue
$env:DOTNET_MULTILEVEL_LOOKUP = '0'
$process = Start-Process -FilePath $exe -WorkingDirectory $out -PassThru
try {
    $clock = [Diagnostics.Stopwatch]::StartNew()
    do {
        Start-Sleep -Milliseconds 250
        $process.Refresh()
        if ($process.HasExited) { throw "Desktop exited early ($($process.ExitCode))" }
        if ($clock.Elapsed.TotalSeconds -gt 40) { throw 'No responsive WPF window' }
    } until ($process.MainWindowHandle -ne 0 -and $process.Responding)
    Write-Host "OK: $package opened a responsive window. ProductVersion=$info"
    if ($process.MainWindowTitle -notlike 'Волгограднефтемаш*') { throw "Unexpected window: $($process.MainWindowTitle)" }
    if (!$process.CloseMainWindow() -or !$process.WaitForExit(45000) -or $process.ExitCode -ne 0) {
        throw 'Desktop did not close normally'
    }
} finally {
    if (!$process.HasExited) { $process.Kill() }
    $process.Dispose()
}
"package=$package" >> $env:GITHUB_OUTPUT
} finally {
    Pop-Location
    if ($stage -and (Test-Path -LiteralPath $stage)) {
        Remove-Item -LiteralPath $stage -Recurse -Force -ErrorAction SilentlyContinue
    }
}
) { $Matches[1] } else { "1.0.$env:GITHUB_RUN_NUMBER" }
$info = "$version+$sha"
$package = "VNM.TimeTracker-win-x64-$version-$($sha.Substring(0,8))"
if ($Local) {
    $stage = Join-Path ([IO.Path]::GetTempPath()) ('vnm-publish-' + [guid]::NewGuid().ToString('N'))
    $out = Join-Path $stage 'app'
} else { $out = Join-Path $env:RUNNER_TEMP 'vnm-portable' }
New-Item -ItemType Directory -Path $out | Out-Null
dotnet publish src/VNM.TimeTracker.Desktop -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:PublishTrimmed=false `
    -o $out "-p:VnmPgMajor=$PgMajor" "-p:Version=$version" "-p:InformationalVersion=$info" `
    -p:IncludeSourceRevisionInInformationalVersion=false -p:DebugType=None -p:DebugSymbols=false
if ($LASTEXITCODE) { throw 'Publish failed' }

$exe = Join-Path $out 'VNM.TimeTracker.Desktop.exe'
if (!(Test-Path -LiteralPath $exe -PathType Leaf)) { throw "Missing $exe" }

function Assert-VnmPackageLayout([string]$Folder) {
    $rootFiles = @('VNM.TimeTracker.Desktop.exe','START.txt','VERSION.txt')
    $required = $rootFiles + @('postgres/bin/postgres.exe','postgres/bin/initdb.exe','postgres/bin/pg_ctl.exe')
    foreach ($item in $required) {
        if (!(Test-Path -LiteralPath (Join-Path $Folder $item) -PathType Leaf)) { throw "Incomplete package: $item" }
    }
    foreach ($entry in Get-ChildItem -LiteralPath $Folder -Force) {
        if ($entry.PSIsContainer -and $entry.Name -eq 'postgres') { continue }
        if (!$entry.PSIsContainer -and $entry.Name -in $rootFiles) { continue }
        throw "Unexpected file or directory in package root: $($entry.Name)"
    }
}
if ((Get-Item $exe).VersionInfo.ProductVersion -ne $info) { throw 'Incorrect EXE product version' }
# Check the actual Windows apphost, not only the managed resource.
Add-Type -AssemblyName System.Drawing
$embedded = [Drawing.Icon]::ExtractAssociatedIcon($exe)
$source = [Drawing.Icon]::new((Resolve-Path 'src/VNM.TimeTracker.Desktop/Assets/Vnm.ico').Path, $embedded.Size)
try {
    $actual = $embedded.ToBitmap()
    $expected = $source.ToBitmap()
    try {
        $different = 0
        for ($y=0; $y -lt $expected.Height; $y++) {
            for ($x=0; $x -lt $expected.Width; $x++) {
                $pixel = $expected.GetPixel($x,$y)
                if ($pixel.A -eq 255 -and $actual.GetPixel($x,$y).ToArgb() -ne $pixel.ToArgb()) { $different++ }
            }
        }
        if ($different -gt 0) { throw "Incorrect EXE icon: $different opaque pixels differ" }
        Write-Host "OK: EXE icon matches source ($($actual.Width) px)"
    } finally { $expected.Dispose(); $actual.Dispose() }
} finally { $source.Dispose(); $embedded.Dispose() }
$origin = if ($Local) { 'Local Windows build' } else {
    "Build $env:GITHUB_SERVER_URL/$env:GITHUB_REPOSITORY/actions/runs/$env:GITHUB_RUN_ID"
}
@("VNM.TimeTracker $version", "Commit $sha", $origin) | Set-Content "$out/VERSION.txt" -Encoding utf8
Copy-Item tools/ci/START.txt $out

# Stage only runtime files, never the source cluster or profile.
$runtime = Join-Path $out 'postgres'
New-Item -ItemType Directory -Path "$runtime/bin" -Force | Out-Null
foreach ($file in 'postgres.exe','initdb.exe','pg_ctl.exe','psql.exe','createdb.exe','pg_dump.exe','pg_restore.exe','*.dll') {
    Copy-Item "$pg/bin/$file" "$runtime/bin/"
}
foreach ($folder in 'lib','share') { Copy-Item "$pg/$folder" $runtime -Recurse }
Copy-Item tools/ci/POSTGRES-COPYRIGHT.txt $runtime
Get-ChildItem $pg -File | Where-Object Name -Match 'license|copyright|notice|readme' |
    Copy-Item -Destination $runtime
$pgVersion = & "$runtime/bin/postgres.exe" --version
if ($LASTEXITCODE -or $pgVersion -notmatch "PostgreSQL.* $PgMajor\.") { throw "Expected PostgreSQL $PgMajor" }
Add-Content "$out/VERSION.txt" $pgVersion -Encoding utf8
Write-Host $pgVersion
Assert-VnmPackageLayout $out

if ($Local) {
    # Never start the desktop here. The operator's local cluster must stay untouched.
    $forbidden = Get-ChildItem -LiteralPath $out -File -Recurse -Force | Where-Object {
        $_.Name -match '^(PG_VERSION|postmaster\.pid|credentials\.bin|bootstrap\.tmp|pgpass\.conf|\.pgpass|postgresql\.conf|pg_hba\.conf|\.env)$|\.(dump|backup|pfx|key|pem)$'
    }
    if ($forbidden) { throw "Unexpected private or data file: $($forbidden[0].Name)" }
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zip = Join-Path $stage 'candidate.zip'
    [IO.Compression.ZipFile]::CreateFromDirectory($out, $zip)
    $expanded = Join-Path $stage 'unpacked'
    [IO.Compression.ZipFile]::ExtractToDirectory($zip, $expanded)
    Assert-VnmPackageLayout $expanded
    & "$PSScriptRoot\..\check-local-db.ps1" -Bin "$expanded\postgres\bin"
    $dest = Join-Path (Get-Location).Path 'artifacts'
    New-Item -ItemType Directory -Path $dest -Force | Out-Null
    $name = "$package-pg$PgMajor-$(Get-Date -Format yyyyMMdd-HHmmss).zip"
    $target = Join-Path $dest $name
    [IO.File]::Copy($zip, $target, $false)
    Write-Host "OK ZIP: $target"
    Write-Host "SHA256: $((Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash)"
    return
}

# Launch outside the checkout with no inherited connection or global runtime lookup.
Remove-Item Env:VNM_CONNECTION -ErrorAction SilentlyContinue
$env:DOTNET_MULTILEVEL_LOOKUP = '0'
$process = Start-Process -FilePath $exe -WorkingDirectory $out -PassThru
try {
    $clock = [Diagnostics.Stopwatch]::StartNew()
    do {
        Start-Sleep -Milliseconds 250
        $process.Refresh()
        if ($process.HasExited) { throw "Desktop exited early ($($process.ExitCode))" }
        if ($clock.Elapsed.TotalSeconds -gt 40) { throw 'No responsive WPF window' }
    } until ($process.MainWindowHandle -ne 0 -and $process.Responding)
    Write-Host "OK: $package opened a responsive window. ProductVersion=$info"
    if ($process.MainWindowTitle -notlike 'Волгограднефтемаш*') { throw "Unexpected window: $($process.MainWindowTitle)" }
    if (!$process.CloseMainWindow() -or !$process.WaitForExit(45000) -or $process.ExitCode -ne 0) {
        throw 'Desktop did not close normally'
    }
} finally {
    if (!$process.HasExited) { $process.Kill() }
    $process.Dispose()
}
"package=$package" >> $env:GITHUB_OUTPUT
} finally {
    Pop-Location
    if ($stage -and (Test-Path -LiteralPath $stage)) {
        Remove-Item -LiteralPath $stage -Recurse -Force -ErrorAction SilentlyContinue
    }
}
