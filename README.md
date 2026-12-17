# ВНМ · Учёт трудозатрат
Начните с [правил команды](docs/team/00_START.txt).
## Windows, .NET 10 SDK, PowerShell из корня
    dotnet build VNM.TimeTracker.slnx
    dotnet test tests/VNM.TimeTracker.Tests
    dotnet run --project src/VNM.TimeTracker.Desktop

Переключите роль справа вверху. Меняется пояснение к демонстрационному заказу. Ожидаются три строки и 88 часов. Данные в памяти.
## PostgreSQL 19 на Windows
В корне ветки с этим файлом запустите в PowerShell с установленным SDK .NET 10

    .\setup.ps1

Введите локальный пароль postgres в консоли (символы скрыты). При другом порте добавьте -Port 5433.
Скрипт создаёт vnm_user, vnm_timetracker и применяет миграции. Не меняет пароли существующих ролей.
Ключ приложения защищён Windows в %LOCALAPPDATA%\VNM.TimeTracker\local-5432.xml. Не удаляйте и не передавайте файл. При несовпадении пароля существующей роли настройка остановится.
В pgAdmin обновите Databases → vnm_timetracker → Schemas → public → Tables.
Появятся 5 таблиц и история миграций. Заказы пустые для ручного ввода. Пример 88 часов проверяется отдельно на одноразовой vnm_ci.
Для запуска с переменной VNM_CONNECTION используйте .\setup.ps1 -Run. До замены DemoServices на PostgresServices в Desktop интерфейс остаётся демонстрационным.
Первая миграция написана на SQL внутри EF. До генерации следующих миграций создать и сверить исходный ModelSnapshot. Автоматический откат отключён.
