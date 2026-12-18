using CTSHIPDashboard.Models;
using Microsoft.EntityFrameworkCore;

namespace CTSHIPDashboard.Data;

public partial class ApplicationDbContext
{
    // Negative report keys keep both identity ranges distinct in service counts.
    // These projections are read-only and must never feed billing or clinical actions.
    public IQueryable<VisitMetric> VisitMetrics
    {
        get
        {
            var visits = Encounters.Select(e => new
            {
                e.Id, e.ProviderId, e.EnrolleeId, e.VisitDate, e.Diagnosis, e.ReasonForEncounter,
                e.ServiceSetting, e.PatientOutcome, e.SelectedMedicinesData,
                State = e.Enrollee!.State, LGA = e.Enrollee.LGA, HmoId = (int?)e.Enrollee.HmoId
            }).Concat(ReportEncounters.Select(r => new
            {
                Id = -r.Id, r.ProviderId, r.EnrolleeId, r.VisitDate, r.Diagnosis,
                ReasonForEncounter = r.ReasonForEncounter ?? "", ServiceSetting = r.ServiceSetting ?? "",
                PatientOutcome = r.PatientOutcome ?? "", SelectedMedicinesData = r.Medicines,
                r.State, r.LGA, HmoId = (int?)r.HmoId
            }));

            return from v in visits.AsNoTracking()
                   join e in Enrollees.AsNoTracking() on v.EnrolleeId equals e.Id
                   select new VisitMetric
                   {
                       Id = v.Id, ProviderId = v.ProviderId, EnrolleeId = v.EnrolleeId, VisitDate = v.VisitDate,
                       Diagnosis = v.Diagnosis, ReasonForEncounter = v.ReasonForEncounter,
                       ServiceSetting = v.ServiceSetting, PatientOutcome = v.PatientOutcome,
                       SelectedMedicinesData = v.SelectedMedicinesData, State = v.State, LGA = v.LGA,
                       HmoId = v.HmoId, Enrollee = e
                   };
        }
    }

    public IQueryable<EncounterService> ServicesFor(IQueryable<VisitMetric> visits)
    {
        var services = EncounterServices.Select(s => new { s.EncounterId, s.ServiceName, s.ServiceSetting })
            .Concat(Set<ReportEncounterService>().Join(ReportEncounters, s => s.ReportEncounterId, r => r.Id, (s, r) => new
            {
                EncounterId = -r.Id, s.ServiceName, ServiceSetting = r.ServiceSetting ?? ""
            }));
        return from s in services.AsNoTracking()
               join v in visits on s.EncounterId equals v.Id
               select new EncounterService
               {
                   EncounterId = s.EncounterId, ServiceName = s.ServiceName, ServiceSetting = s.ServiceSetting
               };
    }
}

public sealed class VisitMetric
{
    public int Id { get; init; }
    public int ProviderId { get; init; }
    public int EnrolleeId { get; init; }
    public Enrollee Enrollee { get; init; } = null!;
    public int? HmoId { get; init; }
    public string? State { get; init; }
    public string? LGA { get; init; }
    public DateTime VisitDate { get; init; }
    public string? Diagnosis { get; init; }
    public string ReasonForEncounter { get; init; } = "";
    public string ServiceSetting { get; init; } = "";
    public string PatientOutcome { get; init; } = "";
    public string? SelectedMedicinesData { get; init; }
}
