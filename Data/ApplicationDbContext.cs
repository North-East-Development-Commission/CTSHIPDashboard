using CTSHIPDashboard.Models;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace CTSHIPDashboard.Data
{
    public partial class ApplicationDbContext : IdentityDbContext<ApplicationUser>
    {
        public ApplicationDbContext(DbContextOptions<ApplicationDbContext> options)
            : base(options)
        {
        }

        public DbSet<MedicalHistory> MedicalHistories { get; set; }
        public DbSet<Enrollee> Enrollees { get; set; }
        public DbSet<Encounter> Encounters { get; set; }
        public DbSet<ReportEncounter> ReportEncounters => Set<ReportEncounter>();
        public DbSet<BulkEncounterUpload> BulkEncounterUploads { get; set; }
        public DbSet<EncounterQuery> EncounterQueries { get; set; }
        public DbSet<EncounterAuditTrail> EncounterAuditTrails { get; set; }
        public DbSet<Organization> Organizations { get; set; }
        public DbSet<Claim> Claims { get; set; }
        public DbSet<ClaimSupportingDocument> ClaimSupportingDocuments { get; set; }
        public DbSet<ClaimQuery> ClaimQueries { get; set; }
        public DbSet<ClaimAuditTrail> ClaimAuditTrails { get; set; }
        public DbSet<Provider> Providers { get; set; }
        public DbSet<Doctor> Doctors { get; set; }
        public DbSet<Complaint> Complaints { get; set; }
        public DbSet<Feedback> Feedbacks { get; set; }
        public DbSet<NewsUpdate> NewsUpdates { get; set; }
        public DbSet<GalleryPhoto> GalleryPhotos { get; set; }
        public DbSet<ApplicationUser> ApplicationUsers { get; set; }
        public DbSet<AuditLog> AuditLogs { get; set; }
        public DbSet<UserActivity> UserActivities { get; set; }
        public DbSet<Hmo> Hmos { get; set; }
        public DbSet<Referral> Referrals { get; set; }

        public DbSet<ReferredHospital> ReferralHospitals { get; set; }

        public DbSet<ReferralAuditLog> ReferralAuditLogs { get; set; }
        public DbSet<ReferralPriceCatalogItem> ReferralPriceCatalogItems { get; set; }
        public DbSet<DeathRegister> DeathRegisters { get; set; }

        public DbSet<DeathRegisterAuditLog> DeathRegisterAuditLogs { get; set; }
        public DbSet<StateOfficeMonthlyReport> StateOfficeMonthlyReports { get; set; }
        public DbSet<ProgramMonitoringTarget> ProgramMonitoringTargets { get; set; }
        public DbSet<EncounterService> EncounterServices { get; set; }
        public DbSet<DrugInventoryItem> DrugInventoryItems { get; set; }
        public DbSet<LaboratoryService> LaboratoryServices { get; set; }
        public DbSet<EncounterPrescription> EncounterPrescriptions { get; set; }
        public DbSet<EncounterPresentingComplaint> EncounterPresentingComplaints { get; set; }
        public DbSet<CapitationPayment> CapitationPayments { get; set; }
        public DbSet<AppNotification> AppNotifications { get; set; }
        public DbSet<AppNotificationRead> AppNotificationReads { get; set; }

        private static void ConfigureDeathRegisterEntities(ModelBuilder builder)
        {
            builder.Entity<DeathRegister>(entity =>
            {
                entity.ToTable("DeathRegisters");
                entity.HasKey(x => x.Id);

                entity.Property(x => x.EnrolleeNumber).IsRequired().HasMaxLength(100);
                entity.Property(x => x.EnrolleeFullName).IsRequired().HasMaxLength(200);
                entity.Property(x => x.Gender).HasMaxLength(50);
                entity.Property(x => x.PhoneNumber).HasMaxLength(50);
                entity.Property(x => x.Address).HasMaxLength(500);
                entity.Property(x => x.HmoCode).HasMaxLength(100);
                entity.Property(x => x.HmoName).HasMaxLength(200);
                entity.Property(x => x.ProviderId).HasMaxLength(100);
                entity.Property(x => x.ProviderName).IsRequired().HasMaxLength(200);
                entity.Property(x => x.PlaceOfDeath).IsRequired().HasMaxLength(300);
                entity.Property(x => x.CauseOfDeath).IsRequired().HasMaxLength(1000);
                entity.Property(x => x.DeathConfirmedBy).IsRequired().HasMaxLength(200);
                entity.Property(x => x.DeathConfirmedByDesignation).HasMaxLength(100);
                entity.Property(x => x.DeathConfirmedByPhone).HasMaxLength(50);
                entity.Property(x => x.DeathCertificateNumber).HasMaxLength(100);
                entity.Property(x => x.DeathCertificateFilePath).HasMaxLength(500);
                entity.Property(x => x.ProviderRemarks).HasMaxLength(1000);
                entity.Property(x => x.CreatedByUserId).HasMaxLength(450);
                entity.Property(x => x.CreatedByName).HasMaxLength(200);
                entity.Property(x => x.SubmittedByUserId).HasMaxLength(450);
                entity.Property(x => x.SubmittedByName).HasMaxLength(200);
                entity.Property(x => x.VerifiedByUserId).HasMaxLength(450);
                entity.Property(x => x.VerifiedByName).HasMaxLength(200);
                entity.Property(x => x.HmoVerificationNote).HasMaxLength(1000);
                entity.Property(x => x.AuditedByUserId).HasMaxLength(450);
                entity.Property(x => x.AuditedByName).HasMaxLength(200);
                entity.Property(x => x.AuditNote).HasMaxLength(1000);

                entity.HasIndex(x => x.EnrolleeId);
                entity.HasIndex(x => x.EnrolleeNumber);
                entity.HasIndex(x => x.ProviderId);
                entity.HasIndex(x => x.HmoCode);
                entity.HasIndex(x => x.Status);
                entity.HasIndex(x => x.DateOfDeath);
                entity.HasIndex(x => new { x.EnrolleeNumber, x.Status });

                entity.HasMany(x => x.AuditLogs)
                    .WithOne(x => x.DeathRegister)
                    .HasForeignKey(x => x.DeathRegisterId)
                    .OnDelete(DeleteBehavior.Cascade);
            });


            builder.Entity<DeathRegisterAuditLog>(entity =>
            {
                entity.ToTable("DeathRegisterAuditLogs");
                entity.HasKey(x => x.Id);

                entity.Property(x => x.ActionByUserId).HasMaxLength(450);
                entity.Property(x => x.ActionByName).HasMaxLength(200);
                entity.Property(x => x.Note).HasMaxLength(1000);

                entity.HasIndex(x => x.DeathRegisterId);
                entity.HasIndex(x => x.ActionAt);
            });
        }


        public void ConfigureReferralEntities(ModelBuilder builder)
        {
            builder.Entity<ReferredHospital>(entity =>
            {
                entity.ToTable("ReferralHospitals");
                entity.HasKey(x => x.Id);
                entity.Property(x => x.Name).IsRequired().HasMaxLength(200);
                entity.Property(x => x.State).HasMaxLength(100);
                entity.Property(x => x.Lga).HasMaxLength(100);
                entity.Property(x => x.Address).HasMaxLength(250);
                entity.Property(x => x.ContactPerson).HasMaxLength(100);
                entity.Property(x => x.PhoneNumber).HasMaxLength(50);
                entity.Property(x => x.Email).HasMaxLength(150);
                entity.HasIndex(x => x.Name);
                entity.HasIndex(x => x.State);
            });

            builder.Entity<Referral>(entity =>
            {
                entity.ToTable("Referrals");
                entity.HasKey(x => x.Id);
                entity.Property(x => x.EncounterReference).HasMaxLength(100);
                entity.Property(x => x.EnrolleeNumber).IsRequired().HasMaxLength(100);
                entity.Property(x => x.EnrolleeFullName).IsRequired().HasMaxLength(200);
                entity.Property(x => x.HmoCode).HasMaxLength(100);
                entity.Property(x => x.HmoName).HasMaxLength(200);
                entity.Property(x => x.FromProviderId).HasMaxLength(100);
                entity.Property(x => x.FromProviderName).IsRequired().HasMaxLength(200);
                entity.Property(x => x.Diagnosis).IsRequired().HasMaxLength(200);
                entity.Property(x => x.ReasonForReferral).IsRequired().HasMaxLength(1000);
                entity.Property(x => x.ClinicalSummary).HasMaxLength(1000);
                entity.Property(x => x.TreatmentGiven).HasMaxLength(1000);
                entity.Property(x => x.InvestigationSummary).HasMaxLength(1000);
                entity.Property(x => x.CreatedByUserId).HasMaxLength(450);
                entity.Property(x => x.CreatedByName).HasMaxLength(200);
                entity.Property(x => x.SubmittedByUserId).HasMaxLength(450);
                entity.Property(x => x.VerifiedByUserId).HasMaxLength(450);
                entity.Property(x => x.VerifiedByName).HasMaxLength(200);
                entity.Property(x => x.HmoVerificationNote).HasMaxLength(1000);
                entity.Property(x => x.ReferralVerificationCode).HasMaxLength(30);
                entity.Property(x => x.ReferralVerificationCodeIssuedByUserId).HasMaxLength(450);
                entity.Property(x => x.ReferralVerificationCodeIssuedByName).HasMaxLength(200);
                entity.Property(x => x.ReferralVerificationCodeVerifiedByUserId).HasMaxLength(450);
                entity.Property(x => x.ReferralVerificationCodeVerifiedByName).HasMaxLength(200);
                entity.Property(x => x.AuditedByUserId).HasMaxLength(450);
                entity.Property(x => x.AuditedByName).HasMaxLength(200);
                entity.Property(x => x.AuditNote).HasMaxLength(1000);
                entity.HasOne(x => x.ReferredHospital)
                    .WithMany(x => x.Referrals)
                    .HasForeignKey(x => x.ReferredHospitalId)
                    .OnDelete(DeleteBehavior.Restrict);
                entity.HasIndex(x => x.EnrolleeNumber);
                entity.HasIndex(x => x.HmoCode);
                entity.HasIndex(x => x.FromProviderId);
                entity.HasIndex(x => x.Status);
                entity.HasIndex(x => x.CreatedAt);
                entity.HasIndex(x => x.ReferralVerificationCode)
                    .IsUnique()
                    .HasFilter("[ReferralVerificationCode] IS NOT NULL");
            });

            builder.Entity<ReferralAuditLog>(entity =>
            {
                entity.ToTable("ReferralAuditLogs");
                entity.HasKey(x => x.Id);
                entity.Property(x => x.PerformedByUserId).HasMaxLength(450);
                entity.Property(x => x.PerformedByName).HasMaxLength(200);
                entity.Property(x => x.Note).HasMaxLength(1000);
                entity.HasOne(x => x.Referral)
                    .WithMany(x => x.AuditLogs)
                    .HasForeignKey(x => x.ReferralId)
                    .OnDelete(DeleteBehavior.Cascade);
                entity.HasIndex(x => x.ReferralId);
                entity.HasIndex(x => x.CreatedAt);
            });

            builder.Entity<ReferralPriceCatalogItem>(entity =>
            {
                entity.ToTable("ReferralPriceCatalogItems");
                entity.HasKey(x => x.Id);
                entity.Property(x => x.State).IsRequired().HasMaxLength(100);
                entity.Property(x => x.Category).IsRequired().HasMaxLength(40);
                entity.Property(x => x.Title).IsRequired().HasMaxLength(200);
                entity.Property(x => x.Price).HasColumnType("decimal(18,2)");
                entity.Property(x => x.CreatedByUserId).HasMaxLength(450);
                entity.Property(x => x.CreatedByName).HasMaxLength(200);
                entity.HasIndex(x => x.State);
                entity.HasIndex(x => x.Category);
                entity.HasIndex(x => x.IsActive);
                entity.HasIndex(x => new { x.State, x.Category, x.Title }).IsUnique();
            });
        }


        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            ConfigureDeathRegisterEntities(modelBuilder);
            ConfigureReferralEntities(modelBuilder);
            modelBuilder.Entity<ApplicationUser>(entity =>
            {
                entity.Property(x => x.DeletedByUserId).HasMaxLength(450);
                entity.Property(x => x.DeletedByName).HasMaxLength(200);
                entity.Property(x => x.DeletionReason).HasMaxLength(1000);
                entity.HasIndex(x => x.IsDeleted);
            });


            modelBuilder.Entity<AppNotification>(entity =>
            {
                entity.ToTable("AppNotifications");
                entity.HasKey(x => x.Id);
                entity.Property(x => x.TargetGroup).IsRequired().HasMaxLength(200);
                entity.Property(x => x.EventName).IsRequired().HasMaxLength(100);
                entity.Property(x => x.Title).IsRequired().HasMaxLength(200);
                entity.Property(x => x.Message).IsRequired().HasMaxLength(1000);
                entity.Property(x => x.Url).HasMaxLength(500);
                entity.Property(x => x.Icon).HasMaxLength(40);
                entity.HasIndex(x => x.TargetGroup);
                entity.HasIndex(x => x.CreatedAt);
            });

            modelBuilder.Entity<AppNotificationRead>(entity =>
            {
                entity.ToTable("AppNotificationReads");
                entity.HasKey(x => x.Id);
                entity.Property(x => x.UserId).IsRequired().HasMaxLength(450);
                entity.HasIndex(x => x.UserId);
                entity.HasIndex(x => new { x.AppNotificationId, x.UserId }).IsUnique();
                entity.HasOne(x => x.AppNotification)
                    .WithMany(x => x.Reads)
                    .HasForeignKey(x => x.AppNotificationId)
                    .OnDelete(DeleteBehavior.Cascade);
            });
            modelBuilder.Entity<StateOfficeMonthlyReport>(entity =>
            {
                entity.ToTable("StateOfficeMonthlyReports");
                entity.HasKey(x => x.Id);
                entity.Property(x => x.ReportingMonth).HasColumnType("date");
                entity.Property(x => x.State).IsRequired().HasMaxLength(100);
                entity.Property(x => x.Lga).IsRequired().HasMaxLength(100);
                entity.Property(x => x.Ward).IsRequired().HasMaxLength(100);
                entity.Property(x => x.FacilityName).IsRequired().HasMaxLength(200);
                entity.Property(x => x.FacilityCode).IsRequired().HasMaxLength(100);
                entity.Property(x => x.ReportingOfficerName).IsRequired().HasMaxLength(200);
                entity.Property(x => x.Designation).IsRequired().HasMaxLength(150);
                entity.Property(x => x.PhoneNumber).IsRequired().HasMaxLength(30);
                entity.Property(x => x.SubmittedByUserId).HasMaxLength(450);
                entity.Property(x => x.SubmittedByName).HasMaxLength(200);
                entity.Property(x => x.ReferralCompletionRate).HasColumnType("decimal(18,2)");
                entity.Property(x => x.AmountCapitationPaid).HasColumnType("decimal(18,2)");
                entity.Property(x => x.CapitationToUtilizationRatio).HasColumnType("decimal(18,2)");
                entity.Property(x => x.TotalClaimsAmount).HasColumnType("decimal(18,2)");
                entity.Property(x => x.PaidClaimsAmount).HasColumnType("decimal(18,2)");
                entity.Property(x => x.AuditStatus).IsRequired().HasMaxLength(50).HasDefaultValue("Pending");
                entity.Property(x => x.AuditedByUserId).HasMaxLength(450);
                entity.Property(x => x.AuditedByName).HasMaxLength(200);
                entity.Property(x => x.AuditNote).HasMaxLength(1000);
                entity.Property(x => x.NedcAuditStatus).IsRequired().HasMaxLength(50).HasDefaultValue("Pending");
                entity.Property(x => x.NedcAuditedByUserId).HasMaxLength(450);
                entity.Property(x => x.NedcAuditedByName).HasMaxLength(200);
                entity.Property(x => x.NedcAuditNote).HasMaxLength(1000);
                entity.HasIndex(x => x.ReportingMonth);
                entity.HasIndex(x => x.State);
                entity.HasIndex(x => x.ProviderId);
                entity.HasIndex(x => x.AuditStatus);
                entity.HasIndex(x => x.NedcAuditStatus);
            });

            modelBuilder.Entity<ProgramMonitoringTarget>(entity =>
            {
                entity.ToTable("ProgramMonitoringTargets");
                entity.HasKey(x => x.Id);
                entity.Property(x => x.Scope).IsRequired().HasMaxLength(100);
                entity.Property(x => x.UpdatedByUserId).HasMaxLength(450);
                entity.Property(x => x.UpdatedByName).HasMaxLength(200);
                entity.HasIndex(x => x.Scope).IsUnique();
            });

            modelBuilder.Entity<EncounterService>(entity =>
            {
                entity.ToTable("EncounterServices");
                entity.HasKey(x => x.Id);
                entity.Property(x => x.ServiceSetting).IsRequired().HasMaxLength(50);
                entity.Property(x => x.ServiceName).IsRequired().HasMaxLength(200);
                entity.HasIndex(x => x.EncounterId);
                entity.HasIndex(x => x.ServiceName);
                entity.HasIndex(x => new { x.EncounterId, x.ServiceName }).IsUnique();
                entity.HasOne(x => x.Encounter)
                    .WithMany(x => x.Services)
                    .HasForeignKey(x => x.EncounterId)
                    .OnDelete(DeleteBehavior.Cascade);
            });

            modelBuilder.Entity<DrugInventoryItem>(entity =>
            {
                entity.ToTable("DrugInventoryItems");
                entity.HasKey(x => x.Id);
                entity.Property(x => x.DrugName).IsRequired().HasMaxLength(200);
                entity.Property(x => x.Strength).HasMaxLength(100);
                entity.Property(x => x.DosageForm).HasMaxLength(100);
                entity.Property(x => x.UnitOfMeasure).IsRequired().HasMaxLength(50);
                entity.Property(x => x.UnitCost).HasColumnType("decimal(18,2)");
                entity.Property(x => x.CreatedByUserId).HasMaxLength(450);
                entity.Property(x => x.CreatedByName).HasMaxLength(200);
                entity.HasIndex(x => x.ProviderId);
                entity.HasIndex(x => x.IsActive);
                entity.HasIndex(x => new { x.ProviderId, x.DrugName, x.Strength, x.DosageForm }).IsUnique();
                entity.HasOne(x => x.Provider)
                    .WithMany(x => x.DrugInventoryItems)
                    .HasForeignKey(x => x.ProviderId)
                    .OnDelete(DeleteBehavior.Restrict);
            });

            modelBuilder.Entity<LaboratoryService>(entity =>
            {
                entity.ToTable("LaboratoryServices");
                entity.HasKey(x => x.Id);
                entity.Property(x => x.Name).IsRequired().HasMaxLength(200);
                entity.Property(x => x.Description).HasMaxLength(500);
                entity.Property(x => x.UnitCost).HasColumnType("decimal(18,2)");
                entity.Property(x => x.CreatedByUserId).HasMaxLength(450);
                entity.Property(x => x.CreatedByName).HasMaxLength(200);
                entity.HasIndex(x => x.ProviderId);
                entity.HasIndex(x => x.IsActive);
                entity.HasIndex(x => new { x.ProviderId, x.Name }).IsUnique();
                entity.HasOne(x => x.Provider)
                    .WithMany(x => x.LaboratoryServices)
                    .HasForeignKey(x => x.ProviderId)
                    .OnDelete(DeleteBehavior.Restrict);
            });

            modelBuilder.Entity<EncounterPrescription>(entity =>
            {
                entity.ToTable("EncounterPrescriptions");
                entity.HasKey(x => x.Id);
                entity.Property(x => x.DrugName).IsRequired().HasMaxLength(200);
                entity.Property(x => x.Strength).HasMaxLength(100);
                entity.Property(x => x.DosageForm).HasMaxLength(100);
                entity.Property(x => x.UnitOfMeasure).IsRequired().HasMaxLength(50);
                entity.Property(x => x.StockStatus).IsRequired().HasMaxLength(20).HasDefaultValue("Instock");
                entity.Property(x => x.UnitCost).HasColumnType("decimal(18,2)");
                entity.HasIndex(x => x.EncounterId);
                entity.HasIndex(x => x.DrugInventoryItemId);
                entity.HasOne(x => x.Encounter)
                    .WithMany(x => x.Prescriptions)
                    .HasForeignKey(x => x.EncounterId)
                    .OnDelete(DeleteBehavior.Cascade);
                entity.HasOne(x => x.DrugInventoryItem)
                    .WithMany(x => x.EncounterPrescriptions)
                    .HasForeignKey(x => x.DrugInventoryItemId)
                    .OnDelete(DeleteBehavior.Restrict)
                    .IsRequired(false);
            });
            modelBuilder.Entity<CapitationPayment>(entity =>
            {
                entity.ToTable("CapitationPayments");
                entity.HasKey(x => x.Id);
                entity.Property(x => x.ReportingMonth).HasColumnType("date");
                entity.Property(x => x.PaymentPeriod).IsRequired().HasMaxLength(20).HasDefaultValue("Monthly");
                entity.Property(x => x.DueDate).HasColumnType("date");
                entity.Property(x => x.ActualPaymentMade).HasColumnType("decimal(18,2)");
                entity.Property(x => x.ProviderPaymentReceivedDate).HasColumnType("date");
                entity.Property(x => x.CapitationPerEnrollee).HasColumnType("decimal(18,2)");
                entity.Property(x => x.UtilizationRate).HasColumnType("decimal(18,2)");
                entity.Property(x => x.PaymentStatus).IsRequired().HasMaxLength(50).HasDefaultValue("Pending");
                entity.Property(x => x.PaymentReference).HasMaxLength(100);
                entity.Property(x => x.ProofOfPaymentPath).HasMaxLength(500);
                entity.HasIndex(x => x.HmoId);
                entity.HasIndex(x => x.ProviderId);
                entity.HasIndex(x => x.PaymentStatus);
                entity.HasIndex(x => x.ProviderPaymentReceivedDate);
                entity.HasIndex(x => new { x.HmoId, x.ProviderId, x.ReportingMonth }).IsUnique();
                entity.HasOne(x => x.Hmo)
                    .WithMany()
                    .HasForeignKey(x => x.HmoId)
                    .OnDelete(DeleteBehavior.Restrict);
                entity.HasOne(x => x.Provider)
                    .WithMany()
                    .HasForeignKey(x => x.ProviderId)
                    .OnDelete(DeleteBehavior.Restrict);
            });

            modelBuilder.Entity<Claim>(entity =>
            {
                entity.Property(x => x.Amount).HasColumnType("decimal(18,2)");
                entity.Property(x => x.ServiceCategory).HasMaxLength(150);
                entity.Property(x => x.ReferralFacility).HasMaxLength(200);
                entity.Property(x => x.AuthorizationNumber).HasMaxLength(100);
                entity.Property(x => x.ServiceProcedure).HasMaxLength(500);
                entity.Property(x => x.ApprovedTariff).HasColumnType("decimal(18,2)");
                entity.Property(x => x.AmountApproved).HasColumnType("decimal(18,2)");
                entity.Property(x => x.DeductionAmount).HasColumnType("decimal(18,2)");
                entity.Property(x => x.DeductionReason).HasMaxLength(1000);
                entity.Property(x => x.AmountPaid).HasColumnType("decimal(18,2)");
                entity.Property(x => x.HmoCertificationStatus).IsRequired().HasMaxLength(50).HasDefaultValue("Not Certified");
                entity.Property(x => x.HmoCertifiedBy).HasMaxLength(200);
                entity.Property(x => x.HmoCertificationNote).HasMaxLength(1000);
                entity.Property(x => x.IhsaVerificationStatus).IsRequired().HasMaxLength(50).HasDefaultValue("Not Ready");
                entity.Property(x => x.IhsaVerifiedBy).HasMaxLength(200);
                entity.Property(x => x.IhsaVerificationNote).HasMaxLength(1000);
                entity.Property(x => x.ReturnedForClarificationBy).HasMaxLength(200);
                entity.Property(x => x.ClarificationNote).HasMaxLength(1000);
                entity.HasIndex(x => x.HmoCertificationStatus);
                entity.HasIndex(x => x.IhsaVerificationStatus);
                entity.HasIndex(x => x.EncounterId);
                entity.HasIndex(x => x.AuthorizationNumber);
                entity.HasIndex(x => new { x.EnrolleeId, x.DateOfService, x.ServiceProcedure });
            });

            modelBuilder.Entity<ClaimQuery>(entity =>
            {
                entity.ToTable("ClaimQueries");
                entity.HasKey(x => x.Id);
                entity.Property(x => x.QueryNumber).IsRequired().HasMaxLength(40);
                entity.Property(x => x.Status).IsRequired().HasMaxLength(50).HasDefaultValue("Open");
                entity.Property(x => x.QueryRaised).IsRequired().HasMaxLength(2000);
                entity.Property(x => x.ResponsiblePerson).IsRequired().HasMaxLength(200);
                entity.Property(x => x.Response).HasMaxLength(2000);
                entity.Property(x => x.Resolution).HasMaxLength(2000);
                entity.Property(x => x.ClosureNote).HasMaxLength(1000);
                entity.Property(x => x.RaisedByName).HasMaxLength(200);
                entity.Property(x => x.RespondedByName).HasMaxLength(200);
                entity.Property(x => x.ResolvedByName).HasMaxLength(200);
                entity.Property(x => x.ClosedByName).HasMaxLength(200);
                entity.HasIndex(x => x.ClaimId);
                entity.HasIndex(x => x.Status);
                entity.HasOne(x => x.Claim)
                    .WithMany(x => x.Queries)
                    .HasForeignKey(x => x.ClaimId)
                    .OnDelete(DeleteBehavior.Restrict);
            });

            modelBuilder.Entity<ClaimAuditTrail>(entity =>
            {
                entity.ToTable("ClaimAuditTrails");
                entity.HasKey(x => x.Id);
                entity.Property(x => x.Action).IsRequired().HasMaxLength(100);
                entity.Property(x => x.PerformedByName).HasMaxLength(200);
                entity.Property(x => x.Summary).HasMaxLength(2000);
                entity.HasIndex(x => x.ClaimId);
                entity.HasOne(x => x.Claim)
                    .WithMany(x => x.AuditTrails)
                    .HasForeignKey(x => x.ClaimId)
                    .OnDelete(DeleteBehavior.Restrict);
            });
            modelBuilder.Entity<ClaimSupportingDocument>(entity =>
            {
                entity.ToTable("ClaimSupportingDocuments");
                entity.HasKey(x => x.Id);
                entity.Property(x => x.DocumentType).IsRequired().HasMaxLength(60);
                entity.Property(x => x.OriginalFileName).IsRequired().HasMaxLength(255);
                entity.Property(x => x.StoredFileName).IsRequired().HasMaxLength(255);
                entity.Property(x => x.FilePath).IsRequired().HasMaxLength(500);
                entity.Property(x => x.ContentType).HasMaxLength(100);
                entity.Property(x => x.UploadedByUserId).HasMaxLength(450);
                entity.Property(x => x.UploadedByName).HasMaxLength(200);
                entity.HasIndex(x => x.ClaimId);
                entity.HasOne(x => x.Claim)
                    .WithMany(x => x.SupportingDocuments)
                    .HasForeignKey(x => x.ClaimId)
                    .OnDelete(DeleteBehavior.Cascade);
            });

            modelBuilder.Entity<ReportEncounter>(entity =>
            {
                entity.HasOne(r => r.Enrollee).WithMany().HasForeignKey(r => r.EnrolleeId).OnDelete(DeleteBehavior.Restrict);
                entity.HasOne(r => r.Provider).WithMany().HasForeignKey(r => r.ProviderId).OnDelete(DeleteBehavior.Restrict);
                entity.HasOne<Hmo>().WithMany().HasForeignKey(r => r.HmoId).OnDelete(DeleteBehavior.Restrict);
                entity.HasOne<BulkEncounterUpload>().WithMany().HasForeignKey(r => r.UploadId).OnDelete(DeleteBehavior.Restrict);
                entity.HasIndex(r => new { r.UploadId, r.RowNumber }).IsUnique();
            });

            modelBuilder.Entity<Encounter>(entity =>
            {
                entity.Property(x => x.ServiceSetting)
                    .IsRequired()
                    .HasMaxLength(50)
                    .HasDefaultValue(EncounterServiceCatalog.Outpatient);

                entity.Property(x => x.ReasonForEncounter)
                    .IsRequired()
                    .HasMaxLength(100)
                    .HasDefaultValue("Acute illness");
                entity.Property(x => x.CapitationCharge).HasColumnType("decimal(18,2)");
                entity.Property(x => x.HmoVerificationStatus).IsRequired().HasMaxLength(50).HasDefaultValue("Submitted");
                entity.Property(x => x.HmoVerifiedBy).HasMaxLength(200);
                entity.Property(x => x.HmoVerificationNote).HasMaxLength(1000);
                entity.Property(x => x.IhsaVerificationStatus).IsRequired().HasMaxLength(50).HasDefaultValue("Not Ready");
                entity.Property(x => x.IhsaVerifiedBy).HasMaxLength(200);
                entity.Property(x => x.IhsaVerificationNote).HasMaxLength(1000);
                entity.Property(x => x.ReturnedForClarificationBy).HasMaxLength(200);
                entity.Property(x => x.ClarificationNote).HasMaxLength(1000);
                entity.HasIndex(x => x.HmoVerificationStatus);
                entity.HasIndex(x => x.IhsaVerificationStatus);
                entity.HasIndex(x => x.ClaimId);
                entity.HasOne(x => x.Claim)
                    .WithMany()
                    .HasForeignKey(x => x.ClaimId)
                    .OnDelete(DeleteBehavior.Restrict)
                    .IsRequired(false);
            });

            modelBuilder.Entity<EncounterQuery>(entity =>
            {
                entity.ToTable("EncounterQueries");
                entity.HasKey(x => x.Id);
                entity.Property(x => x.QueryNumber).IsRequired().HasMaxLength(40);
                entity.Property(x => x.Status).IsRequired().HasMaxLength(50).HasDefaultValue("Open");
                entity.Property(x => x.QueryRaised).IsRequired().HasMaxLength(2000);
                entity.Property(x => x.ResponsiblePerson).IsRequired().HasMaxLength(200);
                entity.Property(x => x.Response).HasMaxLength(2000);
                entity.Property(x => x.Resolution).HasMaxLength(2000);
                entity.Property(x => x.ClosureNote).HasMaxLength(1000);
                entity.Property(x => x.RaisedByName).HasMaxLength(200);
                entity.Property(x => x.RespondedByName).HasMaxLength(200);
                entity.Property(x => x.ResolvedByName).HasMaxLength(200);
                entity.Property(x => x.ClosedByName).HasMaxLength(200);
                entity.HasIndex(x => x.EncounterId);
                entity.HasIndex(x => x.Status);
                entity.HasOne(x => x.Encounter)
                    .WithMany(x => x.Queries)
                    .HasForeignKey(x => x.EncounterId)
                    .OnDelete(DeleteBehavior.Restrict);
            });

            modelBuilder.Entity<EncounterAuditTrail>(entity =>
            {
                entity.ToTable("EncounterAuditTrails");
                entity.HasKey(x => x.Id);
                entity.Property(x => x.Action).IsRequired().HasMaxLength(100);
                entity.Property(x => x.PerformedByName).HasMaxLength(200);
                entity.Property(x => x.Summary).HasMaxLength(2000);
                entity.HasIndex(x => x.EncounterId);
                entity.HasOne(x => x.Encounter)
                    .WithMany(x => x.AuditTrails)
                    .HasForeignKey(x => x.EncounterId)
                    .OnDelete(DeleteBehavior.Restrict);
            });

            modelBuilder.Entity<Doctor>(entity =>
            {
                entity.ToTable("Doctors");
                entity.HasKey(x => x.Id);
                entity.Property(x => x.FullName).IsRequired().HasMaxLength(200);
                entity.Property(x => x.MedicalLicenseNumber).IsRequired().HasMaxLength(100);
                entity.Property(x => x.Specialty).IsRequired().HasMaxLength(150);
                entity.Property(x => x.Designation).HasMaxLength(150);
                entity.Property(x => x.Phone).HasMaxLength(30);
                entity.Property(x => x.Email).HasMaxLength(150);
                entity.HasIndex(x => x.ProviderId);
                entity.HasIndex(x => new { x.ProviderId, x.MedicalLicenseNumber }).IsUnique();
                entity.HasOne(x => x.Provider)
                    .WithMany(x => x.Doctors)
                    .HasForeignKey(x => x.ProviderId)
                    .OnDelete(DeleteBehavior.Restrict);
            });

            modelBuilder.Entity<Complaint>(entity =>
            {
                entity.ToTable("Complaints");
                entity.HasKey(x => x.Id);
                entity.Property(x => x.ReferenceNumber).IsRequired().HasMaxLength(40);
                entity.Property(x => x.Subject).IsRequired().HasMaxLength(200);
                entity.Property(x => x.Description).IsRequired().HasMaxLength(3000);
                entity.Property(x => x.State).IsRequired().HasMaxLength(100);
                entity.Property(x => x.Lga).HasMaxLength(100);
                entity.Property(x => x.ComplainantCategory).IsRequired().HasMaxLength(50).HasDefaultValue("Enrollee");
                entity.Property(x => x.CommunicationChannel).IsRequired().HasMaxLength(80).HasDefaultValue("In person");
                entity.Property(x => x.SubmittedByUserId).HasMaxLength(450);
                entity.Property(x => x.SubmittedByName).HasMaxLength(200);
                entity.Property(x => x.SubmittedByRole).HasMaxLength(100);
                entity.Property(x => x.AssignedToUserId).HasMaxLength(450);
                entity.Property(x => x.AssignedToName).HasMaxLength(200);
                entity.Property(x => x.ResponsibleOrganization).HasMaxLength(200);
                entity.Property(x => x.ActionTaken).HasMaxLength(2000);
                entity.Property(x => x.EscalationDetails).HasMaxLength(2000);
                entity.Property(x => x.ResolutionNote).HasMaxLength(2000);
                entity.Property(x => x.ComplainantFeedback).HasMaxLength(1000);
                entity.HasIndex(x => x.ReferenceNumber).IsUnique();
                entity.HasIndex(x => x.Status);
                entity.HasIndex(x => x.Priority);
                entity.HasIndex(x => x.Category);
                entity.HasIndex(x => x.DateReceived);
                entity.HasIndex(x => x.ResolvedAt);
                entity.HasIndex(x => x.State);
                entity.HasIndex(x => x.HmoId);
                entity.HasIndex(x => x.ProviderId);
                entity.HasOne(x => x.Hmo)
                    .WithMany()
                    .HasForeignKey(x => x.HmoId)
                    .OnDelete(DeleteBehavior.Restrict);
                entity.HasOne(x => x.Provider)
                    .WithMany()
                    .HasForeignKey(x => x.ProviderId)
                    .OnDelete(DeleteBehavior.Restrict);
                entity.HasOne(x => x.Enrollee)
                    .WithMany()
                    .HasForeignKey(x => x.EnrolleeId)
                    .OnDelete(DeleteBehavior.Restrict);
            });

            // GLOBAL FIX — ALL decimal ? decimal(18,2)
            foreach (var property in modelBuilder.Model.GetEntityTypes()
                .SelectMany(t => t.GetProperties())
                .Where(p => p.ClrType == typeof(decimal)))
            {
                property.SetColumnType("decimal(18,2)");
            }

       
            base.OnModelCreating(modelBuilder);

            // FIX CASCADE DELETE ISSUE — THIS IS THE SOLUTION
            foreach (var relationship in modelBuilder.Model.GetEntityTypes()
                .SelectMany(e => e.GetForeignKeys()))
            {
                relationship.DeleteBehavior = DeleteBehavior.Restrict;
            }

            // OR — ONLY FIX SPECIFIC ONES (RECOMMENDED FOR PRODUCTION)
            modelBuilder.Entity<Claim>()
                .HasOne(c => c.Provider)
                .WithMany(p => p.Claims)
                .HasForeignKey(c => c.ProviderId)
                .OnDelete(DeleteBehavior.Restrict);  // NOT CASCADE!

            modelBuilder.Entity<Claim>()
                .HasOne(c => c.Enrollee)
                .WithMany(e => e.Claims)
                .HasForeignKey(c => c.EnrolleeId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<Encounter>()
                .HasOne(e => e.Provider)
                .WithMany(p => p.Encounters)
                .HasForeignKey(e => e.ProviderId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<Encounter>()
                .HasOne(e => e.Enrollee)
                .WithMany(e => e.Encounters)
                .HasForeignKey(e => e.EnrolleeId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<Encounter>()
                .HasOne(e => e.Doctor)
                .WithMany(d => d.Encounters)
                .HasForeignKey(e => e.DoctorId)
                .OnDelete(DeleteBehavior.Restrict)
                .IsRequired(false);
      
            modelBuilder.Entity<Enrollee>()
                .HasOne(e => e.Hmo)
                .WithMany(h => h.Enrollees)
                .HasForeignKey(e => e.HmoId)
                .OnDelete(DeleteBehavior.SetNull)    // Safe because HmoId is nullable
                .IsRequired(false);

            // Optional addresses are stored as empty strings in the existing non-null column.
            modelBuilder.Entity<Enrollee>()
                .Property(e => e.Address)
                .IsRequired();

            modelBuilder.Entity<Enrollee>()
                .HasOne(e => e.provider)
                .WithMany(p => p.Enrollees)
                .HasForeignKey(e => e.ProviderId)
                .OnDelete(DeleteBehavior.Restrict)
                .IsRequired(false);

            base.OnModelCreating(modelBuilder);
        

        // Optional: Keep cascade only for non-problematic ones
        // modelBuilder.Entity<Enrollee>().HasOne(e => e.Hmo).WithMany().OnDelete(DeleteBehavior.SetNull);
        }
    }
}







