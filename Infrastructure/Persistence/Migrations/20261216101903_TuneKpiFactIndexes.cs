using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261216101903_TuneKpiFactIndexes : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "ix_kpi_facts_kind_day",
            schema: "lawms",
            table: "kpi_facts");

        migrationBuilder.CreateIndex(
            name: "ix_kpi_facts_kind_day",
            schema: "lawms",
            table: "kpi_facts",
            columns: new[] { "kind", "occurred_on" })
            .Annotation("Npgsql:IndexInclude", new[] { "category_id", "work_item_id", "level", "user_id", "outcome", "working_minutes", "score" });

        migrationBuilder.CreateIndex(
            name: "ix_kpi_facts_kind_due",
            schema: "lawms",
            table: "kpi_facts",
            columns: new[] { "kind", "due_date" },
            filter: "due_date IS NOT NULL")
            .Annotation("Npgsql:IndexInclude", new[] { "user_id", "outcome", "work_item_id", "level" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "ix_kpi_facts_kind_day",
            schema: "lawms",
            table: "kpi_facts");

        migrationBuilder.DropIndex(
            name: "ix_kpi_facts_kind_due",
            schema: "lawms",
            table: "kpi_facts");

        migrationBuilder.CreateIndex(
            name: "ix_kpi_facts_kind_day",
            schema: "lawms",
            table: "kpi_facts",
            columns: new[] { "kind", "occurred_on" })
            .Annotation("Npgsql:IndexInclude", new[] { "category_id", "work_item_id", "level" });
    }
}
