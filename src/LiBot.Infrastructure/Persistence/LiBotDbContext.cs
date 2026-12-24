using LiBot.Domain.Identity;
using LiBot.Domain.Inventory;
using LiBot.Domain.Library;
using LiBot.Domain.Job;
using LiBot.Domain.Workflow;
using LiBot.Domain.Common;
using LiBot.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using RobotEntity = LiBot.Domain.Robot.Robot;
using RobotModel = LiBot.Domain.Robot.RobotModel;
using RobotCredential = LiBot.Domain.Robot.RobotCredential;
using MobileDevice = LiBot.Domain.Robot.MobileDevice;
using RobotLog = LiBot.Domain.Robot.RobotLog;

namespace LiBot.Infrastructure.Persistence;

public class LiBotDbContext(DbContextOptions<LiBotDbContext> options) : DbContext(options)
{
    public DbSet<User> Users => Set<User>();
    public DbSet<AuthSession> AuthSessions => Set<AuthSession>();
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();
    public DbSet<Notification> Notifications => Set<Notification>();
    public DbSet<RobotModel> RobotModels => Set<RobotModel>();
    public DbSet<RobotEntity> Robots => Set<RobotEntity>();
    public DbSet<RobotCredential> RobotCredentials => Set<RobotCredential>();
    public DbSet<MobileDevice> MobileDevices => Set<MobileDevice>();
    public DbSet<RobotLog> RobotLogs => Set<RobotLog>();
    public DbSet<BookCategory> BookCategories => Set<BookCategory>();
    public DbSet<Book> Books => Set<Book>();
    public DbSet<BookItem> BookItems => Set<BookItem>();
    public DbSet<LibraryMap> Maps => Set<LibraryMap>();
    public DbSet<Floor> Floors => Set<Floor>();
    public DbSet<Zone> Zones => Set<Zone>();
    public DbSet<Aisle> Aisles => Set<Aisle>();
    public DbSet<Shelf> Shelves => Set<Shelf>();
    public DbSet<ShelfAnchor> ShelfAnchors => Set<ShelfAnchor>();
    public DbSet<ShelfLevel> ShelfLevels => Set<ShelfLevel>();
    public DbSet<Endpoint> Endpoints => Set<Endpoint>();
    public DbSet<EndpointGroup> EndpointGroups => Set<EndpointGroup>();
    public DbSet<EndpointGroupMember> EndpointGroupMembers => Set<EndpointGroupMember>();
    public DbSet<Job> Jobs => Set<Job>();
    public DbSet<JobStep> JobSteps => Set<JobStep>();
    public DbSet<JobEvent> JobEvents => Set<JobEvent>();
    public DbSet<Feedback> Feedback => Set<Feedback>();
    public DbSet<InventoryReport> InventoryReports => Set<InventoryReport>();
    public DbSet<PatrolReport> PatrolReports => Set<PatrolReport>();
    public DbSet<PatrolReportDetail> PatrolReportDetails => Set<PatrolReportDetail>();
    public DbSet<WorkflowDefinition> Workflows => Set<WorkflowDefinition>();
    public DbSet<WorkflowStep> TaskSteps => Set<WorkflowStep>();
    public DbSet<Schedule> Schedules => Set<Schedule>();
    public DbSet<BookIssue> BookIssues => Set<BookIssue>();
    public DbSet<BookIssueDetail> BookIssueDetails => Set<BookIssueDetail>();
    public DbSet<InventoryReportDetail> InventoryReportDetails => Set<InventoryReportDetail>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.Entity<User>(entity =>
        {
            entity.ToTable("ACCOUNT");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Username).HasMaxLength(450);
            entity.Property(x => x.Email).HasMaxLength(450);
            entity.Property(x => x.Status).HasConversion<string>();
        });

        modelBuilder.Entity<AuthSession>(entity =>
        {
            entity.ToTable("AUTH_SESSION");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.TokenHash).HasMaxLength(64).IsFixedLength().IsUnicode(false);
            entity.HasIndex(x => x.TokenHash).IsUnique();
            entity.HasIndex(x => x.AccountId).HasDatabaseName("IX_AUTH_SESSION_ACCOUNT_ID");
            entity.HasIndex(x => x.ExpiresAtUtc).HasDatabaseName("IX_AUTH_SESSION_EXPIRES_AT");
            entity.HasOne<User>().WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Cascade);
        });


        modelBuilder.Entity<AuditLog>(entity =>
        {
            entity.ToTable("AUDIT_LOG");
            entity.HasKey(x => x.Id);
            entity.HasOne<User>().WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.NoAction);
        });

        modelBuilder.Entity<Notification>(entity =>
        {
            entity.ToTable("NOTIFICATION");
            entity.HasKey(x => x.Id);
            entity.HasOne<User>().WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.NoAction);
        });

        modelBuilder.Entity<RobotModel>(entity =>
        {
            entity.ToTable("ROBOT_MODEL");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Code).HasMaxLength(100).IsRequired();
            entity.HasIndex(x => x.Code).IsUnique();
            entity.Property(x => x.Capabilities).IsRequired();
            entity.Property(x => x.DefaultParams).IsRequired();
            entity.Property(x => x.IsActive).HasDefaultValue(true);
        });
        modelBuilder.Entity<RobotEntity>(entity =>
        {
            entity.ToTable("ROBOT");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.SerialNumber).HasMaxLength(450).IsRequired();
            entity.HasIndex(x => x.SerialNumber).IsUnique();
            entity.Property(x => x.ProvisioningState).HasMaxLength(32).IsRequired();
            entity.Property(x => x.LocalizationState).HasMaxLength(32).IsRequired();
            entity.Property(x => x.ConnectionState).HasMaxLength(16).IsRequired();
            entity.HasOne<RobotModel>().WithMany().HasForeignKey(x => x.ModelId).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<LibraryMap>().WithMany().HasForeignKey(x => x.DesiredActiveMapId).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<LibraryMap>().WithMany().HasForeignKey(x => x.ReportedActiveMapId).OnDelete(DeleteBehavior.NoAction);
        });
        modelBuilder.Entity<RobotCredential>(entity =>
        {
            entity.ToTable("ROBOT_CREDENTIAL");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Type).HasMaxLength(50).IsRequired();
            entity.Property(x => x.SecretHash).HasMaxLength(255).IsRequired();
            entity.HasIndex(x => x.RobotId);
            entity.HasOne<RobotEntity>().WithMany().HasForeignKey(x => x.RobotId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<MobileDevice>(entity =>
        {
            entity.ToTable("MOBILE_DEVICE");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.DeviceName).HasMaxLength(120);
            entity.Property(x => x.SecretHash).HasMaxLength(255);
            entity.Property(x => x.PairingCodeHash).HasMaxLength(255);
            entity.HasIndex(x => x.RobotId);
            entity.HasOne<RobotEntity>().WithMany().HasForeignKey(x => x.RobotId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<RobotLog>(entity =>
        {
            entity.ToTable("ROBOT_LOG");
            entity.HasKey(x => x.Id);
            entity.HasOne<RobotEntity>().WithMany().HasForeignKey(x => x.RobotId).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<LibraryMap>().WithMany().HasForeignKey(x => x.MapId).OnDelete(DeleteBehavior.NoAction);
        });

        modelBuilder.Entity<BookCategory>(entity =>
        {
            entity.ToTable("BOOK_CATEGORY");
            entity.HasKey(x => x.Id);
        });
        modelBuilder.Entity<Book>(entity =>
        {
            entity.ToTable("BOOK");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Isbn).HasMaxLength(450);
            entity.HasOne<BookCategory>().WithMany().HasForeignKey(x => x.CategoryId).OnDelete(DeleteBehavior.NoAction);
        });
        modelBuilder.Entity<BookItem>(entity =>
        {
            entity.ToTable("BOOK_ITEM");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Barcode).HasMaxLength(450);
            entity.HasOne<Book>().WithMany().HasForeignKey(x => x.BookId).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<ShelfLevel>().WithMany().HasForeignKey(x => x.ExpectedShelfLevelId).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<ShelfLevel>().WithMany().HasForeignKey(x => x.CurrentShelfLevelId).OnDelete(DeleteBehavior.NoAction);
            entity.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
        });

        modelBuilder.Entity<LibraryMap>(entity =>
        {
            entity.ToTable("MAP");
            entity.HasKey(x => x.Id);
            entity.HasOne<Floor>().WithMany().HasForeignKey(x => x.FloorId).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<RobotEntity>().WithMany().HasForeignKey(x => x.SourceRobotId).OnDelete(DeleteBehavior.NoAction);
            entity.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            entity.Property(x => x.CreatedAtUtc).HasColumnName("created_at");
            entity.Property(x => x.StoragePathPgm).HasColumnName("storage_path_pgm").HasMaxLength(500);
            entity.Property(x => x.StoragePathYaml).HasColumnName("storage_path_yaml").HasMaxLength(500);
            entity.Property(x => x.StoragePathPreview).HasColumnName("storage_path_preview").HasMaxLength(500);
            entity.Property(x => x.ChecksumSha256).HasColumnName("checksum_sha256").HasMaxLength(64);
            entity.Property(x => x.ZonesChecksum).HasColumnName("zones_checksum").HasMaxLength(64);
            entity.Ignore(x => x.UpdatedAtUtc);
        });
        modelBuilder.Entity<Floor>(entity =>
        {
            entity.ToTable("FLOOR");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
        });
        modelBuilder.Entity<Zone>(entity =>
        {
            entity.ToTable("ZONE");
            entity.HasKey(x => x.Id);
            entity.HasOne<LibraryMap>().WithMany().HasForeignKey(x => x.MapId).OnDelete(DeleteBehavior.NoAction);
        });
        modelBuilder.Entity<Aisle>(entity =>
        {
            entity.ToTable("AISLE");
            entity.HasKey(x => x.Id);
            entity.HasOne<Floor>().WithMany().HasForeignKey(x => x.FloorId).OnDelete(DeleteBehavior.NoAction);
            entity.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
        });
        modelBuilder.Entity<Shelf>(entity =>
        {
            entity.ToTable("SHELF");
            entity.HasKey(x => x.Id);
            entity.HasOne<Aisle>().WithMany().HasForeignKey(x => x.AisleId).OnDelete(DeleteBehavior.NoAction);
            entity.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
        });
        modelBuilder.Entity<ShelfAnchor>(entity =>
        {
            entity.ToTable("SHELF_ANCHOR");
            entity.HasKey(x => x.Id);
            entity.HasOne<Shelf>().WithMany().HasForeignKey(x => x.ShelfId).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<LibraryMap>().WithMany().HasForeignKey(x => x.MapId).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<Endpoint>().WithMany().HasForeignKey(x => x.StartEndpointId).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<Endpoint>().WithMany().HasForeignKey(x => x.EndEndpointId).OnDelete(DeleteBehavior.NoAction);
            entity.HasIndex(x => new { x.ShelfId, x.MapId }).IsUnique();
            entity.Ignore(x => x.CreatedAtUtc).Ignore(x => x.UpdatedAtUtc);
        });
        modelBuilder.Entity<ShelfLevel>(entity =>
        {
            entity.ToTable("SHELF_LEVEL");
            entity.HasKey(x => x.Id);
            entity.HasOne<Shelf>().WithMany().HasForeignKey(x => x.ShelfId).OnDelete(DeleteBehavior.NoAction);
            entity.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
        });
        modelBuilder.Entity<Endpoint>(entity =>
        {
            entity.ToTable("ENDPOINT");
            entity.HasKey(x => x.Id);
            entity.HasOne<LibraryMap>().WithMany().HasForeignKey(x => x.MapId).OnDelete(DeleteBehavior.NoAction);
        });
        modelBuilder.Entity<EndpointGroup>(entity =>
        {
            entity.ToTable("ENDPOINT_GROUP");
            entity.HasKey(x => x.Id);
        });
        modelBuilder.Entity<EndpointGroupMember>(entity =>
        {
            entity.ToTable("ENDPOINT_GROUP_MEMBER");
            entity.HasKey(x => x.Id);
            entity.HasOne<EndpointGroup>().WithMany().HasForeignKey(x => x.EndpointGroupId).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<Endpoint>().WithMany().HasForeignKey(x => x.EndpointId).OnDelete(DeleteBehavior.NoAction);
        });
        // CONFIG_BATTERY_ROBOT removed in P2; battery_low_pct moved to ROBOT_MODEL.default_params / ROBOT.param_overrides.

        modelBuilder.Entity<Job>(entity =>
        {
            entity.ToTable("JOB");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.CreatedBy).HasColumnName("create_by");
            entity.HasOne<User>().WithMany().HasForeignKey(x => x.CreatedBy).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<RobotEntity>().WithMany().HasForeignKey(x => x.RobotId).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<WorkflowDefinition>().WithMany().HasForeignKey(x => x.WorkflowId).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<LibraryMap>().WithMany().HasForeignKey(x => x.MapId).OnDelete(DeleteBehavior.NoAction);
        });
        modelBuilder.Entity<JobStep>(entity =>
        {
            entity.ToTable("JOB_STEP");
            entity.HasKey(x => x.Id);
            entity.HasOne<Job>().WithMany().HasForeignKey(x => x.JobId).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<WorkflowStep>().WithMany().HasForeignKey(x => x.WorkflowStepId).OnDelete(DeleteBehavior.NoAction);
            entity.Property(x => x.Configuration).IsRequired();
        });
        modelBuilder.Entity<JobEvent>(entity =>
        {
            entity.ToTable("JOB_EVENT");
            entity.HasKey(x => x.Id);
            entity.Ignore(x => x.EventType);
            entity.HasOne<JobStep>().WithMany().HasForeignKey(x => x.JobStepId).OnDelete(DeleteBehavior.NoAction);
        });
        modelBuilder.Entity<Feedback>(entity =>
        {
            entity.ToTable("FEEDBACK");
            entity.HasKey(x => x.Id);
            entity.HasOne<Job>().WithMany().HasForeignKey(x => x.JobId).OnDelete(DeleteBehavior.NoAction);
        });
        modelBuilder.Entity<InventoryReport>(entity =>
        {
            entity.ToTable("INVENTORY_REPORT");
            entity.HasKey(x => x.Id);
            entity.HasOne<Job>().WithMany().HasForeignKey(x => x.JobId).OnDelete(DeleteBehavior.NoAction);
        });
        modelBuilder.Entity<PatrolReport>(entity =>
        {
            entity.ToTable("PATROL_REPORT");
            entity.HasKey(x => x.Id);
            entity.HasOne<Job>().WithMany().HasForeignKey(x => x.JobId).OnDelete(DeleteBehavior.NoAction);
            entity.Property(x => x.JobName).HasMaxLength(200);
            entity.Property(x => x.ScopeContext).IsRequired();
            entity.Property(x => x.Status)
                .HasConversion(status => WritePatrolReportStatus(status), value => ReadPatrolReportStatus(value))
                .HasMaxLength(16);
        });
        modelBuilder.Entity<PatrolReportDetail>(entity =>
        {
            entity.ToTable("PATROL_REPORT_DETAIL");
            entity.HasKey(x => x.Id);
            entity.HasOne<PatrolReport>().WithMany().HasForeignKey(x => x.ReportId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne<Endpoint>().WithMany().HasForeignKey(x => x.EndpointId).OnDelete(DeleteBehavior.NoAction);
            entity.Property(x => x.EndpointName).HasMaxLength(200);
            entity.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            entity.Property(x => x.FailureReason).HasMaxLength(500);
            entity.Property(x => x.ImageUrl).HasColumnName("image_url").HasMaxLength(500);
            entity.HasIndex(x => x.ReportId);
        });

        modelBuilder.Entity<WorkflowDefinition>(entity =>
        {
            entity.ToTable("WORKFLOW");
            entity.HasKey(x => x.Id);
            entity.Ignore(x => x.IsActive);
            entity.Property(x => x.Type).HasMaxLength(50);
            entity.Property(x => x.Code).HasMaxLength(100);
            entity.HasIndex(x => x.Code).IsUnique().HasFilter("[code] IS NOT NULL");
            entity.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
        });
        modelBuilder.Entity<WorkflowStep>(entity =>
        {
            entity.ToTable("WORKFLOW_STEP");
            entity.HasKey(x => x.Id);
            entity.HasOne<WorkflowDefinition>().WithMany().HasForeignKey(x => x.WorkflowId).OnDelete(DeleteBehavior.NoAction);
        });
        modelBuilder.Entity<Schedule>(entity =>
        {
            entity.ToTable("SCHEDULE");
            entity.HasKey(x => x.Id);
            entity.Ignore(x => x.CreatedBy);
            entity.HasOne<WorkflowDefinition>().WithMany().HasForeignKey(x => x.WorkflowId).OnDelete(DeleteBehavior.NoAction);
        });

        modelBuilder.Entity<BookIssue>(entity =>
        {
            entity.ToTable("BOOK_ISSUE"); entity.HasKey(x => x.Id);
            entity.HasOne<BookIssue>().WithMany().HasForeignKey(x => x.RelatedIssueId).OnDelete(DeleteBehavior.NoAction);
        });
        modelBuilder.Entity<BookIssueDetail>(entity =>
        {
            entity.ToTable("BOOK_ISSUE_DETAIL"); entity.HasKey(x => x.Id);
            entity.HasOne<BookIssue>().WithMany().HasForeignKey(x => x.IssueId).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<BookItem>().WithMany().HasForeignKey(x => x.BookItemId).OnDelete(DeleteBehavior.NoAction);
        });
        modelBuilder.Entity<InventoryReportDetail>(entity =>
        {
            entity.ToTable("INVENTORY_REPORT_DETAIL"); entity.HasKey(x => x.Id);
            entity.Property(x => x.Status).HasConversion<string>();
            entity.Property(x => x.Result).HasConversion<string>().HasMaxLength(20);
            entity.HasOne<InventoryReport>().WithMany().HasForeignKey(x => x.ReportId).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<BookItem>().WithMany().HasForeignKey(x => x.BookItemId).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<ShelfLevel>().WithMany().HasForeignKey(x => x.ExpectedShelfLevelId).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<ShelfLevel>().WithMany().HasForeignKey(x => x.DetectedShelfLevelId).OnDelete(DeleteBehavior.NoAction);
            entity.Property(x => x.QrCode).HasMaxLength(256);
            entity.Property(x => x.ReviewStatus).HasConversion<string>().HasMaxLength(20).HasDefaultValue(InventoryReportDetailReviewStatus.Pending);
            entity.Property(x => x.IsTilted).HasDefaultValue(false);
        });

        // Keep the EF schema limited to the columns defined in the SQL ERD.
        IgnoreAuditColumns<BookCategory, Book, BookItem, Aisle, Floor, Shelf, ShelfLevel, Endpoint,
            EndpointGroup, EndpointGroupMember, Feedback, RobotLog, JobStep, BookIssue, BookIssueDetail,
            InventoryReportDetail>(modelBuilder);
        IgnoreUpdatedAt<AuditLog, Notification, Zone, WorkflowStep, WorkflowStep, InventoryReport, PatrolReport>(modelBuilder);
        IgnoreAuditColumns<RobotLog>(modelBuilder);
        modelBuilder.Entity<JobEvent>().Ignore(x => x.CreatedAtUtc).Ignore(x => x.UpdatedAtUtc);
        modelBuilder.Entity<PatrolReportDetail>().Ignore(x => x.CreatedAtUtc).Ignore(x => x.UpdatedAtUtc);

        ApplySnakeCaseColumnNames(modelBuilder);
        ConfigureLogicalErdColumnNames(modelBuilder);
    }

    private static string WritePatrolReportStatus(PatrolReportStatus status) => status switch
    {
        PatrolReportStatus.Process => "IN_PROGRESS",
        PatrolReportStatus.Complete => "COMPLETED",
        PatrolReportStatus.Fail => "FAILED",
        PatrolReportStatus.PartiallyCompleted => "PARTIAL",
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, "Unknown patrol report status.")
    };

    private static PatrolReportStatus ReadPatrolReportStatus(string value) => value.Trim().ToUpperInvariant() switch
    {
        "IN_PROGRESS" => PatrolReportStatus.Process,
        "COMPLETED" => PatrolReportStatus.Complete,
        "FAILED" => PatrolReportStatus.Fail,
        "PARTIAL" => PatrolReportStatus.PartiallyCompleted,
        _ => throw new InvalidOperationException($"Unknown patrol report status '{value}'.")
    };

    private static void ApplySnakeCaseColumnNames(ModelBuilder modelBuilder)
    {
        foreach (var entityType in modelBuilder.Model.GetEntityTypes())
        {
            foreach (var property in entityType.GetProperties())
                property.SetColumnName(ToSnakeCase(property.Name));
        }
    }

    private static void ConfigureLogicalErdColumnNames(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<User>().Property(x => x.CreatedAtUtc).HasColumnName("created_at");
        modelBuilder.Entity<User>().Property(x => x.UpdatedAtUtc).HasColumnName("updated_at");
        modelBuilder.Entity<User>().Property(x => x.LastLoginAtUtc).HasColumnName("last_login_at");
        modelBuilder.Entity<AuthSession>().Property(x => x.CreatedAtUtc).HasColumnName("created_at");
        modelBuilder.Entity<AuthSession>().Property(x => x.ExpiresAtUtc).HasColumnName("expires_at");
        modelBuilder.Entity<AuthSession>().Property(x => x.RevokedAtUtc).HasColumnName("revoked_at");
        modelBuilder.Entity<AuthSession>().Property(x => x.TokenHash).HasColumnName("token_hash");
        modelBuilder.Entity<AuthSession>().Property(x => x.ReplacedBySessionId).HasColumnName("replaced_by_session_id");
        modelBuilder.Entity<AuditLog>().Property(x => x.CreatedAtUtc).HasColumnName("created_at");
        modelBuilder.Entity<Notification>().Property(x => x.CreatedAtUtc).HasColumnName("created_at");
        modelBuilder.Entity<Zone>().Property(x => x.CreatedAtUtc).HasColumnName("created_at");
        modelBuilder.Entity<LibraryMap>().Property(x => x.CreatedAtUtc).HasColumnName("created_at");
        modelBuilder.Entity<WorkflowStep>().Property(x => x.CreatedAtUtc).HasColumnName("created_at");
        modelBuilder.Entity<InventoryReport>().Property(x => x.CreatedAtUtc).HasColumnName("created_at");
        modelBuilder.Entity<PatrolReport>().Property(x => x.CreatedAtUtc).HasColumnName("created_at");
        modelBuilder.Entity<Schedule>().Property(x => x.CreatedAtUtc).HasColumnName("created_at");
        modelBuilder.Entity<Schedule>().Property(x => x.UpdatedAtUtc).HasColumnName("updated_at");
        modelBuilder.Entity<Schedule>().Property(x => x.LastRunAtUtc).HasColumnName("last_run_at");
        modelBuilder.Entity<Schedule>().Property(x => x.NextRunAtUtc).HasColumnName("next_run_at");
        modelBuilder.Entity<Book>().Property(x => x.Image).HasColumnName("image_url");
        modelBuilder.Entity<BookItem>().Property(x => x.LastInventoryAtUtc).HasColumnName("last_inventory_at");
        modelBuilder.Entity<Job>().Property(x => x.CreatedAtUtc).HasColumnName("create_at");
        modelBuilder.Entity<Job>().Property(x => x.StartedAtUtc).HasColumnName("started_at");
        modelBuilder.Entity<Job>().Property(x => x.CompletedAtUtc).HasColumnName("completed_at");
        modelBuilder.Entity<RobotLog>().Property(x => x.RecordedAtUtc).HasColumnName("record_at");
        modelBuilder.Entity<JobEvent>().Property(x => x.EventTimeUtc).HasColumnName("event_time");
        modelBuilder.Entity<EndpointGroupMember>().Property(x => x.EndpointGroupId).HasColumnName("enpoint_group_id");
        modelBuilder.Entity<InventoryReport>().Property(x => x.TotalShelves).HasColumnName("total_shelfs");
        modelBuilder.Entity<InventoryReport>().Property(x => x.TotalBooksScanned).HasColumnName("total_book_scaned");
    }

    private static string ToSnakeCase(string value)
    {
        var result = new System.Text.StringBuilder(value.Length + 8);
        for (var index = 0; index < value.Length; index++)
        {
            var character = value[index];
            if (char.IsUpper(character) && index > 0 &&
                (char.IsLower(value[index - 1]) || char.IsDigit(value[index - 1]) ||
                 (index + 1 < value.Length && char.IsLower(value[index + 1]))))
                result.Append('_');
            result.Append(char.ToLowerInvariant(character));
        }
        return result.ToString();
    }

    private static void IgnoreAuditColumns<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13, T14, T15, T16>(ModelBuilder modelBuilder)
        where T1 : Entity where T2 : Entity where T3 : Entity where T4 : Entity where T5 : Entity where T6 : Entity
        where T7 : Entity where T8 : Entity where T9 : Entity where T10 : Entity where T11 : Entity where T12 : Entity
        where T13 : Entity where T14 : Entity where T15 : Entity where T16 : Entity
    {
        IgnoreAuditColumns<T1>(modelBuilder); IgnoreAuditColumns<T2>(modelBuilder); IgnoreAuditColumns<T3>(modelBuilder);
        IgnoreAuditColumns<T4>(modelBuilder); IgnoreAuditColumns<T5>(modelBuilder); IgnoreAuditColumns<T6>(modelBuilder);
        IgnoreAuditColumns<T7>(modelBuilder); IgnoreAuditColumns<T8>(modelBuilder); IgnoreAuditColumns<T9>(modelBuilder);
        IgnoreAuditColumns<T10>(modelBuilder); IgnoreAuditColumns<T11>(modelBuilder); IgnoreAuditColumns<T12>(modelBuilder);
        IgnoreAuditColumns<T13>(modelBuilder); IgnoreAuditColumns<T14>(modelBuilder); IgnoreAuditColumns<T15>(modelBuilder);
        IgnoreAuditColumns<T16>(modelBuilder);
    }

    private static void IgnoreAuditColumns<T>(ModelBuilder modelBuilder) where T : Entity
    {
        modelBuilder.Entity<T>().Ignore(x => x.CreatedAtUtc).Ignore(x => x.UpdatedAtUtc);
    }

    private static void IgnoreUpdatedAt<T1, T2, T3, T4, T5, T6, T7>(ModelBuilder modelBuilder)
        where T1 : Entity where T2 : Entity where T3 : Entity where T4 : Entity where T5 : Entity where T6 : Entity where T7 : Entity
    {
        IgnoreUpdatedAt<T1>(modelBuilder); IgnoreUpdatedAt<T2>(modelBuilder); IgnoreUpdatedAt<T3>(modelBuilder);
        IgnoreUpdatedAt<T4>(modelBuilder); IgnoreUpdatedAt<T5>(modelBuilder); IgnoreUpdatedAt<T6>(modelBuilder); IgnoreUpdatedAt<T7>(modelBuilder);
    }

    private static void IgnoreUpdatedAt<T>(ModelBuilder modelBuilder) where T : Entity => modelBuilder.Entity<T>().Ignore(x => x.UpdatedAtUtc);
}
