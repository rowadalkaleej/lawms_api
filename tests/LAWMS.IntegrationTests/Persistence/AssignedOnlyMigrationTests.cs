using AwesomeAssertions;
using Infrastructure.Persistence;
using LAWMS.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Npgsql;

namespace LAWMS.IntegrationTests.Persistence;

/// <summary>The AssignedOnly migration on a database that already has confidential work (feature 10, 09-assigned-only).</summary>
[Collection(ApiCollection.Name)]
public sealed class AssignedOnlyMigrationTests(LawmsApiFactory factory)
{
    [Fact]
    public async Task Migration_removes_the_permission_keeps_open_work_assigned_and_hides_letter_subjects()
    {
        var name = "lawms_mig_" + Guid.NewGuid().ToString("N")[..10];
        var server = new NpgsqlConnectionStringBuilder(factory.ConnectionString) { Database = "postgres" }.ConnectionString;
        var connection = new NpgsqlConnectionStringBuilder(factory.ConnectionString) { Database = name }.ConnectionString;
        await ExecuteAsync(server, $"CREATE DATABASE {name}");
        try
        {
            await using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
                .UseNpgsql(connection, o => o.MigrationsHistoryTable("__ef_migrations_history", ApplicationDbContext.Schema)).Options);
            var migrator = db.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrator>();
            var previous = db.Database.GetMigrations().Single(m => m.EndsWith("_AddCorrespondence", StringComparison.Ordinal));
            await migrator.MigrateAsync(previous);

            var (owner, approver, role, item, letter) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
            // Only the columns the migration reads matter, so foreign keys are off while the old rows go in.
            await ExecuteAsync(connection, $"""
                SET session_replication_role = replica;
                INSERT INTO lawms.users (id, user_name, normalized_user_name, email, normalized_email, email_confirmed, phone_number_confirmed,
                    two_factor_enabled, lockout_enabled, access_failed_count, first_name_en, last_name_en, first_name_ar, last_name_ar,
                    preferred_language, is_active, must_change_password, created_at_utc, security_stamp, concurrency_stamp)
                SELECT u.id, u.n, upper(u.n), u.n, upper(u.n), true, false, false, true, 0, 'Test', 'User', 'مستخدم', 'اختبار', 'ar', true, false, now(), 'x', 'y'
                  FROM (VALUES ('{owner}'::uuid, 'owner@lawms.test'), ('{approver}'::uuid, 'approver@lawms.test')) AS u(id, n);
                INSERT INTO lawms.role_claims (role_id, claim_type, claim_value, "group", display_name)
                VALUES ('{role}', 'permissions', 'records.view_confidential', 'records', 'View confidential records');
                INSERT INTO lawms.user_roles (user_id, role_id) VALUES ('{approver}', '{role}');
                INSERT INTO lawms.user_permission_overrides (id, user_id, permission, is_granted, granted_by_id, created_at_utc)
                VALUES (gen_random_uuid(), '{approver}', 'records.view_confidential', true, '{owner}', now());
                INSERT INTO lawms.work_items (id, reference, reference_year, reference_number, title, category_id, priority, confidentiality, status, owner_id,
                    created_by_id, start_date, due_date, created_at_utc)
                VALUES ('{item}', 'WI-2026-0001', 2026, 1, 'Old item', gen_random_uuid(), 'medium', 'confidential', 'in_review', '{owner}', '{owner}',
                    current_date, current_date, now());
                INSERT INTO lawms.work_item_people (work_item_id, user_id, role, added_by_id, added_at_utc) VALUES ('{item}', '{owner}', 'owner', '{owner}', now());
                INSERT INTO lawms.work_item_closure_requests (id, work_item_id, requested_by_id, approver_id, outcome, status, requested_at_utc)
                VALUES (gen_random_uuid(), '{item}', '{owner}', '{approver}', 'Done', 'pending', now());
                INSERT INTO lawms.correspondence (id, reference, reference_year, reference_number, type, direction, status, subject, party, letter_date,
                    responsible_id, reply_required, created_by_id, created_at_utc)
                VALUES ('{letter}', 'COR-2026-0001', 2026, 1, 'incoming', 'received', 'registered', 'Secret subject', 'Supplier 1', current_date, '{owner}', false,
                    '{owner}', now());
                INSERT INTO lawms.pending_actions (id, kind, subject_id, reference, title_en, title_ar, link, assignee_user_id, priority, opened_at_utc)
                VALUES (gen_random_uuid(), 'correspondence.overdue', '{letter}', 'COR-2026-0001', 'COR-2026-0001 · Secret subject', 'COR-2026-0001 · Secret subject',
                    '/x', '{owner}', 'medium', now());
                INSERT INTO lawms.notifications (id, recipient_user_id, type, category, title, body, created_at_utc)
                VALUES (gen_random_uuid(), '{owner}', 'correspondence.overdue', 'correspondence', 'Letter COR-2026-0001 · Secret subject is late',
                    'The reply to letter COR-2026-0001 · Secret subject was due.', now());
                """);

            await migrator.MigrateAsync();
            (await CountAsync(connection, "role_claims", "claim_value = 'records.view_confidential'")).Should().Be(0);
            (await CountAsync(connection, "user_permission_overrides", "permission = 'records.view_confidential'")).Should().Be(0);
            (await CountAsync(connection, "users", $"id = '{approver}' AND security_stamp <> 'x'")).Should().Be(1, "they sign in again");
            (await CountAsync(connection, "users", $"id = '{owner}' AND security_stamp = 'x'")).Should().Be(1);
            (await CountAsync(connection, "work_item_people", $"work_item_id = '{item}' AND user_id = '{approver}' AND role = 'member'")).Should().Be(1, "they still have to decide");
            (await CountAsync(connection, "pending_actions", "title_en LIKE '%Secret%' OR title_ar LIKE '%Secret%'")).Should().Be(0);
            (await CountAsync(connection, "notifications", "title LIKE '%Secret%' OR body LIKE '%Secret%'")).Should().Be(0);
            (await CountAsync(connection, "notifications", "title = 'Letter COR-2026-0001 is late'")).Should().Be(1);

            await migrator.MigrateAsync(previous);   // Down works
            await migrator.MigrateAsync();
        }
        finally
        {
            NpgsqlConnection.ClearAllPools();
            await ExecuteAsync(server, $"DROP DATABASE IF EXISTS {name} WITH (FORCE)");
        }
    }

    /// <summary>The OneRestrictedLevel migration (feature 11, 09 §1, §3).</summary>
    [Fact]
    public async Task Migration_merges_the_levels_and_gives_full_access_to_managers_only()
    {
        var name = "lawms_mig_" + Guid.NewGuid().ToString("N")[..10];
        var server = new NpgsqlConnectionStringBuilder(factory.ConnectionString) { Database = "postgres" }.ConnectionString;
        var connection = new NpgsqlConnectionStringBuilder(factory.ConnectionString) { Database = name }.ConnectionString;
        await ExecuteAsync(server, $"CREATE DATABASE {name}");
        try
        {
            await using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
                .UseNpgsql(connection, o => o.MigrationsHistoryTable("__ef_migrations_history", ApplicationDbContext.Schema)).Options);
            var migrator = db.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrator>();
            var previous = db.Database.GetMigrations().Single(m => m.EndsWith("_AssignedOnly", StringComparison.Ordinal));
            await migrator.MigrateAsync(previous);

            var (manager, leader, managers, leaders, item) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
            await ExecuteAsync(connection, $"""
                SET session_replication_role = replica;
                INSERT INTO lawms.users (id, user_name, normalized_user_name, email, normalized_email, email_confirmed, phone_number_confirmed,
                    two_factor_enabled, lockout_enabled, access_failed_count, first_name_en, last_name_en, first_name_ar, last_name_ar,
                    preferred_language, is_active, must_change_password, created_at_utc, security_stamp, concurrency_stamp)
                SELECT u.id, u.n, upper(u.n), u.n, upper(u.n), true, false, false, true, 0, 'Test', 'User', 'مستخدم', 'اختبار', 'ar', true, false, now(), 'x', 'y'
                  FROM (VALUES ('{manager}'::uuid, 'manager@lawms.test'), ('{leader}'::uuid, 'leader@lawms.test')) AS u(id, n);
                INSERT INTO lawms.roles (id, name, normalized_name, name_en, name_ar, is_system, sort_order, created_at_utc)
                VALUES ('{managers}', 'manager', 'MANAGER', 'Manager', 'مدير', true, 1, now()), ('{leaders}', 'leader', 'LEADER', 'Supervisor', 'مشرف', true, 2, now());
                INSERT INTO lawms.user_roles (user_id, role_id) VALUES ('{manager}', '{managers}'), ('{leader}', '{leaders}');
                INSERT INTO lawms.work_items (id, reference, reference_year, reference_number, title, category_id, priority, confidentiality, status, owner_id,
                    created_by_id, start_date, due_date, created_at_utc)
                VALUES ('{item}', 'WI-2026-0001', 2026, 1, 'Old item', gen_random_uuid(), 'medium', 'confidential', 'open', '{leader}', '{leader}',
                    current_date, current_date, now());
                INSERT INTO lawms.pending_actions (id, kind, subject_id, reference, title_en, title_ar, link, assignee_user_id, priority, opened_at_utc)
                VALUES (gen_random_uuid(), 'work_item.start', '{item}', 'WI-2026-0001', 'Confidential work item WI-2026-0001', 'موضوع عمل سري WI-2026-0001',
                    '/x', '{leader}', 'medium', now());
                """);

            // Not further: AddDocuments gives leaders a new stamp as well
            await migrator.MigrateAsync(db.Database.GetMigrations().Single(m => m.EndsWith("_OneRestrictedLevel", StringComparison.Ordinal)));
            (await CountAsync(connection, "work_items", "confidentiality = 'restricted'")).Should().Be(1);
            (await CountAsync(connection, "role_claims", $"claim_value = 'records.full_access' AND role_id = '{managers}'")).Should().Be(1);
            (await CountAsync(connection, "role_claims", "claim_value = 'records.full_access'")).Should().Be(1);
            (await CountAsync(connection, "users", $"id = '{manager}' AND security_stamp <> 'x'")).Should().Be(1, "they sign in again to get it");
            (await CountAsync(connection, "users", $"id = '{leader}' AND security_stamp = 'x'")).Should().Be(1);
            (await CountAsync(connection, "pending_actions", "title_en = 'Restricted work item WI-2026-0001' AND title_ar = 'موضوع عمل مقيد WI-2026-0001'")).Should().Be(1);

            await migrator.MigrateAsync(previous);   // Down works
            (await CountAsync(connection, "role_claims", "claim_value = 'records.full_access'")).Should().Be(0);
            await migrator.MigrateAsync();
        }
        finally
        {
            NpgsqlConnection.ClearAllPools();
            await ExecuteAsync(server, $"DROP DATABASE IF EXISTS {name} WITH (FORCE)");
        }
    }

    private static async Task ExecuteAsync(string connection, string sql)
    {
        await using var c = new NpgsqlConnection(connection);
        await c.OpenAsync();
        await using var command = new NpgsqlCommand(sql, c);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<long> CountAsync(string connection, string table, string where)
    {
        await using var c = new NpgsqlConnection(connection);
        await c.OpenAsync();
        await using var command = new NpgsqlCommand($"SELECT count(*) FROM lawms.{table} WHERE {where}", c);
        return (long)(await command.ExecuteScalarAsync())!;
    }
}
