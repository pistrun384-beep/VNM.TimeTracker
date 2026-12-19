using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace VNM.TimeTracker.Infrastructure.Migrations;

[DbContext(typeof(ProductionContext))]
[Migration("20261218000100_RequiredDesignation")]
public sealed class RequiredDesignation : Migration
{
    // Match .NET String.IsNullOrWhiteSpace independently of the server locale.
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        DO $check$
        BEGIN
            IF EXISTS (SELECT 1 FROM "Order"
                WHERE btrim("Designation", U&'\0009\000A\000B\000C\000D\0020\0085\00A0\1680\2000\2001\2002\2003\2004\2005\2006\2007\2008\2009\200A\2028\2029\202F\205F\3000') = '') THEN
                RAISE EXCEPTION 'Blank order designation. See docs/ORDER_UPGRADE.md and rerun setup.ps1.'
                    USING ERRCODE = '23514';
            END IF;
        END $check$;
        ALTER TABLE "Order" ADD CONSTRAINT "CK_Order_Designation_NotBlank"
            CHECK (btrim("Designation", U&'\0009\000A\000B\000C\000D\0020\0085\00A0\1680\2000\2001\2002\2003\2004\2005\2006\2007\2008\2009\200A\2028\2029\202F\205F\3000') <> '');
        """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Автоматический откат отключён.");
}
