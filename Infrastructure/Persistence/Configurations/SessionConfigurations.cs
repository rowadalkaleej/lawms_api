namespace Infrastructure.Persistence.Configurations;

internal sealed class UserSessionConfiguration : IEntityTypeConfiguration<UserSession>
{
    public void Configure(EntityTypeBuilder<UserSession> b)
    {
        b.ToTable("user_sessions", t =>
        {
            t.HasCheckConstraint("ck_user_sessions_absolute_after_creation", "absolute_expires_at_utc > created_at_utc");
            t.HasCheckConstraint("ck_user_sessions_revoke_reason_with_date", "(revoked_at_utc IS NULL) = (revoke_reason IS NULL)");
        });
        b.HasKey(x => x.Id).HasName("pk_user_sessions");
        b.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        b.Property(x => x.UserId).HasColumnName("user_id");
        b.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc");
        b.Property(x => x.AbsoluteExpiresAtUtc).HasColumnName("absolute_expires_at_utc");
        b.Property(x => x.LastUsedAtUtc).HasColumnName("last_used_at_utc");
        b.Property(x => x.CreatedIp).HasColumnName("created_ip").HasMaxLength(50);
        b.Property(x => x.LastIp).HasColumnName("last_ip").HasMaxLength(50);
        b.Property(x => x.UserAgent).HasColumnName("user_agent").HasMaxLength(500);
        b.Property(x => x.RevokedAtUtc).HasColumnName("revoked_at_utc");
        b.Property(x => x.RevokeReason).HasColumnName("revoke_reason").HasConversion<string>().HasMaxLength(30);
        b.Ignore(x => x.IsRevoked);

        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.UserId)
            .HasConstraintName("fk_user_sessions_users").OnDelete(DeleteBehavior.Cascade);

        b.HasIndex(x => new { x.UserId, x.CreatedAtUtc }).HasFilter("revoked_at_utc IS NULL")
            .HasDatabaseName("ix_user_sessions_user_active");
        b.HasIndex(x => x.AbsoluteExpiresAtUtc).HasDatabaseName("ix_user_sessions_absolute_expiry");
    }
}

internal sealed class RefreshTokenConfiguration : IEntityTypeConfiguration<RefreshToken>
{
    public void Configure(EntityTypeBuilder<RefreshToken> b)
    {
        b.ToTable("refresh_tokens", t =>
            t.HasCheckConstraint("ck_refresh_tokens_expiry_after_issue", "expires_at_utc > issued_at_utc"));
        b.HasKey(x => x.Id).HasName("pk_refresh_tokens");
        b.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        b.Property(x => x.SessionId).HasColumnName("session_id");
        b.Property(x => x.TokenHash).HasColumnName("token_hash").HasColumnType("char(64)").IsRequired();
        b.Property(x => x.IssuedAtUtc).HasColumnName("issued_at_utc");
        b.Property(x => x.ExpiresAtUtc).HasColumnName("expires_at_utc");
        b.Property(x => x.UsedAtUtc).HasColumnName("used_at_utc");
        b.Property(x => x.RevokedAtUtc).HasColumnName("revoked_at_utc");
        b.Property(x => x.RevokeReason).HasColumnName("revoke_reason").HasConversion<string>().HasMaxLength(30);
        b.Property(x => x.ReplacedById).HasColumnName("replaced_by_id");
        b.Property(x => x.IssuedIp).HasColumnName("issued_ip").HasMaxLength(50);
        b.Property(x => x.GraceUsedAtUtc).HasColumnName("grace_used_at_utc");
        b.Ignore(x => x.IsRevoked);

        b.HasOne<UserSession>().WithMany().HasForeignKey(x => x.SessionId)
            .HasConstraintName("fk_refresh_tokens_user_sessions").OnDelete(DeleteBehavior.Cascade);
        b.HasOne<RefreshToken>().WithMany().HasForeignKey(x => x.ReplacedById)
            .HasConstraintName("fk_refresh_tokens_replaced_by").OnDelete(DeleteBehavior.SetNull);

        b.HasIndex(x => x.TokenHash).IsUnique().HasDatabaseName("ux_refresh_tokens_token_hash");
        // Exactly one active token per session, even under a race (R10).
        b.HasIndex(x => x.SessionId).IsUnique().HasFilter("revoked_at_utc IS NULL")
            .HasDatabaseName("ux_refresh_tokens_session_active");
        b.HasIndex(x => x.ExpiresAtUtc).HasDatabaseName("ix_refresh_tokens_expires_at");
        b.HasIndex(x => x.ReplacedById).HasDatabaseName("ix_refresh_tokens_replaced_by_id");
    }
}
