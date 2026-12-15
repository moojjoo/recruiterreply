using Microsoft.EntityFrameworkCore;
using RecruiterReply.Entities;

namespace RecruiterReply.Data;

public class RecruiterReplyDbContext : DbContext
{
    public RecruiterReplyDbContext(DbContextOptions<RecruiterReplyDbContext> options)
        : base(options)
    {
    }

    public DbSet<ConsentAuditEventEntity> ConsentAuditEvents => Set<ConsentAuditEventEntity>();
    public DbSet<PasswordRecoveryEntity> PasswordRecoveries => Set<PasswordRecoveryEntity>();
    public DbSet<UserEntity> Users => Set<UserEntity>();
    public DbSet<UserIdentityEntity> UserIdentities => Set<UserIdentityEntity>();
    public DbSet<OrganizationEntity> Organizations => Set<OrganizationEntity>();
    public DbSet<OrganizationMemberEntity> OrganizationMembers => Set<OrganizationMemberEntity>();
    public DbSet<MessageEntity> Messages => Set<MessageEntity>();
    public DbSet<MessageAnalysisEntity> MessageAnalyses => Set<MessageAnalysisEntity>();
    public DbSet<GeneratedReplyEntity> GeneratedReplies => Set<GeneratedReplyEntity>();
    public DbSet<OpportunityEntity> Opportunities => Set<OpportunityEntity>();
    public DbSet<OfferComparisonEntity> OfferComparisons => Set<OfferComparisonEntity>();
    public DbSet<ComparisonItemEntity> ComparisonItems => Set<ComparisonItemEntity>();
    public DbSet<GmailConnectionEntity> GmailConnections => Set<GmailConnectionEntity>();
    public DbSet<UsageRecordEntity> UsageRecords => Set<UsageRecordEntity>();
    public DbSet<CareerProfileEntity> CareerProfiles => Set<CareerProfileEntity>();
    public DbSet<CareerAgentProfileEntity> CareerAgentProfiles => Set<CareerAgentProfileEntity>();
    public DbSet<SupportTicketEntity> SupportTickets => Set<SupportTicketEntity>();
    public DbSet<RecruiterThreadEntity> RecruiterThreads => Set<RecruiterThreadEntity>();
    public DbSet<RecruiterEmailEntity> RecruiterEmails => Set<RecruiterEmailEntity>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<ConsentAuditEventEntity>(entity =>
        {
            entity.ToTable("consent_audit_events");
            entity.HasKey(e => e.EventId);
            entity.Property(e => e.EventId).HasColumnName("event_id");
            entity.Property(e => e.ConsentId).HasColumnName("consent_id");
            entity.Property(e => e.Action).HasColumnName("action").HasMaxLength(16).IsRequired();
            entity.Property(e => e.AnalyticsEnabled).HasColumnName("analytics_enabled");
            entity.Property(e => e.PolicyVersion).HasColumnName("policy_version");
            entity.Property(e => e.CreatedAt).HasColumnName("created_at");
            entity.HasIndex(e => e.CreatedAt);
            entity.HasIndex(e => e.ConsentId);
        });
        modelBuilder.Entity<PasswordRecoveryEntity>(entity =>
        {
            entity.ToTable("password_recoveries");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.UserId).HasColumnName("user_id");
            entity.Property(e => e.TokenHash).HasColumnName("token_hash").HasMaxLength(64).IsRequired();
            entity.Property(e => e.CodeHash).HasColumnName("code_hash").HasMaxLength(64).IsRequired();
            entity.Property(e => e.CreatedAt).HasColumnName("created_at");
            entity.Property(e => e.ExpiresAt).HasColumnName("expires_at");
            entity.Property(e => e.ConsumedAt).HasColumnName("consumed_at");
            entity.Property(e => e.Attempts).HasColumnName("attempts");
            entity.HasOne<UserEntity>().WithMany().HasForeignKey(e => e.UserId).OnDelete(DeleteBehavior.Cascade);
            entity.HasIndex(e => new { e.UserId, e.CreatedAt });
        });
        modelBuilder.Entity<UserEntity>(entity =>
        {
            entity.ToTable("users");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.PersonalOrganizationId).HasColumnName("personal_organization_id");
            entity.Property(e => e.Email).HasColumnName("email").HasMaxLength(255).IsRequired();
            entity.Property(e => e.PasswordHash).HasColumnName("password_hash").HasMaxLength(255).IsRequired();
            entity.Property(e => e.FirstName).HasColumnName("first_name").HasMaxLength(100);
            entity.Property(e => e.LastName).HasColumnName("last_name").HasMaxLength(100);
            entity.Property(e => e.ProfilePictureUrl).HasColumnName("profile_picture_url").HasMaxLength(2048);
            entity.Property(e => e.AuthProvider).HasColumnName("auth_provider").HasMaxLength(50).HasDefaultValue("email");
            entity.Property(e => e.ProviderUserId).HasColumnName("provider_user_id").HasMaxLength(255);
            entity.Property(e => e.CreatedAt).HasColumnName("created_at");
            entity.Property(e => e.UpdatedAt).HasColumnName("updated_at");
            entity.Property(e => e.LastLogin).HasColumnName("last_login");
            entity.Property(e => e.IsActive).HasColumnName("is_active");
            entity.Property(e => e.SubscriptionTier).HasColumnName("subscription_tier").HasMaxLength(50).HasDefaultValue("free").IsRequired();
            entity.Property(e => e.SubscriptionStatus).HasColumnName("subscription_status").HasMaxLength(50);
            entity.Property(e => e.StripeCustomerId).HasColumnName("stripe_customer_id").HasMaxLength(255);
            entity.Property(e => e.StripeSubscriptionId).HasColumnName("stripe_subscription_id").HasMaxLength(255);
            entity.Property(e => e.SubscriptionCurrentPeriodEnd).HasColumnName("subscription_current_period_end");
            entity.Property(e => e.SubscriptionCancellationEventId).HasColumnName("subscription_cancellation_event_id");
            entity.Property(e => e.SubscriptionCancelAtPeriodEnd).HasColumnName("subscription_cancel_at_period_end").HasDefaultValue(false);
            entity.HasIndex(e => e.Email).IsUnique();
            entity.HasIndex(e => new { e.AuthProvider, e.ProviderUserId }).IsUnique();
            entity.HasIndex(e => e.StripeCustomerId).IsUnique();
        });
        modelBuilder.Entity<UserIdentityEntity>(entity =>
        {
            entity.ToTable("user_identities");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.UserId).HasColumnName("user_id");
            entity.Property(e => e.Provider).HasColumnName("provider").HasMaxLength(50).IsRequired();
            entity.Property(e => e.Subject).HasColumnName("subject").HasMaxLength(255).IsRequired();
            entity.Property(e => e.Email).HasColumnName("email").HasMaxLength(255).IsRequired();
            entity.Property(e => e.CreatedAt).HasColumnName("created_at");
            entity.Property(e => e.LastUsedAt).HasColumnName("last_used_at");
            entity.HasOne<UserEntity>().WithMany().HasForeignKey(e => e.UserId).OnDelete(DeleteBehavior.Cascade);
            entity.Property(e => e.Method).HasColumnName("method").HasMaxLength(20);
            entity.Property(e => e.RevokedAt).HasColumnName("revoked_at");
            // A subject is claimed globally, including revoked rows, so a replaced identity
            // can never be reattached to any profile.
            entity.HasIndex(e => new { e.Provider, e.Subject }).IsUnique();
            // At most one active identity per sign-in method on a profile (#712).
            entity.HasIndex(e => new { e.UserId, e.Provider, e.Method })
                .HasDatabaseName("IX_user_identities_user_id_provider_method_active")
                .IsUnique().HasFilter("method IS NOT NULL AND revoked_at IS NULL");
            // Rows written before #712 stay limited to one per profile until classified.
            entity.HasIndex(e => new { e.UserId, e.Provider })
                .HasDatabaseName("IX_user_identities_user_id_provider_unclassified")
                .IsUnique().HasFilter("method IS NULL AND revoked_at IS NULL");
        });

        modelBuilder.Entity<OrganizationEntity>(entity =>
        {
            entity.ToTable("organizations");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.Name).HasColumnName("name").HasMaxLength(200).IsRequired();
            entity.Property(e => e.CreatedAt).HasColumnName("created_at");
            entity.Property(e => e.UpdatedAt).HasColumnName("updated_at");
        });

        modelBuilder.Entity<OrganizationMemberEntity>(entity =>
        {
            entity.ToTable("organization_members");
            entity.HasKey(e => new { e.OrganizationId, e.UserId });
            entity.Property(e => e.OrganizationId).HasColumnName("organization_id");
            entity.Property(e => e.UserId).HasColumnName("user_id");
            entity.Property(e => e.Role).HasColumnName("role").HasMaxLength(32).IsRequired();
            entity.Property(e => e.Status).HasColumnName("status").HasMaxLength(32).IsRequired();
            entity.Property(e => e.CreatedAt).HasColumnName("created_at");
            entity.Property(e => e.UpdatedAt).HasColumnName("updated_at");
            entity.HasOne<OrganizationEntity>().WithMany().HasForeignKey(e => e.OrganizationId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne<UserEntity>().WithMany().HasForeignKey(e => e.UserId).OnDelete(DeleteBehavior.Cascade);
            entity.HasIndex(e => new { e.UserId, e.Status });
        });

        modelBuilder.Entity<MessageEntity>(entity =>
        {
            entity.ToTable("messages");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.UserId).HasColumnName("user_id");
            entity.Property(e => e.Subject).HasColumnName("subject").HasMaxLength(500);
            entity.Property(e => e.Body).HasColumnName("body").IsRequired();
            entity.Property(e => e.SenderEmail).HasColumnName("sender_email").HasMaxLength(255);
            entity.Property(e => e.SenderName).HasColumnName("sender_name").HasMaxLength(255);
            entity.Property(e => e.CompanyName).HasColumnName("company_name").HasMaxLength(255);
            entity.Property(e => e.ReceivedDate).HasColumnName("received_date");
            entity.Property(e => e.CreatedAt).HasColumnName("created_at");
            entity.HasOne<UserEntity>().WithMany().HasForeignKey(e => e.UserId).OnDelete(DeleteBehavior.Cascade);
            entity.HasIndex(e => e.UserId);
            entity.HasIndex(e => e.CreatedAt);
            entity.HasIndex(e => new { e.UserId, e.CreatedAt });
        });

        modelBuilder.Entity<MessageAnalysisEntity>(entity =>
        {
            entity.ToTable("message_analyses", t =>
                t.HasCheckConstraint("CK_message_analyses_competitiveness_score", "competitiveness_score >= 1 AND competitiveness_score <= 10"));
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.MessageId).HasColumnName("message_id");
            entity.Property(e => e.UserId).HasColumnName("user_id");
            entity.Property(e => e.CompetitivenessScore).HasColumnName("competitiveness_score");
            entity.Property(e => e.CompensationEvaluation).HasColumnName("compensation_evaluation").HasColumnType("jsonb");
            entity.Property(e => e.RedFlags).HasColumnName("red_flags").HasColumnType("jsonb");
            entity.Property(e => e.AnalysisSummary).HasColumnName("analysis_summary");
            entity.Property(e => e.SuggestedTone).HasColumnName("suggested_tone").HasMaxLength(50);
            entity.Property(e => e.CreatedAt).HasColumnName("created_at");
            entity.Property(e => e.UpdatedAt).HasColumnName("updated_at");
            entity.HasOne<MessageEntity>().WithMany().HasForeignKey(e => e.MessageId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne<UserEntity>().WithMany().HasForeignKey(e => e.UserId).OnDelete(DeleteBehavior.Cascade);
            entity.HasIndex(e => e.UserId);
            entity.HasIndex(e => e.MessageId);
            entity.HasIndex(e => new { e.UserId, e.CreatedAt });
        });

        modelBuilder.Entity<GeneratedReplyEntity>(entity =>
        {
            entity.ToTable("generated_replies");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.AnalysisId).HasColumnName("analysis_id");
            entity.Property(e => e.UserId).HasColumnName("user_id");
            entity.Property(e => e.ReplyType).HasColumnName("reply_type").HasMaxLength(50).IsRequired();
            entity.Property(e => e.Content).HasColumnName("content").IsRequired();
            entity.Property(e => e.Tone).HasColumnName("tone").HasMaxLength(50);
            entity.Property(e => e.IsUsed).HasColumnName("is_used");
            entity.Property(e => e.CreatedAt).HasColumnName("created_at");
            entity.HasOne<MessageAnalysisEntity>().WithMany().HasForeignKey(e => e.AnalysisId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne<UserEntity>().WithMany().HasForeignKey(e => e.UserId).OnDelete(DeleteBehavior.Cascade);
            entity.HasIndex(e => e.UserId);
            entity.HasIndex(e => e.AnalysisId);
        });

        modelBuilder.Entity<OpportunityEntity>(entity =>
        {
            entity.ToTable("opportunities");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.UserId).HasColumnName("user_id");
            entity.Property(e => e.CompanyName).HasColumnName("company_name").HasMaxLength(255).IsRequired();
            entity.Property(e => e.PositionTitle).HasColumnName("position_title").HasMaxLength(255).IsRequired();
            entity.Property(e => e.RecruiterName).HasColumnName("recruiter_name").HasMaxLength(255);
            entity.Property(e => e.RecruiterEmail).HasColumnName("recruiter_email").HasMaxLength(255);
            entity.Property(e => e.JobDescription).HasColumnName("job_description");
            entity.Property(e => e.Status).HasColumnName("status").HasMaxLength(50).IsRequired();
            entity.Property(e => e.SalaryMin).HasColumnName("salary_min");
            entity.Property(e => e.SalaryMax).HasColumnName("salary_max");
            entity.Property(e => e.JobType).HasColumnName("job_type").HasMaxLength(50);
            entity.Property(e => e.Location).HasColumnName("location").HasMaxLength(255);
            entity.Property(e => e.RemoteFlexibility).HasColumnName("remote_flexibility").HasMaxLength(50);
            entity.Property(e => e.StartDate).HasColumnName("start_date");
            entity.Property(e => e.Source).HasColumnName("source").HasMaxLength(100);
            entity.Property(e => e.LastContactDate).HasColumnName("last_contact_date");
            entity.Property(e => e.NextFollowupDate).HasColumnName("next_followup_date");
            entity.Property(e => e.Notes).HasColumnName("notes");
            entity.Property(e => e.CreatedAt).HasColumnName("created_at");
            entity.Property(e => e.UpdatedAt).HasColumnName("updated_at");
            entity.HasOne<UserEntity>().WithMany().HasForeignKey(e => e.UserId).OnDelete(DeleteBehavior.Cascade);
            entity.HasIndex(e => e.UserId);
            entity.HasIndex(e => e.Status);
            entity.HasIndex(e => e.CreatedAt);
            entity.HasIndex(e => new { e.UserId, e.Status });
        });

        modelBuilder.Entity<OfferComparisonEntity>(entity =>
        {
            entity.ToTable("offer_comparisons");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.UserId).HasColumnName("user_id");
            entity.Property(e => e.Title).HasColumnName("title").HasMaxLength(255).IsRequired();
            entity.Property(e => e.CreatedAt).HasColumnName("created_at");
            entity.Property(e => e.UpdatedAt).HasColumnName("updated_at");
            entity.HasOne<UserEntity>().WithMany().HasForeignKey(e => e.UserId).OnDelete(DeleteBehavior.Cascade);
            entity.HasIndex(e => e.UserId);
        });

        modelBuilder.Entity<ComparisonItemEntity>(entity =>
        {
            entity.ToTable("comparison_items");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.ComparisonId).HasColumnName("comparison_id");
            entity.Property(e => e.CompanyName).HasColumnName("company_name").HasMaxLength(255).IsRequired();
            entity.Property(e => e.PositionTitle).HasColumnName("position_title").HasMaxLength(255).IsRequired();
            entity.Property(e => e.Salary).HasColumnName("salary").HasPrecision(12, 2);
            entity.Property(e => e.HourlyRate).HasColumnName("hourly_rate").HasPrecision(8, 2);
            entity.Property(e => e.SigningBonus).HasColumnName("signing_bonus").HasPrecision(12, 2);
            entity.Property(e => e.AnnualBonus).HasColumnName("annual_bonus").HasPrecision(12, 2);
            entity.Property(e => e.StockOptions).HasColumnName("stock_options").HasMaxLength(255);
            entity.Property(e => e.HealthInsurance).HasColumnName("health_insurance");
            entity.Property(e => e.DentalInsurance).HasColumnName("dental_insurance");
            entity.Property(e => e.VisionInsurance).HasColumnName("vision_insurance");
            entity.Property(e => e.Retirement401k).HasColumnName("retirement_401k");
            entity.Property(e => e.PtoDays).HasColumnName("pto_days");
            entity.Property(e => e.CommuteMinutes).HasColumnName("commute_minutes");
            entity.Property(e => e.RemoteFlexibility).HasColumnName("remote_flexibility").HasMaxLength(50);
            entity.Property(e => e.ContractLengthMonths).HasColumnName("contract_length_months");
            entity.Property(e => e.StartDate).HasColumnName("start_date");
            entity.Property(e => e.Notes).HasColumnName("notes");
            entity.Property(e => e.CreatedAt).HasColumnName("created_at");
            entity.Property(e => e.UpdatedAt).HasColumnName("updated_at");
            entity.HasOne<OfferComparisonEntity>().WithMany().HasForeignKey(e => e.ComparisonId).OnDelete(DeleteBehavior.Cascade);
            entity.HasIndex(e => e.ComparisonId);
        });

        modelBuilder.Entity<GmailConnectionEntity>(entity =>
        {
            entity.ToTable("gmail_connections");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.UserId).HasColumnName("user_id");
            entity.Property(e => e.GoogleAccountEmail).HasColumnName("google_account_email").HasMaxLength(255).IsRequired();
            entity.Property(e => e.AccessTokenEncrypted).HasColumnName("access_token_encrypted").IsRequired();
            entity.Property(e => e.RefreshTokenEncrypted).HasColumnName("refresh_token_encrypted").IsRequired();
            entity.Property(e => e.TokenExpiresAt).HasColumnName("token_expires_at");
            entity.Property(e => e.GrantedScopes).HasColumnName("granted_scopes").HasMaxLength(500).IsRequired();
            entity.Property(e => e.HistoryId).HasColumnName("history_id").HasMaxLength(50);
            entity.Property(e => e.LastSyncedAt).HasColumnName("last_synced_at");
            entity.Property(e => e.LastSyncStatus).HasColumnName("last_sync_status").HasMaxLength(20);
            entity.Property(e => e.LastSyncError).HasColumnName("last_sync_error");
            entity.Property(e => e.Status).HasColumnName("status").HasMaxLength(20).IsRequired();
            entity.Property(e => e.LabelIds).HasColumnName("label_ids").HasColumnType("jsonb");
            entity.Property(e => e.CreatedAt).HasColumnName("created_at");
            entity.Property(e => e.UpdatedAt).HasColumnName("updated_at");
            entity.HasOne<UserEntity>().WithMany().HasForeignKey(e => e.UserId).OnDelete(DeleteBehavior.Cascade);
            entity.HasIndex(e => e.UserId).IsUnique();
            entity.HasIndex(e => e.Status);
        });

        modelBuilder.Entity<UsageRecordEntity>(entity =>
        {
            entity.ToTable("usage_records");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.UserId).HasColumnName("user_id");
            entity.Property(e => e.Feature).HasColumnName("feature").HasMaxLength(50).IsRequired();
            entity.Property(e => e.PeriodStart).HasColumnName("period_start");
            entity.Property(e => e.Count).HasColumnName("count");
            entity.HasOne<UserEntity>().WithMany().HasForeignKey(e => e.UserId).OnDelete(DeleteBehavior.Cascade);
            entity.HasIndex(e => new { e.UserId, e.Feature, e.PeriodStart }).IsUnique();
        });
        modelBuilder.Entity<CareerProfileEntity>(entity =>
        {
            entity.ToTable("career_profiles");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.UserId).HasColumnName("user_id");
            entity.Property(e => e.TargetTitles).HasColumnName("target_titles");
            entity.Property(e => e.Skills).HasColumnName("skills");
            entity.Property(e => e.MinW2HourlyRate).HasColumnName("min_w2_hourly_rate").HasPrecision(10, 2);
            entity.Property(e => e.MinC2CHourlyRate).HasColumnName("min_c2c_hourly_rate").HasPrecision(10, 2);
            entity.Property(e => e.MinSalary).HasColumnName("min_salary").HasPrecision(12, 2);
            entity.Property(e => e.EmploymentTypes).HasColumnName("employment_types");
            entity.Property(e => e.WorkModes).HasColumnName("work_modes");
            entity.Property(e => e.AllowedLocations).HasColumnName("allowed_locations");
            entity.Property(e => e.MinContractMonths).HasColumnName("min_contract_months");
            entity.Property(e => e.DealBreakerKeywords).HasColumnName("deal_breaker_keywords");
            entity.Property(e => e.BlockedCompanies).HasColumnName("blocked_companies");
            entity.Property(e => e.MustKnowFields).HasColumnName("must_know_fields");
            entity.Property(e => e.Tone).HasColumnName("tone").HasMaxLength(50);
            entity.Property(e => e.Signature).HasColumnName("signature").HasMaxLength(1000);
            entity.Property(e => e.DiscloseMinRate).HasColumnName("disclose_min_rate");
            entity.Property(e => e.AutoSendRequestInfo).HasColumnName("auto_send_request_info");
            entity.Property(e => e.AutoSendDecline).HasColumnName("auto_send_decline");
            entity.Property(e => e.DailySendCap).HasColumnName("daily_send_cap");
            entity.Property(e => e.Paused).HasColumnName("paused");
            entity.Property(e => e.CreatedAt).HasColumnName("created_at");
            entity.Property(e => e.UpdatedAt).HasColumnName("updated_at");
            entity.HasOne<UserEntity>().WithMany().HasForeignKey(e => e.UserId).OnDelete(DeleteBehavior.Cascade);
            entity.HasIndex(e => e.UserId).IsUnique();
        });

        modelBuilder.Entity<SupportTicketEntity>(entity =>
        {
            entity.ToTable("support_tickets");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.UserId).HasColumnName("user_id");
            entity.Property(e => e.Message).HasColumnName("message").HasMaxLength(2000).IsRequired();
            entity.Property(e => e.Status).HasColumnName("status").HasMaxLength(16).IsRequired();
            entity.Property(e => e.Outcome).HasColumnName("outcome").HasMaxLength(16).IsRequired();
            entity.Property(e => e.Reason).HasColumnName("reason").HasMaxLength(64).IsRequired();
            entity.Property(e => e.Category).HasColumnName("category").HasMaxLength(32).IsRequired();
            entity.Property(e => e.ArticleId).HasColumnName("article_id").HasMaxLength(64);
            entity.Property(e => e.Confidence).HasColumnName("confidence");
            entity.Property(e => e.DraftText).HasColumnName("draft_text").IsRequired();
            entity.Property(e => e.Sources).HasColumnName("sources").HasColumnType("jsonb").IsRequired();
            entity.Property(e => e.KnowledgeVersion).HasColumnName("knowledge_version").HasMaxLength(64).IsRequired();
            entity.Property(e => e.ReviewVerdict).HasColumnName("review_verdict").HasMaxLength(16);
            entity.Property(e => e.CreatedAt).HasColumnName("created_at");
            entity.Property(e => e.ResolvedAt).HasColumnName("resolved_at");
            entity.Property(e => e.ExpiresAt).HasColumnName("expires_at");
            entity.HasIndex(e => new { e.UserId, e.Status });
            entity.HasIndex(e => new { e.Status, e.CreatedAt });
            entity.HasIndex(e => e.ExpiresAt);
            entity.HasOne<UserEntity>().WithMany().HasForeignKey(e => e.UserId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<CareerAgentProfileEntity>(entity =>
        {
            entity.ToTable("career_agent_profiles");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.UserId).HasColumnName("user_id");
            entity.Property(e => e.ConsentVersion).HasColumnName("consent_version");
            entity.Property(e => e.ConsentedAt).HasColumnName("consented_at");
            entity.Property(e => e.ContactEmail).HasColumnName("contact_email").HasMaxLength(255);
            entity.Property(e => e.ContactPhone).HasColumnName("contact_phone").HasMaxLength(40);
            entity.Property(e => e.ContactConfirmedAt).HasColumnName("contact_confirmed_at");
            entity.Property(e => e.Employment).HasColumnName("employment").HasColumnType("jsonb").IsRequired();
            entity.Property(e => e.Qualifications).HasColumnName("qualifications").HasColumnType("jsonb").IsRequired();
            entity.Property(e => e.GapReviewed).HasColumnName("gap_reviewed");
            entity.Property(e => e.CreatedAt).HasColumnName("created_at");
            entity.Property(e => e.UpdatedAt).HasColumnName("updated_at");
            entity.HasOne<UserEntity>().WithMany().HasForeignKey(e => e.UserId).OnDelete(DeleteBehavior.Cascade);
            entity.HasIndex(e => e.UserId).IsUnique();
        });

        modelBuilder.Entity<RecruiterThreadEntity>(entity =>
        {
            entity.ToTable("recruiter_threads");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.UserId).HasColumnName("user_id");
            entity.Property(e => e.GmailThreadId).HasColumnName("gmail_thread_id").HasMaxLength(100).IsRequired();
            entity.Property(e => e.Subject).HasColumnName("subject").HasMaxLength(500);
            entity.Property(e => e.RecruiterEmail).HasColumnName("recruiter_email").HasMaxLength(320);
            entity.Property(e => e.State).HasColumnName("state").HasMaxLength(20).IsRequired();
            entity.Property(e => e.Facts).HasColumnName("facts").HasColumnType("jsonb");
            entity.Property(e => e.MissingFields).HasColumnName("missing_fields").HasColumnType("jsonb");
            entity.Property(e => e.Reasons).HasColumnName("reasons").HasColumnType("jsonb");
            entity.Property(e => e.DraftId).HasColumnName("draft_id").HasMaxLength(100);
            entity.Property(e => e.DraftCreatedAt).HasColumnName("draft_created_at");
            entity.Property(e => e.LastMessageAt).HasColumnName("last_message_at");
            entity.Property(e => e.CreatedAt).HasColumnName("created_at");
            entity.Property(e => e.UpdatedAt).HasColumnName("updated_at");
            entity.HasOne<UserEntity>().WithMany().HasForeignKey(e => e.UserId).OnDelete(DeleteBehavior.Cascade);
            entity.HasIndex(e => new { e.UserId, e.GmailThreadId }).IsUnique();
            entity.HasIndex(e => new { e.UserId, e.State });
        });

        modelBuilder.Entity<RecruiterEmailEntity>(entity =>
        {
            entity.ToTable("recruiter_emails");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasColumnName("id");
            entity.Property(e => e.UserId).HasColumnName("user_id");
            entity.Property(e => e.ThreadId).HasColumnName("thread_id");
            entity.Property(e => e.GmailMessageId).HasColumnName("gmail_message_id").HasMaxLength(100).IsRequired();
            entity.Property(e => e.GmailThreadId).HasColumnName("gmail_thread_id").HasMaxLength(100).IsRequired();
            entity.Property(e => e.Direction).HasColumnName("direction").HasMaxLength(10).IsRequired();
            entity.Property(e => e.From).HasColumnName("from_address").HasMaxLength(500);
            entity.Property(e => e.Subject).HasColumnName("subject").HasMaxLength(500);
            entity.Property(e => e.Status).HasColumnName("status").HasMaxLength(20).IsRequired();
            entity.Property(e => e.Error).HasColumnName("error");
            entity.Property(e => e.ReceivedAt).HasColumnName("received_at");
            entity.Property(e => e.CreatedAt).HasColumnName("created_at");
            entity.HasOne<UserEntity>().WithMany().HasForeignKey(e => e.UserId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne<RecruiterThreadEntity>().WithMany().HasForeignKey(e => e.ThreadId).OnDelete(DeleteBehavior.Cascade);
            entity.HasIndex(e => new { e.UserId, e.GmailMessageId }).IsUnique();
        });
    }
}
