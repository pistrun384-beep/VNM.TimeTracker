# Учёт трудозатрат ВНМ

## Сценарий и модули

```mermaid
flowchart TD
    M[Руководитель] --> O[Создание и закрытие заказа]
    E[Инженер] --> W[Журнал и ввод работ]
    M --> W
    K[Экономист] --> R[Отчёт по выбранным заказам]
    R --> X[Выгрузка XLSX, JSON, XML]
    O --> A[Application · контракты и проверка прав]
    W --> A
    R --> A
    A --> P[PostgresServices · EF Core и Npgsql]
    P --> DB[(PostgreSQL)]
```

Руководитель читает журнал, добавлять работы может только инженер.
Переключатель роли не подтверждает личность. Общий обзор доступен всем.
Desktop связывает WPF с командами MainViewModel. Domain содержит модели.
Infrastructure реализует контракты Application. Переменная VNM_CONNECTION
задаёт внешний сервер. Без неё автономная сборка запускает локальный экземпляр PostgreSQL. Запуск через setup.ps1 -Run задаёт её на время работы.

## Связи данных

```mermaid
erDiagram
    Department ||--o{ Employee : includes
    Employee ||--o{ Work : performs
    Order ||--o{ Work : contains
    WorkType ||--o{ Work : classifies
    Department {
        text Name PK
        text Code
    }
    Employee {
        int Id PK
        text DepartmentName FK
        text FullName
        bool IsActive
    }
    Order {
        text Number PK
        text Name
        text Designation
        bool IsCompleted
    }
    WorkType {
        int Id PK
        text Name
    }
    Work {
        int Id PK
        text OrderNumber FK
        int EmployeeId FK
        int WorkTypeId FK
        decimal Hours
        int State
        date Started
        date Finished
    }
```

Показаны ключи и основные поля. Каскадное удаление запрещено.
Запись работы блокирует заказ на время проверки статуса и сохранения.
Отчёт читает согласованный снимок и учитывает только завершённые работы.
Контрольный пример «Реактор» даёт 20 + 64 + 4 = 88 ч.
Выгрузка воспроизводит отфильтрованный отчёт, включая пустые выбранные заказы.
Файлы могут содержать персональные данные.

## Обслуживание Windows

В PowerShell из корня используйте один из вариантов

    .\database.ps1 -Status
    .\database.ps1 -Backup
    .\database.ps1 -ClearTestData -Number TEST-001

Локальная vnm_timetracker, пользователь postgres, порт 5432. При необходимости
укажите -Port и -Bin с каталогом клиентских программ PostgreSQL 19.
Пароль вводится в запросе утилиты. Не сохраняйте его в командах.
Перед очисткой остановите приложение и другие записи. Просмотрите заказ и число
работ. Только точное подтверждение DELETE TEST-001 запускает копирование и затем
удаление этого заказа со всеми работами. Для обычных номеров операция недоступна.
Проверка оглавления дампа не гарантирует восстановление. См. [инструкцию](POSTGRES_BACKUP.md).
Копии находятся в %LOCALAPPDATA%\VNM.Backups. Переносите их на защищённый носитель.
Журнал ошибок чтения, записи и экспорта находится в %LOCALAPPDATA%\VNM.TimeTracker\Logs.
При достижении 1 МиБ сохраняется одна предыдущая версия. В журнале время, операция,
тип исключения и код, без текста исключения.
