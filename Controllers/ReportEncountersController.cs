using CTSHIPDashboard.Services;
using CTSHIPDashboard.Data;
using CTSHIPDashboard.Helpers;
using CTSHIPDashboard.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;

namespace CTSHIPDashboard.Controllers;

[Authorize(Roles = ReportEncounterAccess.Readers)]
[AutoValidateAntiforgeryToken]
public class ReportEncountersController(ApplicationDbContext db, UserManager<ApplicationUser> users) : Controller
{
    private async Task<IndicatorScope?> ScopeAsync() =>
        await ReportEncounterAccess.ResolveAsync(db, User, await users.GetUserAsync(User));

    private IQueryable<Provider> Facilities(IndicatorScope scope)
    {
        var query = db.Providers.AsQueryable();
        if (scope.HmoId.HasValue) query = query.Where(p => p.HmoId == scope.HmoId);
        if (scope.ProviderId.HasValue) query = query.Where(p => p.Id == scope.ProviderId);
        if (scope.State != null) query = query.Where(p => p.State == scope.State);
        return query;
    }

    private IQueryable<ReportEncounter> Reports(IndicatorScope scope)
    {
        var query = db.ReportEncounters.AsQueryable();
        if (scope.HmoId.HasValue) query = query.Where(r => r.HmoId == scope.HmoId);
        if (scope.ProviderId.HasValue) query = query.Where(r => r.ProviderId == scope.ProviderId);
        if (scope.State != null) query = query.Where(r => r.State == scope.State);
        return query;
    }

    private async Task LoadFacilitiesAsync(IndicatorScope scope, int? providerId)
    {
        ViewBag.Facilities = new SelectList(await Facilities(scope).AsNoTracking()
            .Where(p => p.IsActive || p.Id == providerId)
            .OrderBy(p => p.Name).Select(p => new { p.Id, Label = p.Name + " (" + p.LGA + ", " + p.State + ")" })
            .ToListAsync(), "Id", "Label", providerId);
        ViewBag.ProviderId = providerId;
    }

    [HttpGet]
    public async Task<IActionResult> Indicators(int? providerId)
    {
        var scope = await ScopeAsync();
        if (scope == null) return Forbid();
        providerId ??= scope.ProviderId;
        if (providerId.HasValue)
        {
            var facility = await Facilities(scope).AsNoTracking().SingleOrDefaultAsync(p => p.Id == providerId);
            if (facility == null) return NotFound();
            ViewBag.Facility = facility;
            ViewBag.HmoName = await db.Hmos.Where(h => h.Id == facility.HmoId).Select(h => h.Name).SingleOrDefaultAsync();
        }
        await LoadFacilitiesAsync(scope, providerId);
        ViewBag.FixedFacility = scope.ProviderId.HasValue;
        return View(scope with { ProviderId = providerId });
    }

    [HttpGet]
    public async Task<IActionResult> Details(int id)
    {
        var scope = await ScopeAsync();
        if (scope == null) return Forbid();
        var report = await Reports(scope).AsNoTracking().Include(r => r.Provider).SingleOrDefaultAsync(r => r.Id == id);
        if (report == null) return NotFound();
        ViewBag.HmoName = await db.Hmos.Where(h => h.Id == report.HmoId).Select(h => h.Name).SingleOrDefaultAsync();
        ViewBag.ProviderId = report.ProviderId;
        ViewBag.Month = report.VisitDate.ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture);
        return View(report);
    }

    [HttpGet]
    public async Task<IActionResult> Index(int? providerId, string? number, int page = 1, string? kpiMonth = null)
    {
        var scope = await ScopeAsync();
        if (scope == null) return Forbid();
        providerId ??= scope.ProviderId;
        if (providerId.HasValue && !await Facilities(scope).AnyAsync(p => p.Id == providerId)) return NotFound();
        var query = Reports(scope).AsNoTracking();
        var hmoIds = query.Select(r => r.HmoId);
        ViewData["ReportHmos"] = await db.Hmos.AsNoTracking().Where(h => hmoIds.Contains(h.Id))
            .ToDictionaryAsync(h => h.Id, h => h.Name);
        var period = CTSHIPDashboard.Services.FacilityIndicatorService.Period(kpiMonth);
        if (period.Month != "")
            query = query.Where(r => r.VisitDate >= period.Start && r.VisitDate < period.End);
        ViewBag.Month = period.Month;
        if (providerId.HasValue) query = query.Where(r => r.ProviderId == providerId);
        if (!string.IsNullOrWhiteSpace(number)) query = query.Where(r => r.EnrollmentNumber == number.Trim());
        await LoadFacilitiesAsync(scope, providerId);
        int total = await query.CountAsync();
        page = Math.Clamp(page, 1, Math.Max(1, (int)Math.Ceiling(total / 50d)));
        ViewBag.Page = page;
        ViewBag.Total = total;
        ViewBag.ProviderId = providerId;
        ViewBag.Number = number;
        return View(await query.Include(r => r.Provider).OrderByDescending(r => r.VisitDate)
            .ThenByDescending(r => r.Id).Skip((page - 1) * 50).Take(50).ToListAsync());
    }

    private async Task<ReportEncounter?> LoadAsync(int id, int providerId, IndicatorScope scope)
    {
        if (id != 0)
            return await Reports(scope).Include(r => r.Provider).Include(r => r.Services)
                .SingleOrDefaultAsync(r => r.Id == id);
        var facility = await Facilities(scope).SingleOrDefaultAsync(p => p.Id == providerId && p.IsActive);
        if (facility == null) return null;
        return new ReportEncounter
        {
            Provider = facility, ProviderId = facility.Id, HmoId = facility.HmoId,
            State = facility.State, LGA = facility.LGA, VisitDate = DateTime.Today,
            EncounterLevel = ProviderClaimAccessHelper.CanUseClaims(facility.Level) ? "Secondary" : "Primary"
        };
    }

    [HttpGet]
    [Authorize(Roles = ReportEncounterAccess.Managers)]
    public async Task<IActionResult> Edit(int id, int providerId)
    {
        var scope = await ScopeAsync();
        if (scope == null || !ReportEncounterAccess.CanManage(User)) return Forbid();
        var report = await LoadAsync(id, providerId, scope);
        return report == null ? NotFound() : View(report);
    }

    [HttpPost]
    [Authorize(Roles = ReportEncounterAccess.Managers)]
    public async Task<IActionResult> Save(int id, int providerId)
    {
        var scope = await ScopeAsync();
        if (scope == null || !ReportEncounterAccess.CanManage(User)) return Forbid();
        var r = await LoadAsync(id, providerId, scope);
        if (r == null || r.Provider!.HmoId != r.HmoId) return NotFound();
        await TryUpdateModelAsync(r, "", x => x.EnrollmentNumber, x => x.VisitDate, x => x.LGA,
            x => x.ChiefComplaint, x => x.Diagnosis, x => x.TreatmentGiven, x => x.ReasonForEncounter,
            x => x.ServiceSetting, x => x.ServicesProvided, x => x.PatientOutcome, x => x.Notes,
            x => x.Medicines, x => x.MedicineDosages, x => x.MedicineQuantities, x => x.ReferralHospital,
            x => x.ReferralReason, x => x.ReferralPriority, x => x.ReferralReference);
        if (r.VisitDate == default) ModelState.AddModelError("VisitDate", "Enter a visit date.");
        if (r.LGA != r.Provider.LGA && !NorthEastLocationData.IsValidLga(r.State, r.LGA))
            ModelState.AddModelError("LGA", "Choose an LGA in the facility state.");
        if (!ModelState.IsValid) return View("Edit", r);
        string number = r.EnrollmentNumber.Trim().ToUpperInvariant();
        var matches = await db.Enrollees.Where(e => e.HmoId == r.HmoId
            && (r.EncounterLevel == "Secondary" || e.ProviderId == r.ProviderId)
            && e.EnrollmentNumber.ToUpper() == number).Select(e => e.Id).Take(2).ToListAsync();
        if (matches.Count != 1)
        {
            ModelState.AddModelError("EnrollmentNumber", "Enter a unique enrolment number for this HMO and facility.");
            return View("Edit", r);
        }
        r.EnrolleeId = matches[0];
        if (await db.ReportEncounters.AnyAsync(x => x.Id != id && x.ProviderId == r.ProviderId
                && x.EnrolleeId == r.EnrolleeId && x.VisitDate == r.VisitDate
                && (x.ChiefComplaint ?? "") == (r.ChiefComplaint ?? "") && (x.Diagnosis ?? "") == (r.Diagnosis ?? "")
                && (x.TreatmentGiven ?? "") == (r.TreatmentGiven ?? ""))
            || await db.Encounters.AnyAsync(x => x.ProviderId == r.ProviderId && x.EnrolleeId == r.EnrolleeId
                && x.VisitDate == r.VisitDate && x.ChiefComplaint == (r.ChiefComplaint ?? "")
                && (x.Diagnosis ?? "") == (r.Diagnosis ?? "") && (x.TreatmentGiven ?? "") == (r.TreatmentGiven ?? "")))
        {
            ModelState.AddModelError("", "This visit already exists.");
            return View("Edit", r);
        }
        db.RemoveRange(r.Services);
        r.RefreshServices();
        if (id == 0) db.ReportEncounters.Add(r);
        await db.SaveChangesAsync();
        return RedirectToAction(nameof(Index), new { r.ProviderId });
    }

    [HttpPost]
    [Authorize(Roles = ReportEncounterAccess.Managers)]
    public async Task<IActionResult> Delete(int id)
    {
        var scope = await ScopeAsync();
        if (scope == null || !ReportEncounterAccess.CanManage(User)) return Forbid();
        var report = await Reports(scope).Include(r => r.Services).SingleOrDefaultAsync(r => r.Id == id);
        if (report == null) return NotFound();
        db.RemoveRange(report.Services);
        db.ReportEncounters.Remove(report);
        await db.SaveChangesAsync();
        return RedirectToAction(nameof(Index), new { report.ProviderId });
    }
}
