using ManufacturingWorks.SharedKernel;
using ManufacturingWorks.Platform.Control;
using ManufacturingWorks.Platform.Integrations;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace ManufacturingWorks.Platform;

public sealed class PlatformDbContext(
    DbContextOptions<PlatformDbContext> options,
    IDataProtectionProvider? protectionProvider = null) : DbContext(options)
{
    public DbSet<Tenant> Tenants => Set<Tenant>();
    public DbSet<Organization> Organizations => Set<Organization>();
    public DbSet<LegalEntity> LegalEntities => Set<LegalEntity>();
    public DbSet<Facility> Facilities => Set<Facility>();
    public DbSet<Warehouse> Warehouses => Set<Warehouse>();
    public DbSet<StorageLocation> StorageLocations => Set<StorageLocation>();
    public DbSet<Department> Departments => Set<Department>();
    public DbSet<DocumentSeries> DocumentSeries => Set<DocumentSeries>();
    public DbSet<AuditRecord> AuditRecords => Set<AuditRecord>();
    public DbSet<AppUser> Users => Set<AppUser>();
    public DbSet<Membership> Memberships => Set<Membership>();
    public DbSet<RoleAssignment> RoleAssignments => Set<RoleAssignment>();
    public DbSet<Invitation> Invitations => Set<Invitation>();
    public DbSet<PasswordResetToken> PasswordResetTokens => Set<PasswordResetToken>();
    public DbSet<ExternalIdentity> ExternalIdentities => Set<ExternalIdentity>();
    public DbSet<OidcLoginCode> OidcLoginCodes => Set<OidcLoginCode>();
    public DbSet<UserSession> Sessions => Set<UserSession>();
    public DbSet<ApprovalBand> ApprovalBands => Set<ApprovalBand>();
    public DbSet<ApprovalBandStep> ApprovalBandSteps => Set<ApprovalBandStep>();
    public DbSet<ApprovalStep> ApprovalSteps => Set<ApprovalStep>();
    public DbSet<Attachment> Attachments => Set<Attachment>();
    public DbSet<TenantSettings> TenantSettings => Set<TenantSettings>();
    public DbSet<WebhookSubscription> WebhookSubscriptions => Set<WebhookSubscription>();
    public DbSet<WebhookDelivery> WebhookDeliveries => Set<WebhookDelivery>();
    public DbSet<WebhookDispatchMark> WebhookDispatchMarks => Set<WebhookDispatchMark>();
    public DbSet<AccountingProvisioningMark> AccountingProvisioningMarks => Set<AccountingProvisioningMark>();
    public DbSet<ProcessedEvent> ProcessedEvents => Set<ProcessedEvent>();
    public DbSet<OutboxLease> OutboxLeases => Set<OutboxLease>();
    public DbSet<ApprovalConfiguration> ApprovalConfigurations => Set<ApprovalConfiguration>();
    public DbSet<ApprovalInstance> ApprovalInstances => Set<ApprovalInstance>();
    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();
    public DbSet<ImportJob> ImportJobs => Set<ImportJob>();
    public DbSet<ServiceAccount> ServiceAccounts => Set<ServiceAccount>();
    public DbSet<ApiKey> ApiKeys => Set<ApiKey>();
    public DbSet<IntegrationRequestLog> IntegrationRequestLogs => Set<IntegrationRequestLog>();
    public DbSet<IntegrationExternalReference> IntegrationExternalReferences => Set<IntegrationExternalReference>();
    public DbSet<IntegrationInboxMessage> IntegrationInboxMessages => Set<IntegrationInboxMessage>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema("platform");

        modelBuilder.Entity<Tenant>(entity =>
        {
            entity.HasIndex(x => x.ProvisioningRequestKey).IsUnique();
        });

        modelBuilder.Entity<Organization>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.Code }).IsUnique();
            entity.HasIndex(x => x.TenantId).IsUnique();
        });

        modelBuilder.Entity<LegalEntity>(entity =>
        {
            entity.Property(x => x.LegalHold).HasDefaultValue(false);
            entity.Property(x => x.IsVatRegistered).HasDefaultValue(false);
            entity.Property(x => x.TaxRegistrationNumber).HasMaxLength(32);
            entity.Property(x => x.TaxOfficeCode).HasMaxLength(8);
            entity.Property(x => x.RegisteredAddress).HasMaxLength(512);
            entity.HasIndex(x => new { x.TenantId, x.Code }).IsUnique();
        });

        modelBuilder.Entity<Facility>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.Code }).IsUnique();
        });

        modelBuilder.Entity<Warehouse>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.Code }).IsUnique();
        });

        modelBuilder.Entity<StorageLocation>(entity =>
        {
            entity.HasIndex(x => new { x.WarehouseId, x.Code }).IsUnique();
            entity.HasIndex(x => new { x.WarehouseId, x.IsDefault }).IsUnique().HasFilter("is_default");
            entity.Property(x => x.Zone).HasMaxLength(32);
            entity.Property(x => x.CapacityQuantity).HasPrecision(18, 6);
        });

        modelBuilder.Entity<Department>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.Code }).IsUnique();
        });

        modelBuilder.Entity<DocumentSeries>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.Module, x.DocumentType, x.LegalEntityId, x.Year }).IsUnique();
        });

        modelBuilder.Entity<AuditRecord>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.OccurredAt });
            entity.HasIndex(x => new { x.TenantId, x.OccurredAt, x.Id });
            entity.HasIndex(x => x.CorrelationId);
            entity.Property(x => x.Actor).HasMaxLength(96);
            entity.Property(x => x.BeforeJson).HasColumnType("jsonb");
            entity.Property(x => x.AfterJson).HasColumnType("jsonb");
        });

        modelBuilder.Entity<AppUser>(entity =>
        {
            entity.HasIndex(x => x.Email).IsUnique();
        });

        modelBuilder.Entity<Membership>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.UserId }).IsUnique();
            entity.HasIndex(x => new { x.UserId, x.Status });
        });

        modelBuilder.Entity<RoleAssignment>(entity =>
        {
            entity.Property(x => x.EffectiveFrom).HasDefaultValueSql("now()");
            entity.HasIndex(x => new { x.MembershipId, x.RoleCode });
            entity.HasIndex(x => new { x.RoleCode, x.ScopeType, x.ScopeId });
        });

        modelBuilder.Entity<Invitation>(entity =>
        {
            entity.HasIndex(x => x.TokenHash).IsUnique();
            entity.HasIndex(x => new { x.TenantId, x.Email });
        });

        modelBuilder.Entity<PasswordResetToken>(entity =>
        {
            entity.Property(x => x.TokenHash).HasMaxLength(64);
            entity.Property(x => x.RequestedByIp).HasMaxLength(64);
            entity.HasIndex(x => x.TokenHash).IsUnique();
            entity.HasIndex(x => x.UserId).IsUnique().HasFilter("consumed_at IS NULL");
            entity.HasIndex(x => new { x.UserId, x.ExpiresAt });
        });

        modelBuilder.Entity<ExternalIdentity>(entity =>
        {
            entity.HasIndex(x => new { x.Provider, x.Subject }).IsUnique();
            entity.HasIndex(x => x.UserId);
            entity.Property(x => x.Provider).HasMaxLength(512);
            entity.Property(x => x.Subject).HasMaxLength(255);
        });

        modelBuilder.Entity<OidcLoginCode>(entity =>
        {
            entity.HasIndex(x => x.CodeHash).IsUnique();
        });

        modelBuilder.Entity<UserSession>(entity =>
        {
            entity.HasIndex(x => x.RefreshTokenHash).IsUnique();
            entity.HasIndex(x => new { x.UserId, x.RevokedAt });
            entity.HasIndex(x => x.MembershipId);
        });

        modelBuilder.Entity<Attachment>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.EntityType, x.EntityId });
            entity.HasIndex(x => x.StorageKey).IsUnique();
        });

        modelBuilder.Entity<TenantSettings>(entity =>
        {
            entity.HasKey(x => x.TenantId);
            entity.Property(x => x.AttachmentMimeAllowlist).HasColumnType("text[]");
            entity.Property(x => x.AuditRetentionYears).HasDefaultValue(global::ManufacturingWorks.Platform.TenantSettings.DefaultAuditRetentionYears);
            entity.ToTable("tenant_settings", table => table.HasCheckConstraint(
                "tenant_settings_audit_retention_years_check",
                "audit_retention_years BETWEEN 1 AND 30"));
        });

        modelBuilder.Entity<WebhookSubscription>(entity =>
        {
            entity.Property(x => x.Name).HasMaxLength(80);
            entity.Property(x => x.Url).HasMaxLength(2048);
            entity.Property(x => x.Secret).HasMaxLength(1024);
            entity.Property(x => x.Secret).HasConversion(
                new WebhookSecretValueConverter(
                    protectionProvider?.CreateProtector("ManufacturingWorks.Platform.WebhookSecret")));
            entity.Property(x => x.EventTypes).HasColumnType("text[]");
            entity.HasIndex(x => new { x.TenantId, x.CreatedAt });
        });

        modelBuilder.Entity<WebhookDelivery>(entity =>
        {
            entity.Property(x => x.Module).HasMaxLength(64);
            entity.Property(x => x.EventType).HasMaxLength(128);
            entity.Property(x => x.CorrelationId).HasMaxLength(128);
            entity.Property(x => x.Status).HasMaxLength(16);
            entity.Property(x => x.LastError).HasMaxLength(1000);
            entity.Property(x => x.Sandbox).HasDefaultValue(false);
            entity.HasIndex(x => new { x.SubscriptionId, x.Module, x.EventId })
                .IsUnique()
                .HasFilter("replay_of_delivery_id IS NULL");
            entity.HasIndex(x => new { x.TenantId, x.EventId });
            entity.HasIndex(x => new { x.Status, x.NextAttemptAt });
            entity.HasIndex(x => new { x.TenantId, x.CreatedAt });
            entity.HasIndex(x => new { x.TenantId, x.SubscriptionId, x.CreatedAt });
            entity.HasOne<WebhookSubscription>()
                .WithMany()
                .HasForeignKey(x => x.SubscriptionId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<WebhookDispatchMark>(entity =>
        {
            entity.HasKey(x => new { x.TenantId, x.Module, x.EventId });
            entity.Property(x => x.Module).HasMaxLength(64);
            entity.Property(x => x.EventType).HasMaxLength(128);
            entity.Property(x => x.Outcome).HasMaxLength(32).HasDefaultValue(WebhookDispatchOutcome.Evaluated);
            entity.Property(x => x.FailureReason).HasMaxLength(1000);
        });

        modelBuilder.Entity<AccountingProvisioningMark>(entity =>
        {
            entity.HasKey(x => new { x.TenantId, x.LegalEntityId });
        });

        modelBuilder.Entity<ProcessedEvent>(entity =>
        {
            entity.HasKey(x => new { x.TenantId, x.Consumer, x.EventId });
            entity.Property(x => x.Consumer).HasMaxLength(64);
            entity.Property(x => x.PayloadHash).HasMaxLength(64);
            entity.HasIndex(x => x.ProcessedAt);
        });

        modelBuilder.Entity<OutboxLease>(entity =>
        {
            entity.HasKey(x => new { x.TenantId, x.Module, x.EventId });
            entity.Property(x => x.Module).HasMaxLength(64);
            entity.Property(x => x.Owner).HasMaxLength(64);
            entity.HasIndex(x => x.LeaseUntil);
        });

        modelBuilder.Entity<ApprovalConfiguration>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.DocumentType })
                .IsUnique()
                .HasFilter("is_active")
                .HasDatabaseName("ix_approval_configurations_active");
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.DocumentType, x.EffectiveFrom })
                .HasDatabaseName("ix_approval_configurations_lookup");
            entity.Property(x => x.DocumentType).HasMaxLength(64);
            entity.Property(x => x.ApproverRoleCode).HasMaxLength(64);
            entity.Property(x => x.Threshold).HasPrecision(18, 4);
        });

        modelBuilder.Entity<OutboxMessage>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.DispatchedAt, x.OccurredAt });
            entity.HasIndex(x => new { x.DispatchedAt, x.OccurredAt });
            entity.Property(x => x.Type).HasMaxLength(64);
            entity.Property(x => x.CorrelationId).HasMaxLength(128);
        });

        modelBuilder.Entity<ApprovalBand>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.DocumentType, x.MinAmount, x.EffectiveFrom }).IsUnique();
            entity.Property(x => x.DocumentType).HasMaxLength(64);
            entity.Property(x => x.MinAmount).HasPrecision(18, 4);
        });

        modelBuilder.Entity<ApprovalBandStep>(entity =>
        {
            entity.HasIndex(x => new { x.BandId, x.StepOrder }).IsUnique();
            entity.Property(x => x.ApproverRoleCode).HasMaxLength(64);
        });

        modelBuilder.Entity<ApprovalStep>(entity =>
        {
            entity.HasIndex(x => new { x.InstanceId, x.StepOrder }).IsUnique();
            entity.Property(x => x.ApproverRoleCode).HasMaxLength(64);
            entity.Property(x => x.Status).HasMaxLength(16);
            entity.Property(x => x.Reason).HasMaxLength(512);
        });

        modelBuilder.Entity<ApprovalInstance>(entity =>
        {
            entity.HasIndex(x => new { x.TenantId, x.DocumentType, x.DocumentId, x.InstanceNumber })
                .IsUnique()
                .HasDatabaseName("ix_approval_instances_number");
            entity.HasIndex(x => new { x.TenantId, x.LegalEntityId, x.DocumentType, x.DocumentId })
                .HasDatabaseName("ix_approval_instances_document");
            entity.HasIndex(x => new { x.TenantId, x.Status, x.CreatedAt })
                .HasDatabaseName("ix_approval_instances_inbox");
            entity.Property(x => x.DocumentType).HasMaxLength(64);
            entity.Property(x => x.Currency).HasMaxLength(3);
            entity.Property(x => x.Status).HasMaxLength(16);
            entity.Property(x => x.Amount).HasPrecision(18, 4);
            entity.Property(x => x.Reason).HasMaxLength(512);
        });

        modelBuilder.Entity<ImportJob>(entity =>
        {
            entity.Property(x => x.Kind).HasMaxLength(64);
            entity.Property(x => x.Status).HasMaxLength(16);
            entity.Property(x => x.FileName).HasMaxLength(255);
            entity.Property(x => x.CommitIdempotencyKey).HasMaxLength(200);
            entity.Property(x => x.Payload).HasColumnType("text");
            entity.Property(x => x.IssuesJson).HasColumnType("jsonb");
            entity.HasIndex(x => new { x.TenantId, x.CreatedAt });
            entity.HasIndex(x => new { x.TenantId, x.CommitIdempotencyKey })
                .IsUnique()
                .HasFilter("commit_idempotency_key IS NOT NULL");
        });

        modelBuilder.Entity<ServiceAccount>(entity =>
        {
            entity.Property(x => x.Name).HasMaxLength(120);
            entity.Property(x => x.Description).HasMaxLength(500);
            entity.Property(x => x.Status).HasMaxLength(16);
            entity.Property(x => x.Permissions).HasColumnType("text[]");
            entity.Property(x => x.LegalEntityIds).HasColumnType("uuid[]");
            entity.Property(x => x.AllowedIpRanges).HasColumnType("text[]");
            entity.HasIndex(x => new { x.TenantId, x.Id });
            entity.HasIndex(x => new { x.TenantId, x.Status });
            entity.HasOne<Tenant>()
                .WithMany()
                .HasForeignKey(x => x.TenantId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<ApiKey>(entity =>
        {
            entity.Property(x => x.Name).HasMaxLength(120);
            entity.Property(x => x.KeyPrefix).HasMaxLength(128);
            entity.Property(x => x.KeyHash).HasMaxLength(64);
            entity.HasIndex(x => new { x.TenantId, x.KeyPrefix }).IsUnique();
            entity.HasIndex(x => new { x.TenantId, x.KeyHash }).IsUnique();
            entity.HasIndex(x => new { x.TenantId, x.ServiceAccountId });
            entity.HasOne<Tenant>()
                .WithMany()
                .HasForeignKey(x => x.TenantId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<ServiceAccount>()
                .WithMany()
                .HasForeignKey(x => x.ServiceAccountId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<IntegrationRequestLog>(entity =>
        {
            entity.Property(x => x.Method).HasMaxLength(16);
            entity.Property(x => x.Path).HasMaxLength(2048);
            entity.HasIndex(x => new { x.TenantId, x.OccurredAt, x.Id });
            entity.HasIndex(x => new { x.TenantId, x.ApiKeyId });
            entity.HasIndex(x => new { x.TenantId, x.ServiceAccountId });
            entity.HasOne<Tenant>()
                .WithMany()
                .HasForeignKey(x => x.TenantId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<ApiKey>()
                .WithMany()
                .HasForeignKey(x => x.ApiKeyId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<ServiceAccount>()
                .WithMany()
                .HasForeignKey(x => x.ServiceAccountId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<IntegrationExternalReference>(entity =>
        {
            entity.Property(x => x.Module).HasMaxLength(64);
            entity.Property(x => x.EntityType).HasMaxLength(128);
            entity.Property(x => x.ExternalSystem).HasMaxLength(128);
            entity.Property(x => x.ExternalId).HasMaxLength(256);
            entity.HasIndex(x => new { x.TenantId, x.Module, x.EntityType, x.ExternalSystem, x.ExternalId })
                .IsUnique()
                .HasDatabaseName("ix_integration_external_references_mapping");
            entity.HasIndex(x => new { x.TenantId, x.ExternalSystem, x.EntityType, x.ExternalId })
                .HasDatabaseName("ix_integration_external_references_resolve");
            entity.HasIndex(x => new { x.TenantId, x.EntityType, x.EntityId })
                .HasDatabaseName("ix_integration_external_references_entity");
            entity.HasOne<Tenant>()
                .WithMany()
                .HasForeignKey(x => x.TenantId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<IntegrationInboxMessage>(entity =>
        {
            entity.Property(x => x.Source).HasMaxLength(128);
            entity.Property(x => x.ExternalId).HasMaxLength(256);
            entity.Property(x => x.IdempotencyKey).HasMaxLength(256);
            entity.Property(x => x.PayloadHash).HasMaxLength(64);
            entity.Property(x => x.Payload).HasColumnType("text");
            entity.Property(x => x.Status).HasMaxLength(16);
            entity.Property(x => x.ResponseJson).HasColumnType("text");
            entity.Property(x => x.Error).HasMaxLength(1000);
            entity.HasIndex(x => new { x.TenantId, x.Source, x.IdempotencyKey })
                .IsUnique()
                .HasFilter("idempotency_key IS NOT NULL")
                .HasDatabaseName("ix_integration_inbox_messages_idempotency_key");
            entity.HasIndex(x => new { x.TenantId, x.Source, x.ExternalId })
                .IsUnique()
                .HasFilter("external_id IS NOT NULL")
                .HasDatabaseName("ix_integration_inbox_messages_external_id");
            entity.HasIndex(x => new { x.TenantId, x.ReceivedAt, x.Id })
                .HasDatabaseName("ix_integration_inbox_messages_received");
            entity.ToTable("integration_inbox_messages", table => table.HasCheckConstraint(
                "integration_inbox_messages_key_required",
                "idempotency_key IS NOT NULL OR external_id IS NOT NULL"));
            entity.HasOne<Tenant>()
                .WithMany()
                .HasForeignKey(x => x.TenantId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<Department>().HasIndex(x => new { x.TenantId, x.Id });
        modelBuilder.Entity<Facility>().HasIndex(x => new { x.TenantId, x.Id });
        modelBuilder.Entity<Invitation>().HasIndex(x => new { x.TenantId, x.Id });
        modelBuilder.Entity<LegalEntity>().HasIndex(x => new { x.TenantId, x.Id });
        modelBuilder.Entity<Membership>().HasIndex(x => new { x.TenantId, x.Id });
        modelBuilder.Entity<Organization>().HasIndex(x => new { x.TenantId, x.Id });
        modelBuilder.Entity<StorageLocation>().HasIndex(x => new { x.TenantId, x.Id });
        modelBuilder.Entity<Warehouse>().HasIndex(x => new { x.TenantId, x.Id });

        foreach (var entityType in modelBuilder.Model.GetEntityTypes())
        {
            if (entityType.FindProperty("Version") is { ClrType: var type } version && type == typeof(int))
            {
                version.IsConcurrencyToken = true;
            }
        }

        SnakeCaseNaming.Apply(modelBuilder);
    }
}
