namespace Infrastructure.Persistence.Configurations;

internal sealed class UserConfiguration : IEntityTypeConfiguration<ApplicationUser>
{
    public void Configure(EntityTypeBuilder<ApplicationUser> b)
    {
        b.ToTable("users", t =>
        {
            t.HasCheckConstraint("ck_users_preferred_language", "preferred_language IN ('ar','en')");
            t.HasCheckConstraint("ck_users_access_failed_non_negative", "access_failed_count >= 0");
            t.HasCheckConstraint("ck_users_gender", "gender IN (1, 2)");
        });

        b.HasKey(x => x.Id).HasName("pk_users");
        b.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        b.Property(x => x.UserName).HasColumnName("user_name").HasMaxLength(256).IsRequired();
        b.Property(x => x.NormalizedUserName).HasColumnName("normalized_user_name").HasMaxLength(256).IsRequired();
        b.Property(x => x.Email).HasColumnName("email").HasMaxLength(256).IsRequired();
        b.Property(x => x.NormalizedEmail).HasColumnName("normalized_email").HasMaxLength(256).IsRequired();
        b.Property(x => x.EmailConfirmed).HasColumnName("email_confirmed").HasDefaultValue(true);
        b.Property(x => x.PasswordHash).HasColumnName("password_hash");
        b.Property(x => x.SecurityStamp).HasColumnName("security_stamp").HasMaxLength(64).IsRequired();
        b.Property(x => x.ConcurrencyStamp).HasColumnName("concurrency_stamp").HasMaxLength(64).IsRequired().IsConcurrencyToken();
        b.Property(x => x.PhoneNumber).HasColumnName("phone_number").HasMaxLength(32);
        b.Property(x => x.PhoneNumberConfirmed).HasColumnName("phone_number_confirmed").HasDefaultValue(false);
        b.Property(x => x.TwoFactorEnabled).HasColumnName("two_factor_enabled").HasDefaultValue(false);
        b.Property(x => x.LockoutEnd).HasColumnName("lockout_end");
        b.Property(x => x.LockoutEnabled).HasColumnName("lockout_enabled").HasDefaultValue(true);
        b.Property(x => x.AccessFailedCount).HasColumnName("access_failed_count").HasDefaultValue(0);

        b.Property(x => x.FirstNameEn).HasColumnName("first_name_en").HasMaxLength(100).IsRequired();
        b.Property(x => x.LastNameEn).HasColumnName("last_name_en").HasMaxLength(100).IsRequired();
        b.Property(x => x.FirstNameAr).HasColumnName("first_name_ar").HasMaxLength(100).IsRequired();
        b.Property(x => x.LastNameAr).HasColumnName("last_name_ar").HasMaxLength(100).IsRequired();
        b.Property(x => x.JobTitleId).HasColumnName("job_title_id");
        b.Property(x => x.PreferredLanguage).HasColumnName("preferred_language").HasMaxLength(2).IsRequired().HasDefaultValue("ar");
        b.Property(x => x.Gender).HasColumnName("gender").HasConversion<short?>();
        b.Property(x => x.MustChangePassword).HasColumnName("must_change_password").HasDefaultValue(true);
        b.Property(x => x.LastLoginAtUtc).HasColumnName("last_login_at_utc");
        b.Property(x => x.PasswordChangedAtUtc).HasColumnName("password_changed_at_utc");
        b.Property(x => x.IsActive).HasColumnName("is_active").HasDefaultValue(true);
        b.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc");
        b.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc");
        b.Property(x => x.CreatedById).HasColumnName("created_by_id");

        b.Ignore(x => x.FullNameEn);
        b.Ignore(x => x.FullNameAr);

        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.CreatedById)
            .HasConstraintName("fk_users_created_by").OnDelete(DeleteBehavior.SetNull);

        b.HasOne<JobTitle>().WithMany().HasForeignKey(x => x.JobTitleId)
            .HasConstraintName("fk_users_job_titles").OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => x.JobTitleId).HasDatabaseName("ix_users_job_title_id");

        b.HasIndex(x => x.NormalizedUserName).IsUnique().HasDatabaseName("ux_users_normalized_user_name");
        b.HasIndex(x => x.NormalizedEmail).IsUnique().HasDatabaseName("ux_users_normalized_email");
        b.HasIndex(x => x.IsActive).HasDatabaseName("ix_users_is_active");
        b.HasIndex(x => x.CreatedById).HasDatabaseName("ix_users_created_by_id");
    }
}
