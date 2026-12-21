param([ValidateRange(1,65535)][int]$Port=5432, [switch]$Run)
$ErrorActionPreference = 'Stop'
$folder = Join-Path $env:LOCALAPPDATA 'VNM.TimeTracker'
$file = Join-Path $folder "local-$Port.xml"
Push-Location $PSScriptRoot
try {
    if ($Run -and !(Test-Path -LiteralPath $file)) {
        throw "[KEY_MISSING] Нет ключа $file. Проверьте порт и профиль Windows. Для новой установки выполните .\setup.ps1 -Port $Port без -Run."
    }
    if (!(Get-Command dotnet -CommandType Application -ErrorAction SilentlyContinue)) {
        throw '[SDK_MISSING] Команда dotnet не найдена. Установите .NET 10 SDK и откройте PowerShell заново.'
    }
    $sdks = dotnet --list-sdks
    if ($LASTEXITCODE -ne 0 -or !($sdks -match '^\s*(1[0-9]|[2-9][0-9]+)\.')) {
        throw '[SDK_VERSION] Для сборки нужен .NET 10 SDK или новее. Проверьте dotnet --list-sdks.'
    }
    $project = if ($Run) { 'src/VNM.TimeTracker.Desktop' } else { 'tools/Setup' }
    dotnet build $project --nologo --verbosity quiet
    if ($LASTEXITCODE -ne 0) {
        throw "[BUILD] Не удалось собрать $project (код $LASTEXITCODE). Исправьте первую ошибку сборки выше."
    }
    if (!(Test-Path -LiteralPath $file)) {
        New-Item -ItemType Directory -Force -Path $folder | Out-Null
        $bytes = New-Object byte[] 32
        $rng = [Security.Cryptography.RandomNumberGenerator]::Create()
        $rng.GetBytes($bytes)
        $rng.Dispose()
        $hex = [BitConverter]::ToString($bytes).Replace('-', '')
        $secure = ConvertTo-SecureString $hex -AsPlainText -Force
        [PSCredential]::new('vnm_user', $secure) | Export-Clixml -Path $file -NoClobber
    }
    try {
        $credential = Import-Clixml -LiteralPath $file
        if ($credential -isnot [PSCredential] -or $credential.UserName -ne 'vnm_user' -or
            $credential.GetNetworkCredential().Password -notmatch '^[0-9a-f]{64}$') { throw 'Invalid key' }
    } catch {
        throw "[KEY_INVALID] Не удалось прочитать ключ $file. Используйте исходный профиль Windows и порт $Port. Сохраните файл для восстановления."
    }
    $previous = $env:VNM_CONNECTION
    try {
        $env:VNM_CONNECTION = "Host=127.0.0.1;Port=$Port;Database=vnm_timetracker;Username=vnm_user;Password=$($credential.GetNetworkCredential().Password)"
        if ($Run) {
            dotnet run --no-build --project $project
            if ($LASTEXITCODE -ne 0) {
                throw "[DESKTOP] Приложение завершилось с кодом $LASTEXITCODE. Проверьте вывод выше и $folder\Logs\errors.log."
            }
        } else {
            dotnet run --no-build --project $project -- --local
            if ($LASTEXITCODE -ne 0) {
                throw "[SETUP] Настройка на порту $Port не завершена (код $LASTEXITCODE). Причина указана выше."
            }
        }
    } finally { $env:VNM_CONNECTION = $previous }
} finally { Pop-Location }
