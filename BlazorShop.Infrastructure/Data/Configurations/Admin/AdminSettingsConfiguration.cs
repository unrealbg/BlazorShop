namespace BlazorShop.Infrastructure.Data.Configurations.Admin
{
    using BlazorShop.Domain.Constants;
    using BlazorShop.Domain.Entities;

    using Microsoft.EntityFrameworkCore;
    using Microsoft.EntityFrameworkCore.Metadata.Builders;

    public class AdminSettingsConfiguration : IEntityTypeConfiguration<AdminSettings>
    {
        public void Configure(EntityTypeBuilder<AdminSettings> builder)
        {
            builder.ToTable("AdminSettings", table =>
            {
                table.HasCheckConstraint(
                    "CK_AdminSettings_StandardShippingFee_NonNegative",
                    "\"StandardShippingFee\" >= 0");
                table.HasCheckConstraint(
                    "CK_AdminSettings_FreeShippingThreshold_Positive",
                    "\"FreeShippingThreshold\" IS NULL OR \"FreeShippingThreshold\" > 0");
            });

            // The database defaults serve existing rows and an older API that does not know the columns.
            // ValueGeneratedNever makes EF always send its own value, so 0 and null are stored as given.
            builder.Property(settings => settings.StandardShippingFee)
                .HasPrecision(18, 2)
                .HasDefaultValue(ShippingConstraints.DefaultStandardShippingFee)
                .ValueGeneratedNever();

            builder.Property(settings => settings.FreeShippingThreshold)
                .HasPrecision(18, 2)
                .HasDefaultValue(ShippingConstraints.DefaultFreeShippingThreshold)
                .ValueGeneratedNever();

            builder.Property(settings => settings.StoreName)
                .HasMaxLength(160)
                .IsRequired();

            builder.Property(settings => settings.StoreSupportEmail)
                .HasMaxLength(256);

            builder.Property(settings => settings.StoreSupportPhone)
                .HasMaxLength(64);

            builder.Property(settings => settings.DefaultCurrency)
                .HasMaxLength(3)
                .IsRequired();

            builder.Property(settings => settings.DefaultCulture)
                .HasMaxLength(16)
                .IsRequired();

            builder.Property(settings => settings.MaintenanceMessage)
                .HasMaxLength(1000);

            builder.Property(settings => settings.DefaultShippingStatus)
                .HasMaxLength(64)
                .IsRequired();

            builder.Property(settings => settings.OrderReferencePrefix)
                .HasMaxLength(16)
                .IsRequired();

            builder.Property(settings => settings.SmtpHost)
                .HasMaxLength(256);

            builder.Property(settings => settings.SmtpFromEmail)
                .HasMaxLength(256);

            builder.Property(settings => settings.SmtpFromDisplayName)
                .HasMaxLength(160);

            builder.Property(settings => settings.UpdatedByUserId)
                .HasMaxLength(450);

            builder.Property(settings => settings.UpdatedOn)
                .HasColumnType("timestamp with time zone")
                .HasDefaultValueSql("CURRENT_TIMESTAMP");
        }
    }
}
