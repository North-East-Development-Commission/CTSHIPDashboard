using CTSHIPDashboard.Helpers;
using CTSHIPDashboard.Models;
using CTSHIPDashboard.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;
using OfficeOpenXml;
using System.Data;
using System.Globalization;
using CTSHIPDashboard.Enums;
using CTSHIPDashboard.ViewModels;

namespace CTSHIPDashboard.Controllers;

public partial class EncountersController
{
    private const string EncounterUploadRoles = "CTSHIPAdmin,Admin,HMO";
    private const int EncounterUploadMaxRows = 500;
    private const int EncounterUploadMaxBytes = 100 * 1024 * 1024;

    [HttpGet]
    [Authorize(Roles = EncounterUploadRoles)]
    public async Task<IActionResult> BulkUpload(int hmoId, int providerId, CancellationToken cancellationToken,
        string encounterLevel = "Primary")
    {
        string? level = BulkEncounterUploadSchema.NormalizeLevel(encounterLevel);
        if (level == null) return BadRequest("Select Primary or Secondary encounter level.");
        int? scopedHmoId = null;
        if (!User.IsInRole("CTSHIPAdmin") && !User.IsInRole("Admin"))
        {
            scopedHmoId = (await _userManager.GetUserAsync(User))?.HmoId;
            if (!scopedHmoId.HasValue || (hmoId != 0 && hmoId != scopedHmoId.Value))
                return Forbid();
            hmoId = scopedHmoId.Value;
        }
        ViewBag.Hmos = new SelectList(await _context.Hmos.AsNoTracking()
            .Where(hmo => !scopedHmoId.HasValue || hmo.Id == scopedHmoId.Value)
            .OrderBy(hmo => hmo.Name).ToListAsync(cancellationToken), "Id", "Name", hmoId);
        ViewBag.Facilities = await _context.Providers.AsNoTracking()
            .Where(facility => facility.IsActive && (!scopedHmoId.HasValue || facility.HmoId == scopedHmoId.Value))
            .OrderBy(facility => facility.Name)
            .Select(facility => new EncounterUploadFacility(facility.Id, facility.HmoId, facility.Name, facility.State, facility.LGA, facility.Level))
            .ToListAsync(cancellationToken);
        ViewBag.SelectedHmoId = hmoId;
        ViewBag.SelectedProviderId = providerId;
        ViewBag.EncounterLevel = level;
        ViewBag.ReferralHospitals = await _context.ReferralHospitals.AsNoTracking()
            .Where(hospital => hospital.IsActive).OrderBy(hospital => hospital.Name).ToListAsync(cancellationToken);
        return View();
    }

    [HttpGet]
    [Authorize(Roles = EncounterUploadRoles)]
    public IActionResult DownloadBulkUploadTemplate(string encounterLevel = "Primary")
    {
        string? level = BulkEncounterUploadSchema.NormalizeLevel(encounterLevel);
        if (level == null) return BadRequest("Select Primary or Secondary encounter level.");
        var headers = BulkEncounterUploadSchema.Headers(level).Concat(new[] { "State", "LGA", "HmoName", "FacilityName", "HmoCode", "FacilityCode" }).ToArray();
        using var workbook = new ExcelPackage();
        workbook.Workbook.Properties.Subject = $"CTSHIP encounter upload: {level}";
        var sheet = workbook.Workbook.Worksheets.Add("Encounters");
        for (int column = 0; column < headers.Length; column++)
        {
            sheet.Cells[1, column + 1].Value = headers[column];
            sheet.Column(column + 1).Width = 24;
            if (column >= BulkEncounterUploadSchema.RequiredHeaders.Length)
            {
                string note = headers[column] == "PatientOutcome"
                    ? "Optional. Leave blank if unknown."
                    : "Optional. Add any relevant notes.";
                sheet.Cells[1, column + 1].AddComment(note, "CTSHIP");
            }
        }
        sheet.Cells[1, 1, 1, headers.Length].Style.Font.Bold = true;
        sheet.Column(1).Style.Numberformat.Format = "@";
        sheet.Column(2).Style.Numberformat.Format = "yyyy-mm-dd hh:mm:ss";
        sheet.View.FreezePanes(2, 1);

        var guide = workbook.Workbook.Worksheets.Add("Guide");
        string[][] lists =
        [
            EncounterReasonCatalog.All.ToArray(),
            [EncounterServiceCatalog.Outpatient, EncounterServiceCatalog.Inpatient],
            EncounterLookups.ServicesProvided.ToArray(),
            EncounterLookups.PatientOutcomes.ToArray()
        ];
        for (int column = 0; column < lists.Length; column++)
        {
            guide.Cells[1, column + 1].Value = new[] { "Example reasons", "Example settings", "Example services", "Example outcomes" }[column];
            guide.Column(column + 1).Width = 40;
            for (int row = 0; row < lists[column].Length; row++)
                guide.Cells[row + 2, column + 1].Value = lists[column][row];
        }
        string[] instructions =
        [
            $"{level} encounter template. Select the same level on the upload page.",
            "Use one row per visit; repeat EnrollmentNumber for repeat visits. For reports, enter HmoName and FacilityName per row or select them on the upload page. Use codes to distinguish identical names.",
            "VisitDate accepts Excel dates/serials and text dates with optional 12-hour/24-hour time, including future dates.",
            "Date formats are detected automatically. Numeric dates that can be interpreted both ways use day/month/year. Unrecognized values are preserved exactly in the original workbook.",
            "Reasons, settings, services and outcomes accept your own text. Examples are suggestions, not restrictions.",
            "Separate services and medicines with commas, semicolons, pipes, line breaks, tabs, bullets or a JSON string array. Quote names containing commas.",
            "Medicines, MedicineDosages and MedicineQuantities are optional. Put doses/quantities in the same order as names; separate entries using the same supported delimiters.",
            "Names alone are saved as medicine history. Supply a positive whole quantity for each medicine to create dispensing records; stock is not deducted by a historical upload.",
            "For a referral, fill ReferralHospital (ID or exact active hospital name) and ReferralReason. ReferralPriority is optional: Routine, Urgent or Emergency.",
            "Reports skip blank fields. State and LGA default to the facility. Use the Locations sheet for other LGAs in the same state.",
            "Reason: up to 100 characters; setting/outcome: 50; each service/medicine: 200; each dosage: 100.",
            level == "Secondary" ? "Secondary encounters may use any enrollee in the selected HMO, including those assigned to a primary facility. ReferralReference optionally records an existing or external referral reference in the notes." : "Primary encounters require the enrollee to be assigned to the selected facility."
        ];
        for (int i = 0; i < instructions.Length; i++)
        {
            guide.Cells[i + 1, 6].Value = instructions[i];
            guide.Cells[i + 1, 6].Style.WrapText = true;
            guide.Row(i + 1).Height = 48;
        }
        guide.Column(6).Width = 95;
        var hospitals = workbook.Workbook.Worksheets.Add("Referral hospitals");
        hospitals.Cells[1, 1].Value = "ReferralHospital ID";
        hospitals.Cells[1, 2].Value = "Hospital name";
        hospitals.Cells[1, 3].Value = "State";
        hospitals.Cells[1, 4].Value = "LGA";
        int hospitalRow = 2;
        foreach (var hospital in _context.ReferralHospitals.AsNoTracking().Where(h => h.IsActive).OrderBy(h => h.Name))
        {
            hospitals.Cells[hospitalRow, 1].Value = hospital.Id.ToString();
            hospitals.Cells[hospitalRow, 2].Value = hospital.Name;
            hospitals.Cells[hospitalRow, 3].Value = hospital.State;
            hospitals.Cells[hospitalRow++, 4].Value = hospital.Lga;
        }
        hospitals.Cells[1, 1, 1, 4].Style.Font.Bold = true;
        for (int column = 1; column <= 4; column++) hospitals.Column(column).Width = 40;

        var locations = workbook.Workbook.Worksheets.Add("Locations");
        locations.Cells[1, 1].Value = "State";
        locations.Cells[1, 2].Value = "LGA";
        locations.Cells[1, 1, 1, 2].Style.Font.Bold = true;
        int locationRow = 2;
        foreach (string state in NorthEastLocationData.States)
        foreach (string lga in NorthEastLocationData.GetLgas(state))
        {
            locations.Cells[locationRow, 1].Value = state;
            locations.Cells[locationRow++, 2].Value = lga;
        }
        locations.Column(1).Width = 20;
        locations.Column(2).Width = 35;
        locations.View.FreezePanes(2, 1);

        return File(workbook.GetAsByteArray(),
            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", $"{level}EncounterUploadTemplate.xlsx");
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Roles = EncounterUploadRoles)]
    [RequestSizeLimit(EncounterUploadMaxBytes + 64 * 1024)]
    public async Task<IActionResult> BulkUpload(IFormFile? excelFile, int hmoId, int providerId, CancellationToken cancellationToken,
        string encounterLevel = "Primary", bool clinicalImport = false)
    {
        string? level = BulkEncounterUploadSchema.NormalizeLevel(encounterLevel);
        if (level == null) return BadRequest("Select Primary or Secondary encounter level.");
        var user = await _userManager.GetUserAsync(User);
        if (user == null)
            return Forbid();
        if (IsHmoEncounterViewer)
        {
            if (user.HmoId is not > 0 || (hmoId != 0 && hmoId != user.HmoId)) return Forbid();
            hmoId = user.HmoId.Value;
        }

        async Task<IActionResult> ShowErrorsAsync(IReadOnlyList<string> errors)
        {
            ViewBag.UploadErrors = errors.Take(50).ToArray();
            ViewBag.UploadErrorCount = errors.Count;
            return await BulkUpload(hmoId, providerId, cancellationToken, level);
        }

        if (excelFile == null || excelFile.Length == 0 || excelFile.Length > EncounterUploadMaxBytes
            || !string.Equals(Path.GetExtension(excelFile.FileName), ".xlsx", StringComparison.OrdinalIgnoreCase))
            return await ShowErrorsAsync(["Select an Excel .xlsx file up to 100 MB."]);

        var facility = await _context.Providers.AsNoTracking()
            .SingleOrDefaultAsync(p => p.Id == providerId && (hmoId == 0 || p.HmoId == hmoId) && p.IsActive, cancellationToken);
        if (facility == null && (clinicalImport || providerId != 0))
            return await ShowErrorsAsync(["Select a facility belonging to your HMO."]);
        if (facility != null) hmoId = facility.HmoId;
        byte[] original = new byte[checked((int)excelFile.Length)];
        await using (var input = excelFile.OpenReadStream())
            await input.ReadExactlyAsync(original, cancellationToken);
        var upload = new BulkEncounterUpload
        {
            // An administrator workbook may contain more than one HMO, including rejected rows.
            // Keep its source admin-only until all rows have a confirmed single owner.
            HmoId = clinicalImport || IsHmoEncounterViewer ? hmoId : 0, ProviderId = providerId, EncounterLevel = level, DateOrder = "Auto",
            CreatedByUserId = user.Id, FileName = Path.GetFileName(excelFile.FileName)[..Math.Min(Path.GetFileName(excelFile.FileName).Length, 255)],
            SourceWorkbook = original, Message = "Original workbook saved."
        };
        _context.BulkEncounterUploads.Add(upload);
        await _context.SaveChangesAsync(cancellationToken);
        var savedRows = new List<BulkEncounterUploadRow>();
        var rows = new List<(int Row, string EnrollmentNumber, Encounter Visit, string Hospital)>();
        var errors = new List<string>();
        async Task<IActionResult> FinishAsync()
        {
            foreach (var saved in savedRows)
            {
                saved.EncounterId = rows.FirstOrDefault(item => item.Row == saved.RowNumber).Visit?.Id is > 0
                    ? rows.First(item => item.Row == saved.RowNumber).Visit.Id : null;
                saved.Notes = errors.Where(error => error.StartsWith($"Row {saved.RowNumber}: ", StringComparison.Ordinal)).ToList();
            }
            int imported = savedRows.Count(row => row.EncounterId.HasValue);
            upload.WriteRows(savedRows);
            upload.Message = $"{savedRows.Count} row(s) saved; {imported} encounter(s) recorded."
                + (savedRows.Any(row => !row.EncounterId.HasValue) ? " Unmatched or unreadable rows are retained in the original workbook." : "");
            _context.Entry(upload).State = EntityState.Modified;
            await _context.SaveChangesAsync(cancellationToken);
            TempData["Success"] = upload.Message;
            if (errors.Count > 0)
            {
                ViewBag.UploadSaved = true;
                return await ShowErrorsAsync(errors);
            }
            return RedirectToAction(nameof(BulkUpload), new { hmoId, providerId, encounterLevel = level });
        }
        try
        {
            using var stream = new MemoryStream(upload.SourceWorkbook);
            using var workbook = new ExcelPackage(stream);
            string subject = workbook.Workbook.Properties.Subject ?? "";
            if (subject.StartsWith("CTSHIP encounter upload:", StringComparison.Ordinal)
                && subject != $"CTSHIP encounter upload: {level}")
                errors.Add("The workbook was saved. Its template level differs from the selected encounter level.");
            var sheet = workbook.Workbook.Worksheets.FirstOrDefault();
            if (sheet?.DimensionByValue == null)
            {
                errors.Add("The workbook was saved. The first worksheet has no readable encounter rows.");
                return await FinishAsync();
            }
            if (!clinicalImport)
            {
                int count = await ImportReportsAsync(sheet, hmoId, providerId, upload, errors, cancellationToken);
                upload.Message = $"{count:N0} report encounter(s) imported. {errors.Count:N0} issue(s).";
                await _context.SaveChangesAsync(cancellationToken);
                TempData["Success"] = upload.Message;
                if (errors.Count == 0)
                    return RedirectToAction("Index", "ReportEncounters", new { providerId = upload.ProviderId > 0 ? (int?)upload.ProviderId : null });
                ViewBag.UploadSaved = true;
                return await ShowErrorsAsync(errors);
            }

            if (facility == null) return BadRequest();
            if (sheet.DimensionByValue.End.Row > EncounterUploadMaxRows + 1 || sheet.DimensionByValue.End.Column > 64)
            {
                errors.Add("The complete workbook was saved. Split into workbooks of up to 500 rows and 64 columns to record encounters.");
                return await FinishAsync();
            }

            var columns = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (int column = 1; column <= sheet.DimensionByValue.End.Column; column++)
            {
                string header = BulkEncounterUploadSchema.NormalizeHeader(sheet.Cells[1, column].Text);
                if (header.Length > 0 && !columns.TryAdd(header, column))
                    columns[header + $" ({column})"] = column;
            }

            var clinicalDirectory = await ReportFacilityDirectory.LoadAsync(_context, hmoId, providerId, cancellationToken);
            // Missing descriptive fields are recorded as supplied; only patient/date linking needs interpretation.

            for (int row = 2; row <= sheet.DimensionByValue.End.Row; row++)
            {
                string Read(string header) => columns.TryGetValue(header, out int column)
                    ? sheet.Cells[row, column].Text.Trim() : string.Empty;
                if (columns.Keys.All(header => Read(header).Length == 0))
                    continue;
                savedRows.Add(new BulkEncounterUploadRow
                {
                    RowNumber = row, Values = columns.ToDictionary(column => column.Key, column => sheet.Cells[row, column.Value].Text)
                });

                string? Optional(string field) => Read(field) is { Length: > 0 } value ? value : null;
                if (clinicalDirectory.Resolve(providerId, Optional("HmoName"), Optional("HmoCode"), Optional("FacilityName"),
                    Optional("FacilityCode"), Optional("State"), level == "Secondary", out var problem) == null)
                    errors.Add($"Row {row}: {problem}");
                string enrollmentNumber = Read("EnrollmentNumber");
                if (enrollmentNumber.Length is 0 or > 30)
                    errors.Add($"Row {row}: Enter a valid enrolment number.");
                DateTime visitDate = default;
                if (!columns.TryGetValue("VisitDate", out int dateColumn)
                    || !BulkEncounterUploadSchema.TryReadDate(sheet.Cells[row, dateColumn], out visitDate))
                    errors.Add($"Row {row}: Saved with original date '{Read("VisitDate")}'. A readable date is needed to place it in encounter metrics.");

                string reason = Read("ReasonForEncounter");
                string setting = Read("ServiceSetting");
                string outcome = Read("PatientOutcome");
                var visit = new Encounter
                {
                    ProviderId = providerId,
                    VisitDate = TrimToSecond(visitDate),
                    ChiefComplaint = Read("ChiefComplaint"),
                    Diagnosis = Read("Diagnosis"),
                    TreatmentGiven = Read("TreatmentGiven"),
                    ReasonForEncounter = BulkEncounterUploadSchema.Canonical(reason, EncounterReasonCatalog.All),
                    ServiceSetting = BulkEncounterUploadSchema.Canonical(setting, [EncounterServiceCatalog.Outpatient, EncounterServiceCatalog.Inpatient]),
                    PatientOutcome = outcome.Length == 0 ? "Treated"
                        : BulkEncounterUploadSchema.Canonical(outcome, EncounterLookups.PatientOutcomes),
                    SelectedServices = BulkEncounterUploadSchema.Services(Read("ServicesProvided")),
                    Notes = Read("Notes"),
                    AttendedBy = user.FullName ?? user.Email
                };

                if (visit.ReasonForEncounter.Length > 100 || visit.ServiceSetting.Length > 50 || visit.PatientOutcome.Length > 50
                    || visit.SelectedServices.Any(service => service.Length > 200))
                    errors.Add($"Row {row}: Original values saved. One or more values exceed the encounter field size and need shortening for encounter metrics.");
                ReadBulkMedicines(visit, Read("Medicines"), Read("MedicineDosages"), Read("MedicineQuantities"));
                visit.Referral = new EncounterReferralInputViewModel { ReasonForReferral = Read("ReferralReason") };
                string priority = Read("ReferralPriority");
                if (priority.Length > 0)
                {
                    if (Enum.TryParse<ReferralPriority>(priority, true, out var parsed) && Enum.IsDefined(parsed)) visit.Referral.Priority = parsed;
                    else visit.Notes += $"\nReferral priority as uploaded: {priority}";
                }
                if (Read("ReferralReason").Length > 1000) errors.Add($"Row {row}: ReferralReason may have up to 1000 characters.");
                if (Read("ReferralReference").Length > 0) visit.Notes += $"\nReferral reference: {Read("ReferralReference")}";
                visit.Status = SameValue(visit.PatientOutcome, "Referred") ? "Referred" : "Completed";

                rows.Add((row, enrollmentNumber, visit, Read("ReferralHospital")));
            }
        }
        catch (Exception exception) when (exception is InvalidDataException or IOException or ArgumentException or InvalidOperationException
            or System.Xml.XmlException or OfficeOpenXml.Packaging.Ionic.Zip.ZipException)
        {
            errors.Add("The original workbook was saved. It could not be interpreted as an unprotected Excel workbook.");
            return await FinishAsync();
        }

        if (rows.Count == 0)
            errors.Add("Enter at least one encounter row.");

        try
        {
            await _context.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
            {
                await using var transaction = await _context.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
                if (!(level == "Secondary" ? ProviderClaimAccessHelper.CanUseClaims(facility.Level) : SameValue(facility.Level, level)))
                {
                    errors.Add("The workbook was saved. Select the encounter level matching this facility to record encounters.");
                    return;
                }

                var numbers = rows.Select(row => row.EnrollmentNumber.ToUpperInvariant()).Distinct().ToArray();
                var enrollees = await _context.Enrollees.AsNoTracking()
                    .Include(e => e.Hmo)
                    .Where(e => (level == "Secondary" || e.ProviderId == providerId) && e.HmoId == hmoId && numbers.Contains(e.EnrollmentNumber.ToUpper()))
                    .ToListAsync(cancellationToken);
                var byNumber = enrollees.ToLookup(e => e.EnrollmentNumber, StringComparer.OrdinalIgnoreCase);
                var enrolleeIds = enrollees.Select(e => e.Id).ToArray();
                var dates = rows.Select(row => row.Visit.VisitDate).Distinct().ToArray();
                var existing = await _context.Encounters.AsNoTracking()
                    .Where(visit => visit.ProviderId == providerId && enrolleeIds.Contains(visit.EnrolleeId)
                        && dates.Contains(visit.VisitDate))
                    .Select(visit => new { visit.EnrolleeId, visit.VisitDate, visit.ChiefComplaint, visit.Diagnosis, visit.TreatmentGiven })
                    .ToListAsync(cancellationToken);
                var reports = await _context.ReportEncounters.AsNoTracking()
                    .Where(r => r.ProviderId == providerId && enrolleeIds.Contains(r.EnrolleeId) && dates.Contains(r.VisitDate))
                    .Select(r => new { r.EnrolleeId, r.VisitDate, ChiefComplaint = r.ChiefComplaint ?? "", r.Diagnosis, r.TreatmentGiven })
                    .ToListAsync(cancellationToken);
                var visits = existing.Concat(reports).Select(visit => (visit.EnrolleeId, visit.VisitDate, visit.ChiefComplaint.Trim(),
                    visit.Diagnosis?.Trim() ?? "", visit.TreatmentGiven?.Trim() ?? "")).ToHashSet();
                var hospitals = await _context.ReferralHospitals.Where(hospital => hospital.IsActive).ToListAsync(cancellationToken);

                foreach (var row in rows)
                {
                    var matches = byNumber[row.EnrollmentNumber];
                    if (matches.Count() != 1)
                    {
                        errors.Add($"Row {row.Row}: The enrolment number must identify one enrollee assigned to the selected HMO and facility.");
                        continue;
                    }

                    var visit = row.Visit;
                    visit.EnrolleeId = matches.Single().Id;
                    if (errors.Any(error => error.StartsWith($"Row {row.Row}: ", StringComparison.Ordinal))) continue;
                    if (row.Hospital.Length > 0)
                    {
                        var targets = hospitals.Where(hospital => SameValue(hospital.Id.ToString(), row.Hospital)
                            || SameValue(hospital.Name, row.Hospital)).ToArray();
                        if (targets.Length == 1)
                        {
                            visit.Referral.ReferredHospitalId = targets[0].Id;
                            visit.Referral.RequiresReferral = true;
                            if (!visit.SelectedServices.Contains("Referral Services", StringComparer.OrdinalIgnoreCase)) visit.SelectedServices.Add("Referral Services");
                            if (string.IsNullOrWhiteSpace(visit.Referral.ReasonForReferral)) visit.Referral.ReasonForReferral = visit.ReasonForEncounter;
                        }
                        else visit.Notes += $"\nReferral hospital as uploaded: {row.Hospital}\nReferral reason: {visit.Referral.ReasonForReferral}";
                    }
                    if (!visits.Add((visit.EnrolleeId, visit.VisitDate, visit.ChiefComplaint, visit.Diagnosis ?? "", visit.TreatmentGiven ?? "")))
                        errors.Add($"Row {row.Row}: This encounter duplicates an existing visit or another row.");
                }

                int sequence = await _context.Encounters.MaxAsync(visit => (int?)visit.Id, cancellationToken) ?? 0;
                try
                {
                    foreach (var row in rows)
                    {
                        if (errors.Any(error => error.StartsWith($"Row {row.Row}: ", StringComparison.Ordinal))) continue;
                        var visit = row.Visit;
                        visit.EncounterNumber = $"ECN-{CtshipClock.Today:yyyy}-{++sequence:D6}";
                        SetEncounterServices(visit);
                        await ApplyPrimaryProviderCapitationSubmissionAsync(visit, byNumber[row.EnrollmentNumber].Single(), facility, user);
                        if (level == "Secondary")
                        {
                            visit.SubmittedToHmoAt = DateTime.UtcNow;
                            visit.OriginalFacilityDataJson = BuildEncounterSourceSnapshot(visit, byNumber[row.EnrollmentNumber].Single(), facility);
                            visit.AuditTrails.Add(new EncounterAuditTrail { Action = "HMO.SecondaryBulkUploaded", PerformedByName = user.FullName,
                                Summary = "Secondary encounter uploaded by HMO; no claim or stock deduction created." });
                        }
                        if (visit.Referral.RequiresReferral && visit.Referral.ReferredHospitalId.HasValue)
                        {
                            var referral = BuildSubmittedReferralFromEncounter(visit, byNumber[row.EnrollmentNumber].Single(), facility, user);
                            _context.Referrals.Add(referral);
                            AddReferralAuditLogs(referral, user);
                        }
                        _context.Encounters.Add(visit);
                    }
                    await _context.SaveChangesAsync(cancellationToken);
                    await transaction.CommitAsync(cancellationToken);
                }
                catch
                {
                    _context.ChangeTracker.Clear();
                    foreach (var row in rows)
                    {
                        row.Visit.Id = 0;
                        row.Visit.Services.Clear();
                        row.Visit.AuditTrails.Clear();
                    }
                    throw;
                }
            });
        }
        catch (Exception exception) when (exception is DbUpdateException or System.Data.Common.DbException
            or Microsoft.EntityFrameworkCore.Storage.RetryLimitExceededException)
        {
            HttpContext.RequestServices.GetRequiredService<ILogger<EncountersController>>()
                .LogError(exception, "Bulk encounter upload failed for facility {ProviderId}", providerId);
            ViewBag.UploadUnconfirmed = true;
            errors.Add("The original workbook is saved. Encounter recording could not be confirmed; check the encounter list before retrying.");
            return await FinishAsync();
        }

        try
        {
            await _auditService.LogAsync("Encounter.BulkUploaded", AuditActor.Format(user, User.Identity?.Name),
                details: AuditActor.Details($"Provider:{providerId}", $"HMO:{hmoId}", $"Imported:{rows.Count(row => row.Visit.Id > 0)}"),
                cancellationToken: cancellationToken);
        }
        catch (Exception exception)
        {
            HttpContext.RequestServices.GetRequiredService<ILogger<EncountersController>>().LogWarning(exception,
                "Upload {UploadId} is saved; its audit notification could not be written", upload.Id);
        }
        return await FinishAsync();
    }

    [HttpGet]
    [Authorize(Roles = EncounterUploadRoles)]
    public async Task<IActionResult> DownloadBulkUploadSource(Guid id, CancellationToken cancellationToken)
    {
        var upload = await _context.BulkEncounterUploads.AsNoTracking().FirstOrDefaultAsync(item => item.Id == id, cancellationToken);
        if (upload == null) return NotFound();
        if (!User.IsInRole("CTSHIPAdmin") && !User.IsInRole("Admin"))
        {
            var user = await _userManager.GetUserAsync(User);
            if (user?.HmoId != upload.HmoId) return Forbid();
        }
        return File(upload.SourceWorkbook, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", upload.FileName);
    }

    private static void ReadBulkMedicines(Encounter visit, string medicines, string dosages, string quantities)
    {
        var names = BulkEncounterUploadSchema.SplitValues(medicines);
        var doses = BulkEncounterUploadSchema.SplitValues(dosages);
        var counts = BulkEncounterUploadSchema.SplitValues(quantities);
        visit.SelectedMedicinesData = names.Count > 0 ? System.Text.Json.JsonSerializer.Serialize(names) : null;
        if (names.Count > 0 && !visit.SelectedServices.Contains(EncounterServiceCatalog.PrescriptionService, StringComparer.OrdinalIgnoreCase))
            visit.SelectedServices.Add(EncounterServiceCatalog.PrescriptionService);
        if (dosages.Length > 0 || quantities.Length > 0)
            visit.Notes += $"\nMedicines as uploaded: {medicines}\nDosages as uploaded: {dosages}\nQuantities as uploaded: {quantities}";
        for (int index = 0; index < names.Count; index++)
        {
            string dose = index < doses.Count ? doses[index] : "";
            if (index >= counts.Count || !int.TryParse(counts[index], NumberStyles.Integer, CultureInfo.InvariantCulture, out int quantity)
                || quantity <= 0 || names[index].Length > 200 || dose.Length > 100) continue;
            visit.Prescriptions.Add(new EncounterPrescription
            {
                DrugName = names[index], Strength = dose.Length == 0 ? null : dose, QuantityDispensed = quantity,
                UnitOfMeasure = "Unit", InventoryDeducted = false, DispensedAt = visit.VisitDate
            });
        }
    }

    private static bool SameValue(string left, string right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    public sealed record EncounterUploadFacility(int Id, int HmoId, string Name, string State, string Lga, string Level = "Primary")
    {
        public string UploadLevel => ProviderClaimAccessHelper.CanUseClaims(Level) ? "Secondary" : Level;
    }
}
