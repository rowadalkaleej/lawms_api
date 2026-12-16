using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261216051932_AddRoutingArchivedCause : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropCheckConstraint(
            name: "ck_routings_cancel_cause_value",
            schema: "lawms",
            table: "routings");

        migrationBuilder.AddCheckConstraint(
            name: "ck_routings_cancel_cause_value",
            schema: "lawms",
            table: "routings",
            sql: "cancel_cause IS NULL OR cancel_cause IN ('sender','record_closed','record_cancelled','access_removed','record_reassigned','record_archived')");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropCheckConstraint(
            name: "ck_routings_cancel_cause_value",
            schema: "lawms",
            table: "routings");

        migrationBuilder.AddCheckConstraint(
            name: "ck_routings_cancel_cause_value",
            schema: "lawms",
            table: "routings",
            sql: "cancel_cause IS NULL OR cancel_cause IN ('sender','record_closed','record_cancelled','access_removed','record_reassigned')");
    }
}
