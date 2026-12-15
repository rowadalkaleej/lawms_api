namespace Infrastructure.Persistence.Configurations;

internal sealed class UserRoleConfiguration : IEntityTypeConfiguration<IdentityUserRole<Guid>>
{
    public void Configure(EntityTypeBuilder<IdentityUserRole<Guid>> b)
    {
        b.ToTable("user_roles", t =>
            t.HasCheckConstraint("ck_user_roles_source", "source IN ('direct','job_title')"));
        b.HasKey(x => new { x.UserId, x.RoleId }).HasName("pk_user_roles");
        b.Property(x => x.UserId).HasColumnName("user_id");
        b.Property(x => x.RoleId).HasColumnName("role_id");
        // Feature 03: where the row comes from (shadow property; Identity's own code never sets it → 'direct').
        b.Property<string>(RoleSources.PropertyName).HasColumnName("source").HasMaxLength(20).IsRequired()
            .HasDefaultValue(RoleSources.Direct);

        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.UserId)
            .HasConstraintName("fk_user_roles_users").OnDelete(DeleteBehavior.Cascade);
        // RESTRICT: a role with members cannot be deleted (Role.HasMembers).
        b.HasOne<ApplicationRole>().WithMany().HasForeignKey(x => x.RoleId)
            .HasConstraintName("fk_user_roles_roles").OnDelete(DeleteBehavior.Restrict);

        b.HasIndex(x => x.RoleId).HasDatabaseName("ix_user_roles_role_id");
    }
}

internal sealed class RoleClaimConfiguration : IEntityTypeConfiguration<ApplicationRoleClaim>
{
    public void Configure(EntityTypeBuilder<ApplicationRoleClaim> b)
    {
        b.ToTable("role_claims");
        b.HasKey(x => x.Id).HasName("pk_role_claims");
        b.Property(x => x.Id).HasColumnName("id").UseIdentityByDefaultColumn();
        b.Property(x => x.RoleId).HasColumnName("role_id");
        b.Property(x => x.ClaimType).HasColumnName("claim_type").HasMaxLength(64).IsRequired();
        b.Property(x => x.ClaimValue).HasColumnName("claim_value").HasMaxLength(128).IsRequired();
        b.Property(x => x.Group).HasColumnName("group").HasMaxLength(64).IsRequired();
        b.Property(x => x.DisplayName).HasColumnName("display_name").HasMaxLength(256).IsRequired();
        b.Property(x => x.Description).HasColumnName("description").HasMaxLength(1000);

        b.HasOne<ApplicationRole>().WithMany().HasForeignKey(x => x.RoleId)
            .HasConstraintName("fk_role_claims_roles").OnDelete(DeleteBehavior.Cascade);

        b.HasIndex(x => new { x.RoleId, x.ClaimType, x.ClaimValue }).IsUnique().HasDatabaseName("ux_role_claims_role_type_value");
        b.HasIndex(x => new { x.ClaimType, x.ClaimValue }).HasDatabaseName("ix_role_claims_type_value");
    }
}

internal sealed class UserClaimConfiguration : IEntityTypeConfiguration<IdentityUserClaim<Guid>>
{
    public void Configure(EntityTypeBuilder<IdentityUserClaim<Guid>> b)
    {
        b.ToTable("user_claims");
        b.HasKey(x => x.Id).HasName("pk_user_claims");
        b.Property(x => x.Id).HasColumnName("id").UseIdentityByDefaultColumn();
        b.Property(x => x.UserId).HasColumnName("user_id");
        b.Property(x => x.ClaimType).HasColumnName("claim_type").HasMaxLength(64);
        b.Property(x => x.ClaimValue).HasColumnName("claim_value").HasMaxLength(256);
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.UserId)
            .HasConstraintName("fk_user_claims_users").OnDelete(DeleteBehavior.Cascade);
        b.HasIndex(x => x.UserId).HasDatabaseName("ix_user_claims_user_id");
    }
}

internal sealed class UserLoginConfiguration : IEntityTypeConfiguration<IdentityUserLogin<Guid>>
{
    public void Configure(EntityTypeBuilder<IdentityUserLogin<Guid>> b)
    {
        b.ToTable("user_logins");
        b.HasKey(x => new { x.LoginProvider, x.ProviderKey }).HasName("pk_user_logins");
        b.Property(x => x.LoginProvider).HasColumnName("login_provider").HasMaxLength(128);
        b.Property(x => x.ProviderKey).HasColumnName("provider_key").HasMaxLength(128);
        b.Property(x => x.ProviderDisplayName).HasColumnName("provider_display_name").HasMaxLength(128);
        b.Property(x => x.UserId).HasColumnName("user_id");
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.UserId)
            .HasConstraintName("fk_user_logins_users").OnDelete(DeleteBehavior.Cascade);
        b.HasIndex(x => x.UserId).HasDatabaseName("ix_user_logins_user_id");
    }
}

internal sealed class UserTokenConfiguration : IEntityTypeConfiguration<IdentityUserToken<Guid>>
{
    public void Configure(EntityTypeBuilder<IdentityUserToken<Guid>> b)
    {
        b.ToTable("user_tokens");
        b.HasKey(x => new { x.UserId, x.LoginProvider, x.Name }).HasName("pk_user_tokens");
        b.Property(x => x.UserId).HasColumnName("user_id");
        b.Property(x => x.LoginProvider).HasColumnName("login_provider").HasMaxLength(128);
        b.Property(x => x.Name).HasColumnName("name").HasMaxLength(128);
        b.Property(x => x.Value).HasColumnName("value");
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.UserId)
            .HasConstraintName("fk_user_tokens_users").OnDelete(DeleteBehavior.Cascade);
    }
}
