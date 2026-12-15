using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Infrastructure.Persistence.Migrations;

/// <summary>
/// Board columns (feature 06, performance review 2026-12-15): one index in the board's sort order per status, so each column
/// reads its first page from the index instead of scanning and sorting every task. The expression must match the ORDER BY
/// that <c>TaskQueryService.BoardAsync</c> sends (priority rank, no due date last, due date, id).
/// </summary>
public partial class _20261215210000_AddTaskBoardIndex : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            CREATE INDEX ix_tasks_board ON lawms.tasks (status,
                (CASE WHEN priority = 'urgent' THEN 0 WHEN priority = 'high' THEN 1 WHEN priority = 'medium' THEN 2 ELSE 3 END),
                (due_date IS NULL), due_date, id)
            WHERE archived_at_utc IS NULL;
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("DROP INDEX IF EXISTS lawms.ix_tasks_board;");
    }
}
