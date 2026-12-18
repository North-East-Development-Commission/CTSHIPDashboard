using CTSHIPDashboard.Controllers;
using CTSHIPDashboard.Data;
using CTSHIPDashboard.Helpers;
using CTSHIPDashboard.Models;
using CTSHIPDashboard.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using OfficeOpenXml;

internal static class FlexibleBulkEncounterChecks
{
    public static async Task RunAsync(ApplicationDbContext db, Func<string, EncountersController> controller, Action<bool, string> check)
    {
        using (var workbook = new ExcelPackage())
        {
            var sheet = workbook.Workbook.Worksheets.Add("Dates");
            object[] dates = ["31/12/2025 2:30 PM", "12/31/2025 14:30", "2025-12-31T14:30:15", "31 Dec 2025", "31.12.2025", "20251231", new DateTime(2025, 12, 31), new DateTime(2025, 12, 31).ToOADate(), "2099-01-01", "2025-12-31T13:30:00Z"];
            foreach (object date in dates)
            {
                sheet.Cells[1, 1].Value = date;
                check(BulkEncounterUploadSchema.TryReadDate(sheet.Cells[1, 1], out _), $"flexible date accepts {date}");
            }
            sheet.Cells[1, 1].Value = "01/02/2026";
            BulkEncounterUploadSchema.TryReadDate(sheet.Cells[1, 1], out var dayFirst);
            check(dayFirst.Month == 2, "automatic numeric date parsing uses a consistent day-first interpretation");
            sheet.Cells[1, 1].Value = "not a date";
            check(!BulkEncounterUploadSchema.TryReadDate(sheet.Cells[1, 1], out _), "unreadable date is not fabricated");
        }
        foreach (string separator in new[] { ",", ";", "|", "\n", "\t", "•", " / ", " + " })
            check(BulkEncounterUploadSchema.Services("Counseling" + separator + "Custom care").Count == 2, "service separator accepted: " + separator.Replace("\n", "newline"));
        check(BulkEncounterUploadSchema.SplitValues("\"Care, extended\", Screening (A, B)").SequenceEqual(new[] { "Care, extended", "Screening (A, B)" }), "list parser preserves quoted and parenthesized commas");
        check(BulkEncounterUploadSchema.SplitValues("[\"A\",\"B\"]").Count == 2, "JSON service list accepted");

        db.Providers.Add(new Provider { Id = 3, HmoId = 1, Name = "Secondary Test", Level = "Secondary", IsActive = true, State = "Borno", LGA = "Jere", Phone = "", Email = "" });
        var enrollee = new Enrollee { EnrollmentNumber = "FLEX-UPLOAD", FullName = "Flexible Upload", HmoId = 1, ProviderId = 1,
            Gender = "Female", DateOfBirth = new DateTime(1990, 1, 1), State = "Borno", LGA = "Jere", Ward = "Test" };
        var hospital = new ReferredHospital { Name = "Flexible Referral Hospital", State = "Borno", Lga = "Jere" };
        db.Enrollees.Add(enrollee);
        db.ReferralHospitals.Add(hospital);
        await db.SaveChangesAsync();

        Dictionary<string, object> Row(string date) => new()
        {
            ["EnrollmentNumber"] = enrollee.EnrollmentNumber, ["VisitDate"] = date,
            ["ChiefComplaint"] = "Complaint", ["Diagnosis"] = "Diagnosis", ["TreatmentGiven"] = "Treatment",
            ["ReasonForEncounter"] = "Custom annual review", ["ServiceSetting"] = "Community clinic",
            ["ServicesProvided"] = "Custom outreach, Counseling", ["PatientOutcome"] = "Home monitoring"
        };
        async Task<(IActionResult Result, byte[] Source)> Upload(string level, params Dictionary<string, object>[] values)
        {
            var action = controller("HMO");
            var file = (FileContentResult)action.DownloadBulkUploadTemplate(level);
            using var workbook = new ExcelPackage(new MemoryStream(file.FileContents));
            var sheet = workbook.Workbook.Worksheets["Encounters"];
            var columns = Enumerable.Range(1, sheet.Dimension.End.Column).ToDictionary(column => sheet.Cells[1, column].Text, column => column);
            check((level == "Secondary") == columns.ContainsKey("ReferralReference"), "template columns follow selected encounter level");
            for (int index = 0; index < values.Length; index++)
                foreach (var cell in values[index]) sheet.Cells[index + 2, columns[cell.Key]].Value = cell.Value;
            byte[] bytes = workbook.GetAsByteArray();
            using var stream = new MemoryStream(bytes);
            return (await action.BulkUpload(new FormFile(stream, 0, stream.Length, "excelFile", "flexible.xlsx"), 1,
                level == "Secondary" ? 3 : 1, CancellationToken.None, level, clinicalImport: true), bytes);
        }

        var first = Row("15/11/2025 2:15 PM");
        first["Medicines"] = "Paracetamol, Amoxicillin";
        first["MedicineDosages"] = "500 mg; 250 mg";
        first["MedicineQuantities"] = "10; 6";
        first["ReferralHospital"] = hospital.Id.ToString();
        first["ReferralReason"] = "Specialist review";
        first["ReferralPriority"] = "Any custom priority";
        check((await Upload("Primary", first)).Result is RedirectToActionResult, "primary upload accepts custom clinical values, medicines and referral");
        var imported = await db.Encounters.Include(visit => visit.Services).Include(visit => visit.Prescriptions)
            .SingleAsync(visit => visit.EnrolleeId == enrollee.Id);
        check(imported.ReasonForEncounter == "Custom annual review" && imported.ServiceSetting == "Community clinic"
            && imported.PatientOutcome == "Home monitoring" && imported.Services.Any(service => service.ServiceName == "Custom outreach"), "custom values persist unchanged");
        check(imported.Prescriptions.Count == 2 && imported.Prescriptions.Sum(medicine => medicine.QuantityDispensed) == 16
            && imported.Prescriptions.All(medicine => !medicine.InventoryDeducted && medicine.DrugInventoryItemId == null), "optional dosages and quantities persist without changing inventory");
        check(await db.Referrals.AnyAsync(referral => referral.EncounterReference == imported.EncounterNumber && referral.ReferredHospitalId == hospital.Id), "uploaded referral appears in the referral register");
        var second = Row("2099-01-01 10:00");
        second["Medicines"] = "Names only drug";
        check((await Upload("Secondary", second)).Result is RedirectToActionResult, "secondary upload accepts an HMO enrollee assigned to a primary facility and a future date");
        check(await db.Encounters.AnyAsync(visit => visit.EnrolleeId == enrollee.Id && visit.ProviderId == 3 && visit.SubmittedToHmoAt != null
            && visit.SelectedMedicinesData!.Contains("Names only drug") && !visit.Prescriptions.Any()), "names-only medicine is saved without inventing dispensing quantities");

        var unreadable = Row("not a date");
        unreadable["Notes"] = "Original text must survive";
        var retained = await Upload("Primary", unreadable, Row("16/11/2025"));
        check(retained.Result is ViewResult && await db.BulkEncounterUploads.AnyAsync(upload => upload.SourceWorkbook == retained.Source), "unreadable rows retain their original workbook");
        var archive = await db.BulkEncounterUploads.OrderByDescending(upload => upload.CreatedAt).FirstAsync();
        check(archive.ReadRows().Count == 2 && archive.ReadRows()[0].Values["VisitDate"] == "not a date"
            && archive.ReadRows()[0].EncounterId == null && archive.ReadRows()[1].EncounterId != null, "one unreadable date does not prevent another row being recorded");
        check(await controller("HMO").DownloadBulkUploadSource(archive.Id, CancellationToken.None) is FileContentResult, "HMO can download its saved source");
        var foreignArchive = new BulkEncounterUpload { HmoId = 2, ProviderId = 1, SourceWorkbook = retained.Source };
        db.BulkEncounterUploads.Add(foreignArchive);
        await db.SaveChangesAsync();
        check(await controller("HMO").DownloadBulkUploadSource(foreignArchive.Id, CancellationToken.None) is ForbidResult,
            "HMO cannot download another HMO's original upload");
        var unnamedFields = Row("17/11/2025");
        unnamedFields["ReasonForEncounter"] = "";
        unnamedFields["ServicesProvided"] = "";
        unnamedFields["Medicines"] = "Optional medicine";
        unnamedFields["MedicineQuantities"] = "quantity unknown";
        check((await Upload("Primary", unnamedFields)).Result is RedirectToActionResult,
            "missing descriptive choices and unstructured medicine quantities do not block recording");
        var metrics = await new MonitoringIndicatorService(db).BuildDashboardAsync(null, null, 1, CancellationToken.None);
        check(metrics.EncounterValueMetrics.Any(metric => metric.Dimension == "Service setting" && metric.Value == "Community clinic")
            && metrics.EncounterValueMetrics.Any(metric => metric.Dimension == "Patient outcome" && metric.Value == "Home monitoring")
            && metrics.EncounterValueMetrics.Any(metric => metric.Dimension == "Medicine" && metric.Value == "Names only drug")
            && metrics.MostUsedServices.Any(service => service.ServiceName == "Custom outreach"), "custom settings, outcomes, medicines and services populate their metrics");
    }
}
