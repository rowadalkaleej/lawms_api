using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261214195038_AddGenderAndUserPhotos : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<short>(
            name: "gender",
            schema: "lawms",
            table: "users",
            type: "smallint",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "user_photos",
            schema: "lawms",
            columns: table => new
            {
                user_id = table.Column<Guid>(type: "uuid", nullable: false),
                content = table.Column<byte[]>(type: "bytea", nullable: false),
                content_type = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false, defaultValue: "image/webp"),
                size_bytes = table.Column<int>(type: "integer", nullable: false),
                width = table.Column<short>(type: "smallint", nullable: false),
                height = table.Column<short>(type: "smallint", nullable: false),
                sha256 = table.Column<string>(type: "character(64)", fixedLength: true, maxLength: 64, nullable: false),
                version = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                updated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_user_photos", x => x.user_id);
                table.CheckConstraint("ck_user_photos_size", "size_bytes > 0 AND size_bytes <= 2097152");
                table.ForeignKey(
                    name: "fk_user_photos_users",
                    column: x => x.user_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.AddCheckConstraint(
            name: "ck_users_gender",
            schema: "lawms",
            table: "users",
            sql: "gender IN (1, 2)");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "user_photos",
            schema: "lawms");

        migrationBuilder.DropCheckConstraint(
            name: "ck_users_gender",
            schema: "lawms",
            table: "users");

        migrationBuilder.DropColumn(
            name: "gender",
            schema: "lawms",
            table: "users");
    }
}
