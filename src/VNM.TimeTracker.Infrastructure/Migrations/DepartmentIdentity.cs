using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace VNM.TimeTracker.Infrastructure.Migrations;

[DbContext(typeof(ProductionContext))]
[Migration("20261221000100_DepartmentIdentity")]
public sealed class DepartmentIdentity : Migration
{
    // PostgreSQL assigns identity values to existing rows. Keep the exact Name FK for older clients.
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        ALTER TABLE "Department" ADD COLUMN "Id" integer GENERATED ALWAYS AS IDENTITY;
        CREATE UNIQUE INDEX "IX_Department_Id" ON "Department" ("Id");
        """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Нельзя удалять постоянные идентификаторы подразделений.");
}
