using CTSHIPDashboard.Helpers;
using CTSHIPDashboard.Models;
using CTSHIPDashboard.Services;
using Microsoft.EntityFrameworkCore;
using OfficeOpenXml;
using System.Data;

namespace CTSHIPDashboard.Controllers;

public partial class EncountersController
{
    private async Task<int> ImportReportsAsync(ExcelWorksheet sheet, int hmoId, int providerId, BulkEncounterUpload upload,
        List<string> errors, CancellationToken ct)
    {
        var range = sheet.DimensionByValue!;
        var secondary = upload.EncounterLevel == "Secondary";
        if (errors.Count > 0) return 0;
        var columns = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var supported = BulkEncounterUploadSchema.Headers("Secondary").Concat(["State", "LGA", "HmoName", "HmoCode", "FacilityName", "FacilityCode"])
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        for (int col = 1; col <= range.End.Column; col++)
        {
            string header = BulkEncounterUploadSchema.NormalizeHeader(sheet.Cells[1, col].Text);
            if (!supported.Contains(header) || range.End.Row < 2) continue;
            if (!sheet.Cells[2, col, range.End.Row, col].Any(cell => !string.IsNullOrWhiteSpace(cell.Text))) continue;
            if (!columns.TryAdd(header, col))
            {
                errors.Add($"Duplicate column {header}. Keep only one copy.");
                return 0;
            }
        }
        if (!columns.ContainsKey("EnrollmentNumber") || !columns.TryGetValue("VisitDate", out int dateColumn))
        {
            errors.Add("Include EnrollmentNumber and VisitDate in the first row.");
            return 0;
        }

        var candidates = new List<ReportEncounter>();
        var directory = await ReportFacilityDirectory.LoadAsync(_context, hmoId, providerId, ct);
        var locations = new Dictionary<int, Dictionary<string, string>>();
        int populated = 0;
        for (int row = 2; row <= range.End.Row; row++)
        {
            ct.ThrowIfCancellationRequested();
            string? Read(string name) => columns.TryGetValue(name, out int col)
                && sheet.Cells[row, col].Text.Trim() is { Length: > 0 } text ? text : null;
            if (columns.Keys.All(name => Read(name) == null)) continue;
            if (++populated > 100000)
            {
                errors.Add("Split the workbook into files with at most 100,000 populated rows.");
                return 0;
            }
            if (Read("EnrollmentNumber") is not { Length: <= 30 } number
                || !BulkEncounterUploadSchema.TryReadDate(sheet.Cells[row, dateColumn], out var date))
            {
                errors.Add($"Row {row}: Supply an enrolment number and a readable visit date.");
                continue;
            }
            var facility = directory.Resolve(providerId, Read("HmoName"), Read("HmoCode"),
                Read("FacilityName"), Read("FacilityCode"), Read("State"), secondary, out string problem);
            if (facility == null)
            {
                errors.Add($"Row {row}: {problem}");
                continue;
            }
            if (!locations.TryGetValue(facility.Id, out var choices))
            {
                choices = NorthEastLocationData.GetLgas(facility.State).ToDictionary(x => x, StringComparer.OrdinalIgnoreCase);
                choices.TryAdd(facility.LGA, facility.LGA);
                locations.Add(facility.Id, choices);
            }
            var lga = Read("LGA") ?? facility.LGA;
            if (!SameValue(Read("State") ?? facility.State, facility.State)
                || !choices.TryGetValue(lga, out var canonicalLga))
            {
                errors.Add($"Row {row}: Check the state and LGA for the selected facility.");
                continue;
            }
            candidates.Add(new ReportEncounter
            {
                HmoId = facility.HmoId, ProviderId = facility.Id, EncounterLevel = upload.EncounterLevel,
                UploadId = upload.Id, RowNumber = row, State = facility.State,
                LGA = canonicalLga,
                EnrollmentNumber = number, VisitDate = TrimToSecond(date), ChiefComplaint = Read("ChiefComplaint"),
                Diagnosis = Read("Diagnosis"), TreatmentGiven = Read("TreatmentGiven"), Notes = Read("Notes"),
                ReasonForEncounter = Read("ReasonForEncounter"), ServiceSetting = Read("ServiceSetting"),
                PatientOutcome = Read("PatientOutcome"), ServicesProvided = Read("ServicesProvided"),
                Medicines = Read("Medicines"), MedicineDosages = Read("MedicineDosages"),
                MedicineQuantities = Read("MedicineQuantities"), ReferralHospital = Read("ReferralHospital"),
                ReferralReason = Read("ReferralReason"), ReferralPriority = Read("ReferralPriority"),
                ReferralReference = Read("ReferralReference")
            });
        }
        if (populated == 0) errors.Add("Enter at least one encounter row.");
        if (candidates.Count == 0) return 0;

        var numbers = candidates.Select(r => r.EnrollmentNumber.ToUpperInvariant()).Distinct().ToArray();
        var providers = candidates.Select(r => r.ProviderId).Distinct().ToArray();
        var hmos = candidates.Select(r => r.HmoId).Distinct().ToArray();

        upload.ProviderId = providers.Length == 1 ? providers[0] : 0;
        var people = await _context.Enrollees.AsNoTracking()
            .Where(e => e.HmoId.HasValue && hmos.Contains(e.HmoId.Value)
                && (secondary || (e.ProviderId.HasValue && providers.Contains(e.ProviderId.Value)))
                && numbers.Contains(e.EnrollmentNumber.ToUpper()))
            .Select(e => new { e.Id, e.EnrollmentNumber, e.HmoId, e.ProviderId }).ToListAsync(ct);
        var byNumber = people.ToLookup(e => (e.HmoId!.Value, secondary ? 0 : e.ProviderId!.Value,
            e.EnrollmentNumber.ToUpperInvariant()));
        var first = candidates.Min(r => r.VisitDate);
        var last = candidates.Max(r => r.VisitDate);
        int validationErrors = errors.Count;
        return await _context.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            errors.RemoveRange(validationErrors, errors.Count - validationErrors);
            await using var transaction = await _context.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            try
            {
                var existing = await _context.Encounters
                    .Where(e => providers.Contains(e.ProviderId) && e.VisitDate >= first && e.VisitDate <= last)
                    .Select(e => new { e.ProviderId, e.EnrolleeId, e.VisitDate, Complaint = e.ChiefComplaint.Trim(),
                        Diagnosis = (e.Diagnosis ?? "").Trim(), Treatment = (e.TreatmentGiven ?? "").Trim() })
                    .Concat(_context.ReportEncounters
                        .Where(e => providers.Contains(e.ProviderId) && e.VisitDate >= first && e.VisitDate <= last)
                        .Select(e => new { e.ProviderId, e.EnrolleeId, e.VisitDate, Complaint = (e.ChiefComplaint ?? "").Trim(),
                            Diagnosis = (e.Diagnosis ?? "").Trim(), Treatment = (e.TreatmentGiven ?? "").Trim() }))
                    .ToListAsync(ct);
                var seen = existing.ToHashSet();
                int count = 0;
                // Flush bounded batches within one transaction. EF otherwise retains every
                // service and visit until the request ends, including their change snapshots.
                var batch = new List<ReportEncounter>(1000);
                async Task FlushAsync()
                {
                    await _context.SaveChangesAsync(ct);
                    foreach (var item in batch)
                    {
                        foreach (var service in item.Services.ToArray())
                            _context.Entry(service).State = EntityState.Detached;
                        _context.Entry(item).State = EntityState.Detached;
                        item.Services.Clear();
                    }
                    batch.Clear();
                }

                foreach (var report in candidates)
                {
                    ct.ThrowIfCancellationRequested();
                    var matches = byNumber[(report.HmoId, secondary ? 0 : report.ProviderId, report.EnrollmentNumber.ToUpperInvariant())];
                    if (matches.Count() != 1)
                    {
                        errors.Add($"Row {report.RowNumber}: No unique enrollee in the selected HMO and facility scope.");
                        continue;
                    }
                    report.EnrolleeId = matches.Single().Id;
                    if (!seen.Add(new { report.ProviderId, report.EnrolleeId, report.VisitDate, Complaint = report.ChiefComplaint ?? "",
                        Diagnosis = report.Diagnosis ?? "", Treatment = report.TreatmentGiven ?? "" }))
                    {
                        errors.Add($"Row {report.RowNumber}: Duplicate visit skipped.");
                        continue;
                    }
                    report.RefreshServices();
                    _context.ReportEncounters.Add(report);
                    batch.Add(report);
                    count++;
                    if (batch.Count == 1000) await FlushAsync();
                }
                if (errors.Count == 0 && hmos.Length == 1) upload.HmoId = hmos[0];
                upload.Message = $"{count:N0} report encounter(s) imported. {errors.Count:N0} issue(s).";
                await _context.SaveChangesAsync(ct);
                await transaction.CommitAsync(ct);
                return count;
            }
            catch
            {
                _context.ChangeTracker.Clear();
                _context.Attach(upload);
                foreach (var report in candidates) report.Id = 0;
                throw;
            }
        });
    }
}
