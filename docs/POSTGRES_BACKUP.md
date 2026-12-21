# Резервная копия и проверка восстановления

## Автономная сборка

Закройте приложение, дождитесь остановки встроенного сервера и убедитесь, что в подкаталоге `data` нет `postmaster.pid`. Если файл остался, проверьте `postgres.log` и состояние сервера. Не удаляйте файл вручную.

Сохраните на защищённом носителе весь [каталог используемой базы](GUIDE.md#автономная-база) вместе с `credentials.bin` и отдельно сохраните `VERSION.txt` из поставки. Ключ привязан к пользователю Windows. Для такой копии нужны тот же профиль и совместимая основная версия PostgreSQL. Для переноса на другой компьютер потребуется отдельная процедура миграции.

## Отдельный сервер PostgreSQL

Команды ниже предназначены для базы `vnm_timetracker` на `127.0.0.1`, настроенной через [setup.ps1](GUIDE.md#запуск-из-исходников). Скрипт `database.ps1` подключается к этому адресу независимо от `VNM_CONNECTION`. Не используйте его для копирования встроенной базы из ZIP.

Остановите запись на время копирования и контрольной сверки. Откройте PowerShell в корне проекта. По умолчанию используются порт 5432, пользователь `postgres` и клиентские утилиты PostgreSQL 19. При необходимости задайте `-Port` и `-Bin` с путём к каталогу утилит. Вводите пароль в приглашении программы.

```powershell
.\database.ps1 -Status
.\database.ps1 -Backup
```

Скопируйте путь из строки `Backup` и подставьте его в переменную `$dump`.

```powershell
$dump = "C:\путь\к\vnm-имя.dump"
.\database.ps1 -VerifyBackup $dump
```

Скрипт сохраняет архив и соседний файл `.dump.sha256` в `%LOCALAPPDATA%\VNM.Backups`. Проверка сверяет SHA-256 и читает архив через `pg_restore`. Переносите оба файла вместе, храните доверенную сумму отдельно. Дамп содержит персональные данные. Храните его вне Git на защищённом носителе.

## Пробное восстановление

Используйте доверенный архив и ту же сессию PowerShell с заданным `$dump`. Сверьте путь к утилитам и порт. Для проверки создаётся отдельная база со случайным именем. Потребуются права на создание базы и объектов. Архив одной базы не содержит серверные роли. При переносе в эксплуатацию отдельно восстановите владельцев и права.

```powershell
$bin = "$env:ProgramFiles\PostgreSQL\19\bin"
$server = @('-h','127.0.0.1','-p','5432','-U','postgres','-W')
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

Сообщение `Control data match` подтверждает совпадение проверенных полей с текущей исходной базой. Если после копирования в базу вносили изменения, сравните с состоянием на момент копирования. Тестовая база остаётся доступной в pgAdmin.

Для [контрольного набора](ACCEPTANCE.md#проверка-на-тестовой-базе) ожидаются 3 заказа и 5 работ, из них 4 завершены. Итоги по заказам — 88, 2,5 и 0 ч. Общий итог — 90,5 ч.

## Удаление тестового заказа

Закройте приложение и остановите ввод данных. Команда доступна только для номеров с префиксом `TEST-`. После префикса допустимы латинские буквы, цифры, дефис и подчёркивание.

```powershell
.\database.ps1 -ClearTestData -Number TEST-001
```

Сверьте номер, название, число работ и часы по всем состояниям. Enter отменяет операцию. Точное подтверждение `DELETE TEST-001` запускает копирование, проверку архива и удаление заказа **вместе со всеми его работами**. При изменении данных или ошибке резервирования операция прерывается. Для архива этой операции без `.sha256` используйте пробное восстановление.
