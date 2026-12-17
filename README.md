# ВНМ · Учёт трудозатрат
Начните с [правил команды](docs/team/00_START.txt).
## Windows, .NET 10 SDK, PowerShell из корня
    dotnet build VNM.TimeTracker.slnx
    dotnet test tests/VNM.TimeTracker.Tests
    dotnet run --project src/VNM.TimeTracker.Desktop

Переключите роль справа вверху. Меняется пояснение к демонстрационному заказу. Ожидаются три строки и 88 часов. Данные в памяти.
## PostgreSQL
ProductionContext.FromEnvironment() читает переменную VNM_CONNECTION формата Host=localhost;Database=vnm;Username=USER;Password=PASSWORD
Локально подставьте свои значения. Демонстрация не вызывает контекст. Миграции и запись запланированы следующим этапом.
