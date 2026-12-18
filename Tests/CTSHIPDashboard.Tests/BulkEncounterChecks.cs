using System.Security.Claims;
using CTSHIPDashboard.Controllers;
using CTSHIPDashboard.Data;
using CTSHIPDashboard.Models;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.EntityFrameworkCore;
using OfficeOpenXml;

internal static class BulkEncounterChecks
{
    private const string Consultation = "General Outpatient Consultation";

    public static async Task RunAsync(ApplicationDbContext db, UserManager<ApplicationUser> users,
        IServiceProvider services, ApplicationUser owner, Action<bool, string> check)
    {
        db.Providers.Add(new Provider
        {
            Id = 2, HmoId = 1, Name = "Other Facility", State = "Borno", LGA = "Jere",
            Level = "Primary", Phone = "", Email = "", IsActive = true
        });
        var local = NewEnrollee("TEST-ENCOUNTER-LOCAL", 1);
        var foreign = NewEnrollee("TEST-ENCOUNTER-FOREIGN", 2);
        db.Enrollees.AddRange(local, foreign);
        await db.SaveChangesAsync();

        EncountersController CreateController(string role = "CTSHIPAdmin")
        {
            var http = new DefaultHttpContext
            {
                RequestServices = services,
                User = new ClaimsPrincipal(new ClaimsIdentity(new[]
                {
                    new System.Security.Claims.Claim(ClaimTypes.NameIdentifier, owner.Id),
                    new System.Security.Claims.Claim(ClaimTypes.Role, role)
                }, "test"))
            };
            var sink = new TestNotifications();
            return new EncountersController(db, users, sink, sink)
            {
                ControllerContext = new ControllerContext
                {
                    HttpContext = http,
                    RouteData = new Microsoft.AspNetCore.Routing.RouteData(),
                    ActionDescriptor = new Microsoft.AspNetCore.Mvc.Controllers.ControllerActionDescriptor()
                },
                TempData = new TempDataDictionary(http, new MemoryTempData())
            };
        }

        string uploadRole = "CTSHIPAdmin";
        async Task<IActionResult> UploadAsync(int hmoId, params string[] numbers)
        {
            var controller = CreateController(uploadRole);
            var template = (FileContentResult)controller.DownloadBulkUploadTemplate();
            using var workbook = new ExcelPackage(new MemoryStream(template.FileContents));
            var sheet = workbook.Workbook.Worksheets["Encounters"];
            for (int i = 0; i < numbers.Length; i++)
            {
                object[] values = [numbers[i], new DateTime(2025, 4, 10).AddMinutes(i), "Headache",
                    "Tension headache", "Rest and hydration", "Acute illness", "Outpatient", Consultation];
                for (int column = 0; column < values.Length; column++)
                    sheet.Cells[i + 2, column + 1].Value = values[column];
            }

            using var stream = new MemoryStream(workbook.GetAsByteArray());
            return await controller.BulkUpload(
                new FormFile(stream, 0, stream.Length, "excelFile", "encounters.xlsx"), hmoId, 1, CancellationToken.None, clinicalImport: true);
        }

        var originalHmoId = owner.HmoId;
        owner.HmoId = 1;
        await users.UpdateAsync(owner);
        var hmoController = CreateController("HMO");
        check(await hmoController.BulkUpload(0, 0, CancellationToken.None) is ViewResult
            && (int)hmoController.ViewData["SelectedHmoId"]! == 1
            && ((IReadOnlyList<EncountersController.EncounterUploadFacility>)hmoController.ViewData["Facilities"]!)
                .All(facility => facility.HmoId == 1), "HMO upload page selects and scopes facilities to the assigned HMO");
        check(await hmoController.BulkUpload(2, 0, CancellationToken.None) is ForbidResult,
            "HMO cannot view another HMO's bulk upload");
        check(await hmoController.BulkUpload(null, 2, 1, CancellationToken.None) is ForbidResult,
            "HMO cannot post encounters for another HMO");
        owner.HmoId = null;
        await users.UpdateAsync(owner);
        check(await hmoController.BulkUpload(0, 0, CancellationToken.None) is ForbidResult,
            "HMO without an assignment cannot use bulk upload");
        owner.HmoId = originalHmoId;
        await users.UpdateAsync(owner);

        var imported = db.Encounters.AsNoTracking().Where(visit => visit.EnrolleeId == local.Id || visit.EnrolleeId == foreign.Id);
        check(await UploadAsync(1, local.EnrollmentNumber, foreign.EnrollmentNumber) is ViewResult mixed
            && ((string[])mixed.ViewData["UploadErrors"]!).Any(error => error.StartsWith("Row 3: The enrolment number"))
            && await imported.CountAsync() == 1
            && await db.BulkEncounterUploads.AnyAsync(), "bulk encounter records matching rows and preserves unmatched rows in the saved upload");
        var mixedIds = await imported.Select(visit => visit.Id).ToListAsync();
        db.EncounterAuditTrails.RemoveRange(await db.EncounterAuditTrails.Where(item => mixedIds.Contains(item.EncounterId)).ToListAsync());
        db.EncounterServices.RemoveRange(await db.EncounterServices.Where(item => mixedIds.Contains(item.EncounterId)).ToListAsync());
        db.Encounters.RemoveRange(await db.Encounters.Where(visit => mixedIds.Contains(visit.Id)).ToListAsync());
        await db.SaveChangesAsync();
        check(await UploadAsync(2, local.EnrollmentNumber) is ViewResult && !await imported.AnyAsync(),
            "bulk encounter rejects a facility outside the posted HMO");
        check(await UploadAsync(1, "UNKNOWN-NUMBER") is ViewResult && !await imported.AnyAsync(),
            "bulk encounter rejects an unknown enrolment number");
        check(await UploadAsync(1, local.EnrollmentNumber.ToLowerInvariant(), local.EnrollmentNumber) is RedirectToActionResult
            && await imported.CountAsync(visit => visit.EnrolleeId == local.Id && visit.ProviderId == 1
                && visit.Services.Any(service => service.ServiceName == Consultation) && visit.SubmittedToHmoAt != null
                && visit.PatientOutcome == "Treated") == 2,
            "bulk encounter imports two visits from the template and submits them for HMO verification");
        check(await UploadAsync(1, local.EnrollmentNumber) is ViewResult && await imported.CountAsync() == 2,
            "re-uploading a previously imported encounter does not create duplicates");

        db.Hmos.Add(new Hmo { Id = 2, Name = "Other HMO", RegistrationNumber = "OTHER-HMO" });
        var otherHmoEnrollee = NewEnrollee("TEST-OTHER-HMO", 1);
        otherHmoEnrollee.HmoId = 2;
        db.Enrollees.Add(otherHmoEnrollee);
        await db.SaveChangesAsync();
        var otherHmoVisit = new Encounter { EnrolleeId = otherHmoEnrollee.Id, ProviderId = 1,
            EncounterNumber = "OTHER-HMO-VISIT", ChiefComplaint = "Other HMO complaint" };
        var otherFacilityVisit = new Encounter { EnrolleeId = foreign.Id, ProviderId = 2,
            EncounterNumber = "OWN-HMO-OTHER-FACILITY", ChiefComplaint = "Own HMO complaint" };
        db.Encounters.AddRange(otherHmoVisit, otherFacilityVisit);
        await db.SaveChangesAsync();
        owner.HmoId = 1;
        await users.UpdateAsync(owner);
        var hmoViewer = CreateController("HMO");
        var list = (ViewResult)await hmoViewer.Index();
        var visible = ((IEnumerable<Encounter>)list.Model!).ToArray();
        check(visible.Length > 0 && visible.All(visit => visit.Enrollee!.HmoId == 1)
            && visible.Any(visit => visit.Id == otherFacilityVisit.Id)
            && (int)list.ViewData["TotalItems"]! == visible.Length,
            "HMO encounter list and total include only its enrollees across facilities");
        check(list.ViewData["CanManageEncounters"] is false, "HMO encounter list hides manual management controls");
        var facilityList = (ViewResult)await hmoViewer.Index(providerId: 2);
        var facilityVisits = ((IEnumerable<Encounter>)facilityList.Model!).ToArray();
        check(facilityVisits.Length == 1 && facilityVisits[0].Id == otherFacilityVisit.Id
            && (int)facilityList.ViewData["TotalItems"]! == 1
            && (int)facilityList.ViewData["ProviderId"]! == 2,
            "HMO facility filter scopes records and totals and retains the selection");
        var facilitySearch = (ViewResult)await hmoViewer.Index(search: foreign.EnrollmentNumber, status: "Treated", providerId: 2);
        check(((IEnumerable<Encounter>)facilitySearch.Model!).Single().Id == otherFacilityVisit.Id,
            "HMO facility filter combines with enrollee search and patient outcome");
        var unknownFacility = (ViewResult)await hmoViewer.Index(providerId: 999999);
        check(!((IEnumerable<Encounter>)unknownFacility.Model!).Any(), "unknown facility filter returns no encounters");
        owner.HmoId = 2;
        await users.UpdateAsync(owner);
        var otherHmoList = (ViewResult)await hmoViewer.Index(providerId: 2);
        check(!((IEnumerable<Encounter>)otherHmoList.Model!).Any()
            && !((Microsoft.AspNetCore.Mvc.Rendering.SelectList)otherHmoList.ViewData["Facilities"]!)
                .Any(facility => facility.Value == "2"),
            "HMO facility options and forged facility filters cannot expose another HMO's encounters");
        owner.HmoId = 1;
        await users.UpdateAsync(owner);
        var searched = (ViewResult)await hmoViewer.Index("TEST-OTHER-HMO");
        check(!((IEnumerable<Encounter>)searched.Model!).Any()
            && (int)searched.ViewData["TotalItems"]! == 0, "HMO search cannot expose another HMO's enrollee");
        check(await hmoViewer.Details(otherFacilityVisit.Id) is ViewResult,
            "HMO can view encounter details for its enrollee at another facility");
        check(await hmoViewer.Details(otherHmoVisit.Id) is NotFoundResult,
            "HMO cannot open another HMO's encounter by ID even at the same facility");
        var hmoUploadEnrollee = NewEnrollee("TEST-HMO-UPLOAD", 1);
        db.Enrollees.Add(hmoUploadEnrollee);
        await db.SaveChangesAsync();
        uploadRole = "HMO";
        check(await UploadAsync(1, hmoUploadEnrollee.EnrollmentNumber) is RedirectToActionResult
            && await db.Encounters.AnyAsync(visit => visit.EnrolleeId == hmoUploadEnrollee.Id),
            "HMO retains successful bulk encounter upload for its own enrollee");

        foreach (var action in new[] { "Index", "Details", "BulkUpload", "DownloadBulkUploadTemplate", "Create", "Edit", "Delete", "RespondEncounterQuery", "SearchEnrollee" })
        {
            hmoViewer.ControllerContext.ActionDescriptor.RouteValues["action"] = action;
            var filters = new List<Microsoft.AspNetCore.Mvc.Filters.IFilterMetadata>();
            var executing = new Microsoft.AspNetCore.Mvc.Filters.ActionExecutingContext(
                hmoViewer.ControllerContext, filters, new Dictionary<string, object?>(), hmoViewer);
            bool reachedAction = false;
            await hmoViewer.OnActionExecutionAsync(executing, () =>
            {
                reachedAction = true;
                return Task.FromResult(new Microsoft.AspNetCore.Mvc.Filters.ActionExecutedContext(
                    hmoViewer.ControllerContext, filters, hmoViewer));
            });
            bool allowed = action is "Index" or "Details" or "BulkUpload" or "DownloadBulkUploadTemplate";
            check(reachedAction == allowed && (allowed || executing.Result is ForbidResult),
                $"HMO action access: {action} {(allowed ? "allowed" : "blocked")}");
        }
        owner.HmoId = null;
        await users.UpdateAsync(owner);
        check(await hmoViewer.Index() is ForbidResult && await hmoViewer.Details(otherFacilityVisit.Id) is ForbidResult,
            "HMO without an assignment cannot list or view patient encounters");
        check(await CreateController().Details(otherHmoVisit.Id) is ViewResult,
            "administrator retains cross-HMO encounter detail access");
        owner.HmoId = originalHmoId;
        await users.UpdateAsync(owner);
        await FlexibleBulkEncounterChecks.RunAsync(db, CreateController, check);

        int before = await db.Encounters.CountAsync();
        using var reports = new ExcelPackage();
        var sheet = reports.Workbook.Worksheets.Add("Encounters");
        sheet.Cells[1, 1].Value = "EnrollmentNumber";
        sheet.Cells[1, 3].Value = "VisitDate";
        sheet.Cells[1, 4].Value = "ServicesProvided";
        sheet.Cells[1, 5].Value = "LGA";
        sheet.Cells[1, 90].Value = "Notes";
        for (int i = 0; i < 20000; i++)
        {
            sheet.Cells[i + 3, 1].Value = local.EnrollmentNumber;
            sheet.Cells[i + 3, 3].Value = new DateTime(2026, 1, 1).AddMinutes(i);
            sheet.Cells[i + 3, 4].Value = "Report consultation";
            sheet.Cells[i + 3, 5].Value = "Bama";
        }
        byte[] data = reports.GetAsByteArray();
        async Task<IActionResult> Import()
        {
            using var input = new MemoryStream(data);
            return await CreateController("HMO").BulkUpload(new FormFile(input, 0, data.Length, "excelFile", "reports.xlsx"),
                1, 1, CancellationToken.None);
        }
        check(await Import() is RedirectToActionResult && await db.ReportEncounters.CountAsync() == 20000
            && await db.Encounters.CountAsync() == before, "20,000 sparse report rows import without creating clinical records");
        check(await Import() is ViewResult && await db.ReportEncounters.CountAsync() == 20000, "re-upload skips duplicates");
        var scoped = db.VisitMetrics.Where(v => v.HmoId == 1 && v.State == "Borno" && v.LGA == "Bama");
        check(await db.VisitMetrics.CountAsync() == before + 20000 && await scoped.CountAsync() == 20000
            && await scoped.Select(v => v.EnrolleeId).Distinct().CountAsync() == 1
            && await scoped.Select(v => v.VisitDate.Date).Distinct().CountAsync() == 14
            && await db.ServicesFor(scoped).CountAsync() == 20000, "combined metrics preserve LGA, service, patient and visit-day counts");
        var reportDashboard = await new CTSHIPDashboard.Services.MonitoringIndicatorService(db)
            .BuildDashboardAsync("Borno", "Bama", 1, CancellationToken.None);
        check(reportDashboard.TotalEncounters == 20000 && reportDashboard.TotalVisits == 14, "scoped dashboard includes reports");
        var firstReport = await db.ReportEncounters.FirstAsync();
        var manager = new ReportEncountersController(db, users) { ControllerContext = CreateController("HMO").ControllerContext };
        owner.HmoId = 2;
        await users.UpdateAsync(owner);
        check(await manager.Edit(firstReport.Id, 1) is NotFoundResult && await manager.Delete(firstReport.Id) is NotFoundResult,
            "HMO cannot edit or delete foreign reports");
        owner.HmoId = 1;
        await users.UpdateAsync(owner);
        check(await manager.Delete(firstReport.Id) is RedirectToActionResult && await db.ServicesFor(scoped).CountAsync() == 19999,
            "deleting a report removes its service contribution");
        async Task<IActionResult> SaveReport(int id, string servicesText)
        {
            var editor = new ReportEncountersController(db, users) { ControllerContext = CreateController("HMO").ControllerContext };
            editor.ControllerContext.ValueProviderFactories.Add(new Microsoft.AspNetCore.Mvc.ModelBinding.FormValueProviderFactory());
            editor.Request.ContentType = "application/x-www-form-urlencoded";
            editor.Request.Form = new FormCollection(new Dictionary<string, Microsoft.Extensions.Primitives.StringValues>
            {
                ["EnrollmentNumber"] = local.EnrollmentNumber, ["VisitDate"] = "2026-04-16T10:00:00",
                ["LGA"] = "Jere", ["ServicesProvided"] = servicesText, ["HmoId"] = "2"
            });
            var result = await editor.Save(id, 1);
            foreach (var item in editor.ModelState)
                foreach (var error in item.Value.Errors)
                    Console.WriteLine($"Validation {item.Key}: {error.ErrorMessage} {error.Exception?.Message}");
            return result;
        }
        check(await SaveReport(0, "Report screening") is RedirectToActionResult, "manual report creation");
        int manualId = await db.ReportEncounters.Where(r => r.UploadId == null && r.HmoId == 1).Select(r => r.Id).SingleAsync();
        check(await SaveReport(manualId, "Updated screening") is RedirectToActionResult &&
            await db.ServicesFor(db.VisitMetrics.Where(v => v.Id == -manualId)).Select(s => s.ServiceName).SingleAsync() == "Updated screening",
            "manual edit replaces service metrics and rejects posted HMO overrides");
        await FacilityIndicatorChecks.RunAsync(db, check);
        db.Providers.Add(new Provider { Id = 902, HmoId = 2, Name = "Test Facility", State = "Borno", LGA = "Jere",
            Code = "SECOND-902", Level = "Primary", Phone = "", Email = "", IsActive = true });
        var remote = NewEnrollee("MATCH-REMOTE", 902);
        remote.HmoId = 2;
        db.Enrollees.Add(remote);
        await db.SaveChangesAsync();
        async Task<IActionResult> Match(string role, int month, params string[][] records)
        {
            using var book = new ExcelPackage();
            var tab = book.Workbook.Worksheets.Add("Visits");
            string[] headers = ["HMO Name", "Provider Name", "EnrollmentNumber", "Facility Code", "VisitDate"];
            for (int col = 0; col < headers.Length; col++) tab.Cells[1, col + 1].Value = headers[col];
            for (int i = 0; i < records.Length; i++)
            {
                for (int col = 0; col < records[i].Length; col++) tab.Cells[i + 2, col + 1].Value = records[i][col];
                tab.Cells[i + 2, 5].Value = new DateTime(2027, month, 1).AddMinutes(i);
            }
            using var input = new MemoryStream(book.GetAsByteArray());
            return await CreateController(role).BulkUpload(new FormFile(input, 0, input.Length, "excelFile", "names.xlsx"),
                0, 0, CancellationToken.None);
        }
        check(await Match("Admin", 1, ["test  hmo", "TEST Facility", local.EnrollmentNumber],
            ["Other HMO", "Test Facility", remote.EnrollmentNumber], ["Test HMO", "Other Facility", foreign.EnrollmentNumber])
            is RedirectToActionResult && await db.ReportEncounters.CountAsync(r => r.VisitDate.Year == 2027) == 3
            && await db.ReportEncounters.AnyAsync(r => r.ProviderId == 902 && r.HmoId == 2 && r.EnrolleeId == remote.Id),
            "Excel HMO and provider names map multiple HMOs and facilities without manual selections");
        var mixedArchive = await db.BulkEncounterUploads.SingleAsync(u => u.FileName == "names.xlsx");
        check(await CreateController("HMO").DownloadBulkUploadSource(mixedArchive.Id, default) is ForbidResult,
            "mixed HMO workbook is never downloadable by an individual HMO");
        check(await Match("HMO", 2, ["Other HMO", "Test Facility", remote.EnrollmentNumber],
            ["Test HMO", "Test Facility", local.EnrollmentNumber]) is ViewResult
            && await db.ReportEncounters.CountAsync(r => r.VisitDate.Year == 2027 && r.VisitDate.Month == 2) == 1,
            "HMO auto-match rejects other HMOs and accepts its own row");
        check(await Match("Admin", 3, ["", "Test Facility", local.EnrollmentNumber],
            ["", "Test Facility", remote.EnrollmentNumber, "SECOND-902"]) is ViewResult
            && await db.ReportEncounters.CountAsync(r => r.VisitDate.Year == 2027 && r.VisitDate.Month == 3) == 1
            && await db.ReportEncounters.AnyAsync(r => r.VisitDate.Year == 2027 && r.VisitDate.Month == 3 && r.ProviderId == 902),
            "ambiguous names require a distinguishing code or HMO");
        check(await manager.Indicators(902) is NotFoundResult && await manager.Indicators(1) is ViewResult,
            "report indicators enforce the signed-in HMO facility scope");
        ReportEncountersController Viewer(string role) =>
            new(db, users) { ControllerContext = CreateController(role).ControllerContext };
        int outsideId = await db.ReportEncounters.Where(r => r.ProviderId == 902).Select(r => r.Id).FirstAsync();
        check(await manager.Details(outsideId) is NotFoundResult, "HMO cannot open another HMO report by ID");
        foreach (var role in new[] { "NEDCAdmin", "Monitoring", "IHSA", "NHIA", "SSHIA", "StateOffice",
            "HmoEnrollmentOfficer", "Reviewer", "Finance" })
        {
            var viewer = Viewer(role);
            check(await viewer.Index(1, null) is ViewResult && await viewer.Details(manualId) is ViewResult
                && await viewer.Indicators(1) is ViewResult, $"{role} can read scoped reports and indicators");
            check(await viewer.Edit(manualId, 1) is ForbidResult && await viewer.Save(manualId, 1) is ForbidResult
                && await viewer.Delete(manualId) is ForbidResult, $"{role} cannot create, edit or delete reports");
        }
        var oldState = owner.State;
        owner.State = "Adamawa";
        await users.UpdateAsync(owner);
        check(await Viewer("StateOffice").Details(manualId) is NotFoundResult
            && await Viewer("SSHIA").Indicators(1) is NotFoundResult
            && await Viewer("StateOffice").Index(1, null) is NotFoundResult, "state roles cannot cross state boundaries");
        owner.State = oldState;
        owner.ProviderId = 1;
        await users.UpdateAsync(owner);
        foreach (var role in new[] { "Provider", "ReferralPro", "HmoEnrollmentOfficer" })
        {
            var reader = Viewer(role);
            check(await reader.Details(manualId) is ViewResult && await reader.Details(outsideId) is NotFoundResult
                && await reader.Indicators(2) is NotFoundResult && await reader.Delete(manualId) is ForbidResult
                && (await reader.Indicators(null) as ViewResult)?.Model is CTSHIPDashboard.Services.IndicatorScope { ProviderId: 1 },
                $"{role} report access stays locked to assigned facility");
        }
        owner.ProviderId = null;
        await users.UpdateAsync(owner);
        check(await Viewer("Provider").Index(null, null) is ForbidResult && await Viewer("Unassigned").Details(manualId) is ForbidResult,
            "missing provider assignment and unrecognized roles cannot read reports");
        await using var sql = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlServer("Server=localhost;Database=TranslationOnly;Integrated Security=true").Options);
        var visits = sql.VisitMetrics.Where(v => v.HmoId == 1 && v.State == "Borno");
        check(visits.Select(v => new { v.Enrollee.Gender, v.VisitDate.Date }).Distinct().ToQueryString().Contains("UNION ALL")
            && sql.ServicesFor(visits).GroupBy(s => s.ServiceName).Select(g => new { g.Key, Count = g.Count() })
                .ToQueryString().Contains("UNION ALL"), "SQL Server translates combined demographic and service queries");
    }

    private static Enrollee NewEnrollee(string number, int facilityId) => new()
    {
        FullName = "Test Encounter Enrollee", EnrollmentNumber = number, Gender = "Female",
        DateOfBirth = new DateTime(1990, 1, 1), State = "Borno", LGA = "Jere", Ward = "Test",
        HmoId = 1, ProviderId = facilityId
    };
}
