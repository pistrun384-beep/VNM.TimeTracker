# Резервная копия и проверка восстановления · PostgreSQL 19

На Windows используйте клиентские программы PostgreSQL 19. Остановите запись
на время контрольной сверки. Команды для PowerShell выполняются по порядку.
Замените порт при необходимости. Для примера используется локальный администратор
postgres с интерактивным вводом пароля. Для копии достаточно подключения и чтения
всех таблиц и последовательностей. Для создания новой БД нужно CREATEDB, для
восстановления — право создавать объекты в ней. Не используйте роль приложения
для администрирования. Не передавайте пароль в командной строке.

## Обычная копия через database.ps1

```powershell
.\database.ps1 -Backup
.\database.ps1 -VerifyBackup "C:\путь\к\vnm-имя.dump"
```

Подставьте путь из вывода первой команды. Рядом с архивом сохраняется файл .dump.sha256. Переносите оба файла вместе и отдельно храните доверенную сумму. Проверка сверяет SHA-256 и читает архив через pg_restore без подключения к БД. Она не доказывает подлинность пары файлов и не заменяет пробное восстановление. Для старых копий и архивов очистки TEST- без контрольной суммы используйте проверку в новой базе ниже.

## Создание вручную

Храните дамп вне Git, в защищённом каталоге с доступом только для владельца.
Он содержит персональные данные. Для защиты от потери диска дополнительно
перенесите копию на защищённый независимый носитель.

```powershell
$bin = "$env:ProgramFiles\PostgreSQL\19\bin"
$server = @('-h','127.0.0.1','-p','5432','-U','postgres','-W')
$folder = Join-Path $env:LOCALAPPDATA 'VNM.Backups'
New-Item -ItemType Directory -Force -Path $folder | Out-Null
$dump = Join-Path $folder ("vnm-" + [guid]::NewGuid().ToString('N') + ".dump")
& "$bin\pg_dump.exe" @server -Fc -f $dump vnm_timetracker
if ($LASTEXITCODE) { throw 'Backup failed' }
& "$bin\pg_restore.exe" --exit-on-error -f NUL $dump
if ($LASTEXITCODE) { throw 'Invalid archive' }
Get-FileHash $dump
```

Запишите путь и контрольную сумму отдельно. Не добавляйте дамп, XML-ключи
и пароли в репозиторий. Копия одной базы не содержит серверные роли.

## Проверка только в новой БД

Выполняйте блок целиком в той же сессии. Для ранее сохранённой копии укажите
полный путь в $dump. Восстанавливайте только доверенные архивы. Команда
--no-owner делает владельцем объектов пользователя восстановления, --no-acl
пропускает выдачу прав. Для переноса в эксплуатацию нужно отдельно восстановить
владельцев и права.

```powershell
$target = 'vnm_restore_' + [guid]::NewGuid().ToString('N')
& "$bin\createdb.exe" @server -T template0 $target
if ($LASTEXITCODE) { throw 'Cannot create empty database' }
& "$bin\pg_restore.exe" @server --no-owner --no-acl --exit-on-error --single-transaction -d $target $dump
if ($LASTEXITCODE) { throw 'Restore failed' }
Write-Host $target
$query = @'
SELECT count(*) FROM "Order";
SELECT count(*) FROM "Work";
SELECT o."Number", o."IsCompleted", count(w."Id"),
       count(*) FILTER (WHERE w."State"=2),
       coalesce(sum(w."Hours") FILTER (WHERE w."State"=2),0)
FROM "Order" o LEFT JOIN "Work" w ON w."OrderNumber"=o."Number"
GROUP BY o."Number" ORDER BY o."Number";
SELECT "Id","OrderNumber","State","Hours" FROM "Work" ORDER BY "Id";
'@
function Read-VnmControl([string]$database) {
    $query | & "$bin\psql.exe" @server -X -At -v ON_ERROR_STOP=1 -d $database
    if ($LASTEXITCODE) { throw 'Control query failed' }
}
$sourceRows = Read-VnmControl 'vnm_timetracker'
$restoredRows = Read-VnmControl $target
if (Compare-Object $sourceRows $restoredRows -CaseSensitive) { throw 'Data mismatch' }
Write-Host 'Control data match'
```

Для контрольного набора из 07_BACKEND_QA.txt ожидаются 3 заказа с учётом
пустого и 5 работ, из них 4 завершены на 90,5 ч. Первый заказ закрыт,
итоги 88 / 2,5 / 0. Отменённая работа на 1 ч остаётся в журнале.
Для другой базы сравнивайте с её состоянием на момент копирования.
Исходная база не меняется. Тестовая копия остаётся для проверки в pgAdmin.
