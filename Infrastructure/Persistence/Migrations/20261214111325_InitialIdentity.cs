using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261214111325_InitialIdentity : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.EnsureSchema(
            name: "lawms");

        migrationBuilder.CreateTable(
            name: "audit_logs",
            schema: "lawms",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                user_id = table.Column<Guid>(type: "uuid", nullable: true),
                user_name = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                user_email = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                ip_address = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                user_agent = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                action = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                entity_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                entity_id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                module = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                description = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                old_values = table.Column<string>(type: "jsonb", nullable: true),
                new_values = table.Column<string>(type: "jsonb", nullable: true),
                changed_columns = table.Column<string>(type: "jsonb", nullable: true),
                outcome = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                failure_reason = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                request_path = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                request_method = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                duration_ms = table.Column<long>(type: "bigint", nullable: true),
                timestamp_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                is_active = table.Column<bool>(type: "boolean", nullable: false, defaultValue: true),
                created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                updated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_audit_logs", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "roles",
            schema: "lawms",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                name_en = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                name_ar = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                description_en = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: true),
                description_ar = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: true),
                is_system = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                sort_order = table.Column<int>(type: "integer", nullable: false, defaultValue: 0),
                is_active = table.Column<bool>(type: "boolean", nullable: false, defaultValue: true),
                created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                updated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                name = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                normalized_name = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                concurrency_stamp = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_roles", x => x.id);
                table.CheckConstraint("ck_roles_name_format", "name ~ '^[a-z][a-z0-9_]{2,63}$'");
            });

        migrationBuilder.CreateTable(
            name: "users",
            schema: "lawms",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                first_name_en = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                last_name_en = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                first_name_ar = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                last_name_ar = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                job_title_en = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: true),
                job_title_ar = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: true),
                preferred_language = table.Column<string>(type: "character varying(2)", maxLength: 2, nullable: false, defaultValue: "ar"),
                must_change_password = table.Column<bool>(type: "boolean", nullable: false, defaultValue: true),
                last_login_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                password_changed_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                is_active = table.Column<bool>(type: "boolean", nullable: false, defaultValue: true),
                created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                updated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                created_by_id = table.Column<Guid>(type: "uuid", nullable: true),
                user_name = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                normalized_user_name = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                email = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                normalized_email = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                email_confirmed = table.Column<bool>(type: "boolean", nullable: false, defaultValue: true),
                password_hash = table.Column<string>(type: "text", nullable: true),
                security_stamp = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                concurrency_stamp = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                phone_number = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                phone_number_confirmed = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                two_factor_enabled = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                lockout_end = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                lockout_enabled = table.Column<bool>(type: "boolean", nullable: false, defaultValue: true),
                access_failed_count = table.Column<int>(type: "integer", nullable: false, defaultValue: 0)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_users", x => x.id);
                table.CheckConstraint("ck_users_access_failed_non_negative", "access_failed_count >= 0");
                table.CheckConstraint("ck_users_preferred_language", "preferred_language IN ('ar','en')");
                table.ForeignKey(
                    name: "fk_users_created_by",
                    column: x => x.created_by_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
            });

        migrationBuilder.CreateTable(
            name: "role_claims",
            schema: "lawms",
            columns: table => new
            {
                id = table.Column<int>(type: "integer", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                group = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                display_name = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                description = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                role_id = table.Column<Guid>(type: "uuid", nullable: false),
                claim_type = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                claim_value = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_role_claims", x => x.id);
                table.ForeignKey(
                    name: "fk_role_claims_roles",
                    column: x => x.role_id,
                    principalSchema: "lawms",
                    principalTable: "roles",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "user_claims",
            schema: "lawms",
            columns: table => new
            {
                id = table.Column<int>(type: "integer", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                user_id = table.Column<Guid>(type: "uuid", nullable: false),
                claim_type = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                claim_value = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_user_claims", x => x.id);
                table.ForeignKey(
                    name: "fk_user_claims_users",
                    column: x => x.user_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "user_logins",
            schema: "lawms",
            columns: table => new
            {
                login_provider = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                provider_key = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                provider_display_name = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                user_id = table.Column<Guid>(type: "uuid", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_user_logins", x => new { x.login_provider, x.provider_key });
                table.ForeignKey(
                    name: "fk_user_logins_users",
                    column: x => x.user_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "user_permission_overrides",
            schema: "lawms",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                user_id = table.Column<Guid>(type: "uuid", nullable: false),
                permission = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                is_granted = table.Column<bool>(type: "boolean", nullable: false),
                reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                granted_by_id = table.Column<Guid>(type: "uuid", nullable: false),
                expires_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                is_active = table.Column<bool>(type: "boolean", nullable: false, defaultValue: true),
                created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                updated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_user_permission_overrides", x => x.id);
                table.CheckConstraint("ck_user_permission_overrides_not_self", "user_id <> granted_by_id");
                table.ForeignKey(
                    name: "fk_user_permission_overrides_granted_by",
                    column: x => x.granted_by_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_user_permission_overrides_users",
                    column: x => x.user_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "user_roles",
            schema: "lawms",
            columns: table => new
            {
                user_id = table.Column<Guid>(type: "uuid", nullable: false),
                role_id = table.Column<Guid>(type: "uuid", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_user_roles", x => new { x.user_id, x.role_id });
                table.ForeignKey(
                    name: "fk_user_roles_roles",
                    column: x => x.role_id,
                    principalSchema: "lawms",
                    principalTable: "roles",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_user_roles_users",
                    column: x => x.user_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "user_sessions",
            schema: "lawms",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                user_id = table.Column<Guid>(type: "uuid", nullable: false),
                created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                absolute_expires_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                last_used_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                created_ip = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                last_ip = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                user_agent = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                revoked_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                revoke_reason = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_user_sessions", x => x.id);
                table.CheckConstraint("ck_user_sessions_absolute_after_creation", "absolute_expires_at_utc > created_at_utc");
                table.CheckConstraint("ck_user_sessions_revoke_reason_with_date", "(revoked_at_utc IS NULL) = (revoke_reason IS NULL)");
                table.ForeignKey(
                    name: "fk_user_sessions_users",
                    column: x => x.user_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "user_tokens",
            schema: "lawms",
            columns: table => new
            {
                user_id = table.Column<Guid>(type: "uuid", nullable: false),
                login_provider = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                name = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                value = table.Column<string>(type: "text", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_user_tokens", x => new { x.user_id, x.login_provider, x.name });
                table.ForeignKey(
                    name: "fk_user_tokens_users",
                    column: x => x.user_id,
                    principalSchema: "lawms",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "refresh_tokens",
            schema: "lawms",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                session_id = table.Column<Guid>(type: "uuid", nullable: false),
                token_hash = table.Column<string>(type: "char(64)", nullable: false),
                issued_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                expires_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                used_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                revoked_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                revoke_reason = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                replaced_by_id = table.Column<Guid>(type: "uuid", nullable: true),
                issued_ip = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_refresh_tokens", x => x.id);
                table.CheckConstraint("ck_refresh_tokens_expiry_after_issue", "expires_at_utc > issued_at_utc");
                table.ForeignKey(
                    name: "fk_refresh_tokens_replaced_by",
                    column: x => x.replaced_by_id,
                    principalSchema: "lawms",
                    principalTable: "refresh_tokens",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "fk_refresh_tokens_user_sessions",
                    column: x => x.session_id,
                    principalSchema: "lawms",
                    principalTable: "user_sessions",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "ix_audit_logs_action",
            schema: "lawms",
            table: "audit_logs",
            column: "action");

        migrationBuilder.CreateIndex(
            name: "ix_audit_logs_entity",
            schema: "lawms",
            table: "audit_logs",
            columns: new[] { "entity_name", "entity_id" });

        migrationBuilder.CreateIndex(
            name: "ix_audit_logs_module",
            schema: "lawms",
            table: "audit_logs",
            column: "module");

        migrationBuilder.CreateIndex(
            name: "ix_audit_logs_outcome",
            schema: "lawms",
            table: "audit_logs",
            column: "outcome");

        migrationBuilder.CreateIndex(
            name: "ix_audit_logs_timestamp",
            schema: "lawms",
            table: "audit_logs",
            column: "timestamp_utc",
            descending: new bool[0]);

        migrationBuilder.CreateIndex(
            name: "ix_audit_logs_user_id",
            schema: "lawms",
            table: "audit_logs",
            column: "user_id");

        migrationBuilder.CreateIndex(
            name: "ix_refresh_tokens_expires_at",
            schema: "lawms",
            table: "refresh_tokens",
            column: "expires_at_utc");

        migrationBuilder.CreateIndex(
            name: "ix_refresh_tokens_replaced_by_id",
            schema: "lawms",
            table: "refresh_tokens",
            column: "replaced_by_id");

        migrationBuilder.CreateIndex(
            name: "ux_refresh_tokens_session_active",
            schema: "lawms",
            table: "refresh_tokens",
            column: "session_id",
            unique: true,
            filter: "revoked_at_utc IS NULL");

        migrationBuilder.CreateIndex(
            name: "ux_refresh_tokens_token_hash",
            schema: "lawms",
            table: "refresh_tokens",
            column: "token_hash",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_role_claims_type_value",
            schema: "lawms",
            table: "role_claims",
            columns: new[] { "claim_type", "claim_value" });

        migrationBuilder.CreateIndex(
            name: "ux_role_claims_role_type_value",
            schema: "lawms",
            table: "role_claims",
            columns: new[] { "role_id", "claim_type", "claim_value" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ux_roles_normalized_name",
            schema: "lawms",
            table: "roles",
            column: "normalized_name",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_user_claims_user_id",
            schema: "lawms",
            table: "user_claims",
            column: "user_id");

        migrationBuilder.CreateIndex(
            name: "ix_user_logins_user_id",
            schema: "lawms",
            table: "user_logins",
            column: "user_id");

        migrationBuilder.CreateIndex(
            name: "ix_user_permission_overrides_expires_at",
            schema: "lawms",
            table: "user_permission_overrides",
            column: "expires_at_utc",
            filter: "expires_at_utc IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "ix_user_permission_overrides_granted_by_id",
            schema: "lawms",
            table: "user_permission_overrides",
            column: "granted_by_id");

        migrationBuilder.CreateIndex(
            name: "ux_user_permission_overrides_user_permission",
            schema: "lawms",
            table: "user_permission_overrides",
            columns: new[] { "user_id", "permission" },
            unique: true,
            filter: "is_active");

        migrationBuilder.CreateIndex(
            name: "ix_user_roles_role_id",
            schema: "lawms",
            table: "user_roles",
            column: "role_id");

        migrationBuilder.CreateIndex(
            name: "ix_user_sessions_absolute_expiry",
            schema: "lawms",
            table: "user_sessions",
            column: "absolute_expires_at_utc");

        migrationBuilder.CreateIndex(
            name: "ix_user_sessions_user_active",
            schema: "lawms",
            table: "user_sessions",
            columns: new[] { "user_id", "created_at_utc" },
            filter: "revoked_at_utc IS NULL");

        migrationBuilder.CreateIndex(
            name: "ix_users_created_by_id",
            schema: "lawms",
            table: "users",
            column: "created_by_id");

        migrationBuilder.CreateIndex(
            name: "ix_users_is_active",
            schema: "lawms",
            table: "users",
            column: "is_active");

        migrationBuilder.CreateIndex(
            name: "ux_users_normalized_email",
            schema: "lawms",
            table: "users",
            column: "normalized_email",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ux_users_normalized_user_name",
            schema: "lawms",
            table: "users",
            column: "normalized_user_name",
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "audit_logs",
            schema: "lawms");

        migrationBuilder.DropTable(
            name: "refresh_tokens",
            schema: "lawms");

        migrationBuilder.DropTable(
            name: "role_claims",
            schema: "lawms");

        migrationBuilder.DropTable(
            name: "user_claims",
            schema: "lawms");

        migrationBuilder.DropTable(
            name: "user_logins",
            schema: "lawms");

        migrationBuilder.DropTable(
            name: "user_permission_overrides",
            schema: "lawms");

        migrationBuilder.DropTable(
            name: "user_roles",
            schema: "lawms");

        migrationBuilder.DropTable(
            name: "user_tokens",
            schema: "lawms");

        migrationBuilder.DropTable(
            name: "user_sessions",
            schema: "lawms");

        migrationBuilder.DropTable(
            name: "roles",
            schema: "lawms");

        migrationBuilder.DropTable(
            name: "users",
            schema: "lawms");
    }
}
