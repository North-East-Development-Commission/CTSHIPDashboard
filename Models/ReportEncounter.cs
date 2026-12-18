using Microsoft.AspNetCore.Mvc.ModelBinding.Validation;
using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;

namespace CTSHIPDashboard.Models;

[Index(nameof(HmoId), nameof(VisitDate))]
[Index(nameof(ProviderId), nameof(VisitDate))]
[Index(nameof(EnrolleeId), nameof(VisitDate))]
public class ReportEncounter
{
    public int Id { get; set; }
    public int HmoId { get; set; }
    public int ProviderId { get; set; }
    [ValidateNever] public Provider? Provider { get; set; }
    public int EnrolleeId { get; set; }
    [ValidateNever] public Enrollee? Enrollee { get; set; }
    public Guid? UploadId { get; set; }
    public int? RowNumber { get; set; }
    public string EncounterLevel { get; set; } = "Primary";
    public string State { get; set; } = "";
    public string LGA { get; set; } = "";
    [Required, MaxLength(30)] public string EnrollmentNumber { get; set; } = "";
    public DateTime VisitDate { get; set; }
    public string? ChiefComplaint { get; set; }
    public string? Diagnosis { get; set; }
    public string? TreatmentGiven { get; set; }
    public string? ReasonForEncounter { get; set; }
    public string? ServiceSetting { get; set; }
    public string? ServicesProvided { get; set; }
    public string? PatientOutcome { get; set; }
    public string? Notes { get; set; }
    public string? Medicines { get; set; }
    public string? MedicineDosages { get; set; }
    public string? MedicineQuantities { get; set; }
    public string? ReferralHospital { get; set; }
    public string? ReferralReason { get; set; }
    public string? ReferralPriority { get; set; }
    public string? ReferralReference { get; set; }
    [ValidateNever] public List<ReportEncounterService> Services { get; set; } = [];

    public void RefreshServices()
    {
        Services.Clear();
        foreach (var name in Helpers.BulkEncounterUploadSchema.Services(ServicesProvided ?? ""))
            Services.Add(new ReportEncounterService { ServiceName = name });
    }
}

public class ReportEncounterService
{
    public int Id { get; set; }
    public int ReportEncounterId { get; set; }
    public string ServiceName { get; set; } = "";
}
