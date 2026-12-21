# ВНМ · Учёт трудозатрат по заказам

Настольное приложение для Волгограднефтемаша. Руководитель открывает и закрывает заказы, инженер ведёт журнал работ, экономист получает отчёт в часах и выгружает его в JSON или XML. В итог входят только завершённые работы.

## Запуск

1. [Скачайте последнюю сборку для Windows x64](https://github.com/pistrun384-beep/VNM.TimeTracker/releases/latest/download/VNM.TimeTracker-win-x64.zip).
2. Распакуйте весь архив в новую папку. Оставьте папку `postgres` рядом с `VNM.TimeTracker.Desktop.exe`.
3. Запустите EXE. В комплект входят .NET и PostgreSQL. При первом запуске без внешнего подключения приложение создаст локальную базу со справочниками и пустым списком заказов.

**Данные сохраняются в профиле Windows.** Два компьютера с автономной сборкой ведут разные базы. Для совместной работы настройте [подключение к одному серверу](docs/GUIDE.md#общая-база). Роли переключаются без входа в систему.

## Сценарий

На новой базе выберите роль в правом верхнем углу. Пройдите [пример «Реактор» с названиями работ и типами](docs/GUIDE.md#реактор).

| Шаг | Что сделать | Что проверить |
|---|---|---|
| Руководитель → Заказы | Создайте заказ № 1 «Реактор» с обозначением «КД» | Заказ открыт |
| Инженер → Журнал работ | Добавьте три завершённые работы на 20, 64 и 4 часа | В журнале 3 строки |
| Руководитель → Заказы | Закройте заказ и подтвердите действие | Добавление работ заблокировано |
| Экономист → Отчёты | Сбросьте фильтры и выберите только «Реактор» | **3 работы, 88 часов** |

## Документация

- [Работа с приложением, запуск из исходников и диагностика](docs/GUIDE.md)
- [Устройство приложения и права ролей](docs/ARCHITECTURE.md)
- [Проверка отчёта, тесты и результаты сборок](docs/ACCEPTANCE.md)
- [Резервная копия и восстановление](docs/POSTGRES_BACKUP.md) · [Обновление базы](docs/ORDER_UPGRADE.md) · [Проверка данных](docs/QUALITY.md)

## Команда

**«Прототип»**

1. Черкасс Кирилл Александрович
2. Ляшко Егор Олегович
3. Дойников Михаил Сергеевич
4. Антипин Константин Евгеньевич

## Схема базы данных PostgreSQL

```mermaid
erDiagram
    Department ||..o{ Employee : "включает"
    Employee ||..o{ Work : "выполняет"
    Order ||..o{ Work : "содержит"
    WorkType ||..o{ Work : "определяет тип"
    Department {
        text Name PK
        integer Id UK
        text Code
    }
    Employee {
        integer Id PK
        text FullName
        text Position
        text DepartmentName FK
        integer Role
        boolean IsActive
    }
    Order {
        text Number PK
        text Designation
        text Name
        boolean IsCompleted
    }
    WorkType {
        integer Id PK
        text Name
    }
    Work {
        integer Id PK
        text Name
        integer WorkTypeId FK
        numeric Hours "numeric(10,2)"
        text OrderNumber FK
        integer EmployeeId FK
        integer State
        date Started
        date Finished "может быть NULL"
    }
```
