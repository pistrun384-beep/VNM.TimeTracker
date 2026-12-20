## Команда

**«Прототип»**

1. Черкасс Кирилл Александрович
2. Ляшко Егор Олегович
3. Дойников Михаил Сергеевич
4. Антипин Константин Евгеньевич

## Задача

Прототип настольного приложения для учёта трудозатрат по заказам Волгограднефтемаша. Руководитель создаёт и закрывает заказы, инженер регистрирует работы и затраченное время, экономист формирует отчёты. Данные хранятся в PostgreSQL.

## Запуск

**Windows x64.** Скачайте [VNM.TimeTracker для Windows](https://github.com/pistrun384-beep/VNM.TimeTracker/releases/latest/download/VNM.TimeTracker-win-x64.zip), распакуйте архив целиком и запустите `VNM.TimeTracker.Desktop.exe`. Устанавливать .NET и PostgreSQL отдельно не требуется: автономная сборка содержит необходимые компоненты и при первом запуске создаёт локальную базу данных.

Данные хранятся на этом компьютере в профиле Windows. Автономные установки на разных компьютерах **не синхронизируются** между собой. Для общей базы всем пользователям нужна отдельно настроенная доступная PostgreSQL.

## Сценарий

1. **Руководитель → Заказы:** создайте заказ № 1 «Реактор» с обозначением «КД».
2. **Инженер → Журнал работ:** добавьте три завершённые работы на 20, 64 и 4 часа.
3. **Руководитель → Заказы:** закройте заказ.
4. **Экономист → Отчёты:** выберите только заказ «Реактор». Итог должен составить **88 часов**.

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
