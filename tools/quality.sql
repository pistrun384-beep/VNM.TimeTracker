-- One read-only snapshot. Results contain counts only, never names.
WITH checks AS (
    SELECT 'info' AS severity, 'empty_orders' AS code, count(*) AS affected
    FROM "Order" o WHERE NOT EXISTS (SELECT 1 FROM "Work" w WHERE w."OrderNumber" = o."Number")
    UNION ALL
    SELECT 'error', 'closed_with_active_work', count(*)
    FROM "Order" o WHERE o."IsCompleted" AND EXISTS
        (SELECT 1 FROM "Work" w WHERE w."OrderNumber" = o."Number" AND w."State" IN (0,1))
    UNION ALL
    SELECT 'error', 'invalid_period', count(*) FROM "Work"
    WHERE NOT isfinite("Started") OR NOT isfinite("Finished")
       OR "Finished" < "Started" OR ("State" IN (2,3) AND "Finished" IS NULL)
    UNION ALL
    SELECT 'error', 'invalid_hours', count(*) FROM "Work"
    WHERE "Hours" < 0 OR ("State" = 2 AND "Hours" = 0)
    UNION ALL
    SELECT 'review', 'hours_above_calendar', count(*) FROM "Work"
    WHERE "State" = 2 AND "Finished" >= "Started"
      AND CASE WHEN isfinite("Started") AND isfinite("Finished")
               THEN "Hours" > 24::numeric * (1 + ("Finished" - "Started"))
               ELSE false END
    UNION ALL
    SELECT 'review', 'same_name_in_department', count(*) FROM (
        SELECT 1 FROM "Employee" WHERE "IsActive" AND "Role" = 1
        GROUP BY "DepartmentName", lower(translate(
            btrim(regexp_replace("FullName", '[[:space:]]+', ' ', 'g')),
            'АБВГДЕЁЖЗИЙКЛМНОПРСТУФХЦЧШЩЪЫЬЭЮЯ',
            'абвгдеёжзийклмнопрстуфхцчшщъыьэюя'))
        HAVING count(*) > 1
    ) names
    UNION ALL
    SELECT 'review', 'matching_works', count(*) FROM (
        SELECT 1 FROM "Work"
        GROUP BY "OrderNumber", "EmployeeId", "WorkTypeId", "Name", "Started", "Finished", "Hours", "State"
        HAVING count(*) > 1
    ) duplicates
    UNION ALL
    SELECT 'error', 'missing_reference', count(*) FROM "Work" w
    LEFT JOIN "Order" o ON o."Number" = w."OrderNumber"
    LEFT JOIN "Employee" e ON e."Id" = w."EmployeeId"
    LEFT JOIN "WorkType" t ON t."Id" = w."WorkTypeId"
    WHERE o."Number" IS NULL OR e."Id" IS NULL OR t."Id" IS NULL
)
SELECT severity, code, affected FROM checks ORDER BY severity, code;
