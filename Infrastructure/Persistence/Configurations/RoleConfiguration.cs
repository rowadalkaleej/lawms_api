namespace Infrastructure.Persistence.Configurations;

internal sealed class RoleConfiguration : IEntityTypeConfiguration<ApplicationRole>
{
    public void Configure(EntityTypeBuilder<ApplicationRole> b)
    {
        b.ToTable("roles", t => t.HasCheckConstraint("ck_roles_name_format", "name ~ '^[a-z][a-z0-9_]{2,63}$'"));

        b.HasKey(x => x.Id).HasName("pk_roles");
        b.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        b.Property(x => x.Name).HasColumnName("name").HasMaxLength(64).IsRequired();
        b.Property(x => x.NormalizedName).HasColumnName("normalized_name").HasMaxLength(64).IsRequired();
        b.Property(x => x.ConcurrencyStamp).HasColumnName("concurrency_stamp").HasMaxLength(64).IsConcurrencyToken();
        b.Property(x => x.NameEn).HasColumnName("name_en").HasMaxLength(128).IsRequired();
        b.Property(x => x.NameAr).HasColumnName("name_ar").HasMaxLength(128).IsRequired();
        b.Property(x => x.DescriptionEn).HasColumnName("description_en").HasMaxLength(512);
        b.Property(x => x.DescriptionAr).HasColumnName("description_ar").HasMaxLength(512);
        b.Property(x => x.IsSystem).HasColumnName("is_system").HasDefaultValue(false);
        b.Property(x => x.SortOrder).HasColumnName("sort_order").HasDefaultValue(0);
        b.Property(x => x.IsActive).HasColumnName("is_active").HasDefaultValue(true);
        b.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc");
        b.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc");

        b.HasIndex(x => x.NormalizedName).IsUnique().HasDatabaseName("ux_roles_normalized_name");
    }
}
