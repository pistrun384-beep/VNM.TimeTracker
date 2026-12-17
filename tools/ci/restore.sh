set -euo pipefail
export PGUSER=postgres
tmp=$(mktemp -d)
trap 'rm -rf "$tmp"' EXIT
pg_dump -Fc -f "$tmp/control.dump" vnm_ci
createdb -T template0 vnm_restore
pg_restore --exit-on-error --single-transaction -d vnm_restore "$tmp/control.dump"
for db in vnm_ci vnm_restore; do
    psql -X -v ON_ERROR_STOP=1 -At -d "$db" > "$tmp/$db" <<'SQL'
SELECT count(*) FROM "Order";
SELECT count(*) FROM "Work";
SELECT o."Number", o."IsCompleted", count(w."Id"),
       count(*) FILTER (WHERE w."State"=2),
       coalesce(sum(w."Hours") FILTER (WHERE w."State"=2),0)
FROM "Order" o LEFT JOIN "Work" w ON w."OrderNumber"=o."Number"
GROUP BY o."Number" ORDER BY o."Number";
SELECT "Id","OrderNumber","State","Hours" FROM "Work" ORDER BY "Id";
SQL
done
diff -u "$tmp/vnm_ci" "$tmp/vnm_restore"
head -5 "$tmp/vnm_restore"
