## Команда

**«Прототип»**

1. Черкасс Кирилл Александрович
2. Ляшко Егор Олегович
3. Дойников Михаил Сергеевич
4. Антипин Константин Евгеньевич

## Задача

VNM.TimeTracker помогает экономисту «Волгограднефтемаша» узнать, сколько часов ушло на подготовку производства по каждому заказу. Приложение суммирует часы только по завершённым работам.

## Запуск

Войдите в GitHub, откройте [последнюю успешную сборку для Windows x64](https://github.com/pistrun384-beep/VNM.TimeTracker/actions/workflows/portable.yml?query=branch%3Adevelop+is%3Asuccess) и скачайте ZIP из раздела **Artifacts**. Распакуйте архив целиком и запустите `VNM.TimeTracker.Desktop.exe`.

## Сценарий

Переключайте роли в правом верхнем углу.

1. **Руководитель → Заказы** — создайте заказ № 1 «Реактор» с обозначением «КД».
2. **Инженер → Журнал работ** — добавьте к заказу три работы со статусом «Завершена» на 20, 64 и 4 часа.
3. **Руководитель → Заказы** — закройте заказ.
4. **Экономист → Отчёты** — выберите только «Реактор». Итог должен составить **88 часов**.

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
