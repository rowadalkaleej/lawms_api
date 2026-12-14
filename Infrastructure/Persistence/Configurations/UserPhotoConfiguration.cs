namespace Infrastructure.Persistence.Configurations;

/// <summary>lawms.user_photos (feature 02, 04-schema §1). Bytes live here so user queries never load them.</summary>
internal sealed class UserPhotoConfiguration : IEntityTypeConfiguration<UserPhoto>
{
    public void Configure(EntityTypeBuilder<UserPhoto> b)
    {
        b.ToTable("user_photos", t =>
            t.HasCheckConstraint("ck_user_photos_size", $"size_bytes > 0 AND size_bytes <= {UserPhoto.MaxStoredBytes}"));

        b.HasKey(x => x.UserId).HasName("pk_user_photos");
        b.Property(x => x.UserId).HasColumnName("user_id").ValueGeneratedNever();
        b.Property(x => x.Content).HasColumnName("content").IsRequired();
        b.Property(x => x.ContentType).HasColumnName("content_type").HasMaxLength(32).IsRequired().HasDefaultValue("image/webp");
        b.Property(x => x.SizeBytes).HasColumnName("size_bytes");
        b.Property(x => x.Width).HasColumnName("width");
        b.Property(x => x.Height).HasColumnName("height");
        b.Property(x => x.Sha256).HasColumnName("sha256").HasMaxLength(64).IsFixedLength().IsRequired();
        b.Property(x => x.Version).HasColumnName("version").HasMaxLength(32).IsRequired();
        b.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc");
        b.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc");

        b.HasOne<ApplicationUser>().WithOne().HasForeignKey<UserPhoto>(x => x.UserId)
            .HasConstraintName("fk_user_photos_users").OnDelete(DeleteBehavior.Cascade);
    }
}
