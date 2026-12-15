using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Infrastructure.Persistence.Migrations;

/// <summary>One owner per work item as a deferrable exclusion constraint instead of a unique index (transfer to a member).</summary>
public partial class _20261215115501_DeferOwnerUniqueness : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "ux_work_item_people_owner",
            schema: "lawms",
            table: "work_item_people");

        // Checked at commit: a transfer to someone already on the item updates two rows in one save, in any order.
        migrationBuilder.Sql("""
            ALTER TABLE lawms.work_item_people ADD CONSTRAINT ux_work_item_people_owner
                EXCLUDE USING btree (work_item_id WITH =) WHERE (role = 'owner') DEFERRABLE INITIALLY DEFERRED;
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("ALTER TABLE lawms.work_item_people DROP CONSTRAINT IF EXISTS ux_work_item_people_owner;");
        migrationBuilder.CreateIndex(
            name: "ux_work_item_people_owner",
            schema: "lawms",
            table: "work_item_people",
            column: "work_item_id",
            unique: true,
            filter: "role = 'owner'");
    }
}
