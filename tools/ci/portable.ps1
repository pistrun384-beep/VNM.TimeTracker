$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true') { throw 'CI only' }
$sha = (git rev-parse HEAD).Trim()
if ($LASTEXITCODE -or $sha -notmatch '^[0-9a-f]{40}$') { throw 'Cannot identify commit' }
$version = "1.0.$env:GITHUB_RUN_NUMBER"
$info = "$version+$sha"
$package = "VNM.TimeTracker-win-x64-$version-$($sha.Substring(0,8))"
$out = Join-Path $env:RUNNER_TEMP 'vnm-portable'
New-Item -ItemType Directory -Path $out | Out-Null
dotnet publish src/VNM.TimeTracker.Desktop -c Release -r win-x64 --self-contained true `
    -o $out "-p:Version=$version" "-p:InformationalVersion=$info" `
    -p:IncludeSourceRevisionInInformationalVersion=false -p:DebugType=None -p:DebugSymbols=false
if ($LASTEXITCODE) { throw 'Publish failed' }

$exe = Join-Path $out 'VNM.TimeTracker.Desktop.exe'
foreach ($file in @($exe, "$out/coreclr.dll", "$out/PresentationFramework.dll")) {
    if (!(Test-Path -LiteralPath $file -PathType Leaf)) { throw "Missing $file" }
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
@("VNM.TimeTracker $version", "Commit $sha",
  "Build $env:GITHUB_SERVER_URL/$env:GITHUB_REPOSITORY/actions/runs/$env:GITHUB_RUN_ID") |
    Set-Content "$out/VERSION.txt" -Encoding utf8
Copy-Item tools/ci/START.txt $out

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
    if (!$process.CloseMainWindow() -or !$process.WaitForExit(10000) -or $process.ExitCode -ne 0) {
        throw 'Desktop did not close normally'
    }
} finally {
    if (!$process.HasExited) { $process.Kill() }
    $process.Dispose()
}
"package=$package" >> $env:GITHUB_OUTPUT
