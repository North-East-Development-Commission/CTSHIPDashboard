using CTSHIPDashboard.Data;
using CTSHIPDashboard.Models;
using CTSHIPDashboard.Enums;
using CTSHIPDashboard.Models.Enums;
using CTSHIPDashboard.Models.ViewModels;
using CTSHIPDashboard.Services;
using CTSHIPDashboard.Helpers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using OfficeOpenXml;
using OfficeOpenXml.Style;
using QRCoder;
using System.Drawing;
using System.Globalization;

public class HmoController : Controller
{
    private const string HmoCrudRoles = "CTSHIPAdmin,Admin";
    private const string HmoViewRoles = "CTSHIPAdmin,Admin,IHSA,NEDCAdmin,NHIA,Monitoring";
    private static readonly string[] CapitationProofFileExtensions = { ".pdf", ".jpg", ".jpeg", ".png" };

    private readonly ApplicationDbContext _context;
    private readonly UserManager<ApplicationUser> _userManager;
    private readonly IWebHostEnvironment _hostEnvironment;
    private readonly IDeathRegisterService _deathRegisterService;
    private readonly CTSHIPDashboard.Services.IAuditService _auditService;

    public HmoController(ApplicationDbContext context, UserManager<ApplicationUser> userManager, IWebHostEnvironment hostEnvironment, IDeathRegisterService deathRegisterService, CTSHIPDashboard.Services.IAuditService auditService)
    {
        _context = context;
        _userManager = userManager;
        _hostEnvironment = hostEnvironment;
        _auditService = auditService;
        _deathRegisterService = deathRegisterService;
    }


    //death register service injection
    private async Task ApplyDeathStatusToEnrolleeListAsync(List<EnrolleeListViewModel> enrollees, CancellationToken cancellationToken = default)
    {
        Dictionary<int, EnrolleeDeathStatusViewModel> statusById = await _deathRegisterService.GetDeathStatusMapAsync(
            enrollees.Select(x => x.Id),
            cancellationToken);

        Dictionary<string, EnrolleeDeathStatusViewModel> statusByNumber = await _deathRegisterService.GetDeathStatusMapByEnrolleeNumberAsync(
            enrollees.Select(x => x.EnrollmentNumber),
            cancellationToken);

        foreach (EnrolleeListViewModel enrollee in enrollees)
        {
            if (statusById.TryGetValue(enrollee.Id, out EnrolleeDeathStatusViewModel? statusFromId))
            {
                enrollee.DeathStatus = statusFromId;
                continue;
            }

            if (!string.IsNullOrWhiteSpace(enrollee.EnrollmentNumber)
                && statusByNumber.TryGetValue(enrollee.EnrollmentNumber, out EnrolleeDeathStatusViewModel? statusFromNumber))
            {
                enrollee.DeathStatus = statusFromNumber;
                continue;
            }

            enrollee.DeathStatus = EnrolleeDeathStatusViewModel.Active();
        }
    }


    // LIST ALL HMOs
    [Authorize(Roles = HmoViewRoles)]
    public async Task<IActionResult> Index(string search = "")
    {
        var hmos = _context.Hmos.AsQueryable();

        if (!string.IsNullOrEmpty(search))
        {
            search = search.ToLower();
            hmos = hmos.Where(h => h.Name.ToLower().Contains(search) ||
                                   h.RegistrationNumber.Contains(search) ||
                                   h.Email.ToLower().Contains(search));
        }

        ViewBag.Search = search;
        return View(await hmos.OrderBy(h => h.Name).ToListAsync());
    }

    // CREATE HMO
    [Authorize(Roles = HmoCrudRoles)]
    public IActionResult Create()
    {
        var hmo = new Hmo();
        ViewBag.States = GetHmoStateSelectList(hmo.SelectedStates);
        return View(hmo);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Roles = HmoCrudRoles)]
    public async Task<IActionResult> Create(Hmo hmo, IFormFile? logo)
    {
        List<string> submittedStates = hmo.SelectedStates.ToList();
        hmo.State = NormalizeNorthEastStates(submittedStates);
        hmo.SelectedStates = ParseNorthEastStates(hmo.State);
        hmo.RegistrationNumber = GenerateHmoRegistrationNumber();
        hmo.DateRegistered = DateTime.UtcNow;
        hmo.Status = "Active";

        ModelState.Remove(nameof(Hmo.State));
        ModelState.Remove(nameof(Hmo.LogoPath));
        ModelState.Remove(nameof(Hmo.RegistrationNumber));
        ModelState.Remove(nameof(Hmo.DateRegistered));
        ModelState.Remove(nameof(Hmo.Status));

        if (hmo.SelectedStates.Count == 0)
        {
            ModelState.AddModelError(nameof(Hmo.SelectedStates), "Select at least one valid North-East state.");
        }
        else if (ContainsInvalidNorthEastState(submittedStates))
        {
            ModelState.AddModelError(nameof(Hmo.SelectedStates), "One or more selected states are not valid North-East states.");
        }

        if (ModelState.IsValid)
        {
            // Upload Logo
            if (logo != null && logo.Length > 0)
            {
                var uploadsFolder = Path.Combine(Directory.GetCurrentDirectory(), "wwwroot/uploads/hmos");
                Directory.CreateDirectory(uploadsFolder);
                var fileName = $"{Guid.NewGuid()}_{logo.FileName}";
                var filePath = Path.Combine(uploadsFolder, fileName);

                using (var stream = new FileStream(filePath, FileMode.Create))
                {
                    await logo.CopyToAsync(stream);
                }
                hmo.LogoPath = "/uploads/hmos/" + fileName;
            }

            _context.Hmos.Add(hmo);
            await _context.SaveChangesAsync();

            ApplicationUser? currentUser = await _userManager.GetUserAsync(User);
            await _auditService.LogAsync(
                "HMO.Created",
                AuditActor.Format(currentUser, User.Identity?.Name),
                hmo.RegistrationNumber,
                AuditActor.Details(
                    $"Name:{hmo.Name}",
                    $"States:{hmo.State}",
                    $"Status:{hmo.Status}"),
                HttpContext.RequestAborted);

            TempData["Success"] = $"HMO '{hmo.Name}' registered successfully!";
            return RedirectToAction(nameof(Index));
        }

        ViewBag.States = GetHmoStateSelectList(hmo.SelectedStates);
        return View(hmo);
    }

    // EDIT HMO
    [Authorize(Roles = HmoCrudRoles)]
    public async Task<IActionResult> Edit(int id)
    {
        var hmo = await _context.Hmos.FindAsync(id);
        if (hmo == null) return NotFound();

        hmo.SelectedStates = ParseNorthEastStates(hmo.State);
        ViewBag.States = GetHmoStateSelectList(hmo.SelectedStates);
        return View(hmo);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Roles = HmoCrudRoles)]
    public async Task<IActionResult> Edit(int id, Hmo hmo, IFormFile? logo)
    {
        if (id != hmo.Id) return NotFound();

        Hmo? existingHmo = await _context.Hmos.FindAsync(id);
        if (existingHmo == null) return NotFound();

        List<string> submittedStates = hmo.SelectedStates.ToList();
        hmo.State = NormalizeNorthEastStates(submittedStates);
        hmo.SelectedStates = ParseNorthEastStates(hmo.State);
        hmo.Status = NormalizeHmoStatus(hmo.Status);

        ModelState.Remove(nameof(Hmo.State));
        ModelState.Remove(nameof(Hmo.LogoPath));
        ModelState.Remove(nameof(Hmo.RegistrationNumber));
        ModelState.Remove(nameof(Hmo.DateRegistered));

        if (hmo.SelectedStates.Count == 0)
        {
            ModelState.AddModelError(nameof(Hmo.SelectedStates), "Select at least one valid North-East state.");
        }
        else if (ContainsInvalidNorthEastState(submittedStates))
        {
            ModelState.AddModelError(nameof(Hmo.SelectedStates), "One or more selected states are not valid North-East states.");
        }

        if (string.IsNullOrWhiteSpace(hmo.Status))
        {
            ModelState.AddModelError(nameof(hmo.Status), "Select a valid HMO status.");
        }

        if (ModelState.IsValid)
        {
            try
            {
                if (logo != null && logo.Length > 0)
                {
                    var uploadsFolder = Path.Combine(Directory.GetCurrentDirectory(), "wwwroot/uploads/hmos");
                    Directory.CreateDirectory(uploadsFolder);
                    var fileName = $"{Guid.NewGuid()}_{logo.FileName}";
                    var filePath = Path.Combine(uploadsFolder, fileName);

                    using (var stream = new FileStream(filePath, FileMode.Create))
                    {
                        await logo.CopyToAsync(stream);
                    }
                    existingHmo.LogoPath = "/uploads/hmos/" + fileName;
                }

                existingHmo.Name = hmo.Name.Trim();
                existingHmo.Email = hmo.Email.Trim();
                existingHmo.Phone = hmo.Phone.Trim();
                existingHmo.Address = hmo.Address.Trim();
                existingHmo.State = hmo.State;
                existingHmo.Status = hmo.Status;

                await _context.SaveChangesAsync();

                ApplicationUser? currentUser = await _userManager.GetUserAsync(User);
                await _auditService.LogAsync(
                    "HMO.Updated",
                    AuditActor.Format(currentUser, User.Identity?.Name),
                    existingHmo.RegistrationNumber,
                    AuditActor.Details(
                        $"Name:{existingHmo.Name}",
                        $"States:{existingHmo.State}",
                        $"Status:{existingHmo.Status}"),
                    HttpContext.RequestAborted);

                TempData["Success"] = $"HMO '{existingHmo.Name}' updated successfully!";
            }
            catch (DbUpdateException)
            {
                TempData["Error"] = "Error updating HMO.";
            }
            return RedirectToAction(nameof(Index));
        }

        ViewBag.States = GetHmoStateSelectList(hmo.SelectedStates);
        return View(hmo);
    }

    // DETAILS
    [Authorize(Roles = HmoViewRoles)]
    public async Task<IActionResult> Details(int id)
    {
        var hmo = await _context.Hmos
            .Include(h => h.Enrollees)
            .Include(h => h.Claims)
            .FirstOrDefaultAsync(h => h.Id == id);

        if (hmo == null) return NotFound();

        ViewBag.TotalEnrollees = hmo.Enrollees?.Count ?? 0;
        ViewBag.TotalClaims = hmo.Claims?.Count ?? 0;
        ViewBag.TotalClaimAmount = hmo.Claims?.Sum(c => c.Amount) ?? 0;

        return View(hmo);
    }

    // DELETE GET
    [Authorize(Roles = HmoCrudRoles)]
    public async Task<IActionResult> Delete(int id)
    {
        var hmo = await _context.Hmos
            .Include(h => h.Enrollees)
            .Include(h => h.Claims)
            .FirstOrDefaultAsync(h => h.Id == id);

        if (hmo == null) return NotFound();

        ViewBag.CanDelete = (hmo.Enrollees?.Any() != true) && (hmo.Claims?.Any() != true);
        ViewBag.TotalEnrollees = hmo.Enrollees?.Count ?? 0;
        ViewBag.TotalClaims = hmo.Claims?.Count ?? 0;
        return View(hmo);
    }

    // DELETE POST — SAFE DELETE
    [HttpPost, ActionName("Delete")]
    [ValidateAntiForgeryToken]
    [Authorize(Roles = HmoCrudRoles)]
    public async Task<IActionResult> DeleteConfirmed(int id)
    {
        var hmo = await _context.Hmos
            .Include(h => h.Enrollees)
            .Include(h => h.Claims)
            .FirstOrDefaultAsync(h => h.Id == id);

        if (hmo == null)
        {
            TempData["Error"] = "HMO not found.";
            return RedirectToAction(nameof(Index));
        }

        if (hmo.Enrollees?.Any() == true || hmo.Claims?.Any() == true)
        {
            TempData["Error"] = "Cannot delete HMO with enrolled members or claims. Transfer them first.";
            return RedirectToAction(nameof(Delete), new { id });
        }

        _context.Hmos.Remove(hmo);
        await _context.SaveChangesAsync();
        ApplicationUser? currentUser = await _userManager.GetUserAsync(User);
        await _auditService.LogAsync(
            "HMO.Deleted",
            AuditActor.Format(currentUser, User.Identity?.Name),
            hmo.RegistrationNumber,
            AuditActor.Details(
                $"Name:{hmo.Name}",
                $"States:{hmo.State}",
                $"Status:{hmo.Status}"),
            HttpContext.RequestAborted);
        TempData["Success"] = $"HMO {hmo.Name} deleted permanently.";
        return RedirectToAction(nameof(Index));
    }


    [Authorize(Roles = "CTSHIPAdmin,HMO,Monitoring")]
    public async Task<IActionResult> Analytics()
    {
        var hmos = await _context.Hmos
            .Include(h => h.Enrollees)
            .Include(h => h.Claims)
            .ToListAsync();

        var totalEnrollees = hmos.Sum(h => h.Enrollees?.Count ?? 0);

        ViewBag.TotalHmos = hmos.Count;
        ViewBag.TotalEnrollees = totalEnrollees;
        ViewBag.TotalClaims = hmos.Sum(h => h.Claims?.Count ?? 0);
        ViewBag.TotalClaimValue = hmos.Sum(h => h.Claims?.Sum(c => c.Amount) ?? 0);

        // TOP 10 BY ENROLLEES
        ViewBag.TopHmosEnrollees = hmos
            .OrderByDescending(h => h.Enrollees?.Count ?? 0)
            .Take(10)
            .Select((h, i) => new
            {
                Rank = i + 1,
                h.Name,
                h.RegistrationNumber,
                Count = h.Enrollees?.Count ?? 0,
                Percentage = totalEnrollees > 0 ? (double)(h.Enrollees?.Count ?? 0) / totalEnrollees * 100 : 0
            })
            .ToList();

        // TOP 10 BY CLAIMS VALUE
        ViewBag.TopHmosClaims = hmos
            .OrderByDescending(h => h.Claims?.Sum(c => c.Amount) ?? 0)
            .Take(10)
            .Select((h, i) => new
            {
                Rank = i + 1,
                h.Name,
                h.RegistrationNumber,
                ClaimCount = h.Claims?.Count ?? 0,
                TotalAmount = h.Claims?.Sum(c => c.Amount) ?? 0
            })
            .ToList();

        return View();
    }

    [Authorize(Roles ="HMO")]
    public async Task<IActionResult> Dashboard([FromServices] IMonitoringIndicatorService indicators, string? state, string? lga, CancellationToken cancellationToken)
    {
        var user = await _userManager.GetUserAsync(User);
        if (user?.HmoId == null) return Forbid();
        var hmo = await _context.Hmos.AsNoTracking().FirstOrDefaultAsync(h => h.Id == user.HmoId, cancellationToken);
        if (hmo == null) return Forbid();
        var model = await indicators.BuildDashboardAsync(state, lga, hmo.Id, cancellationToken);
        ViewBag.DashboardTitle = "HMO Dashboard";
        ViewBag.DashboardHeading = hmo.Name;
        ViewBag.LgaController = "Hmo";
        var dashboardProviders = _context.Providers.AsNoTracking().Where(p => p.HmoId == hmo.Id);
        if (!string.IsNullOrWhiteSpace(model.SelectedState))
            dashboardProviders = dashboardProviders.Where(p => p.State == model.SelectedState);
        if (!string.IsNullOrWhiteSpace(model.SelectedLga))
            dashboardProviders = dashboardProviders.Where(p => p.LGA == model.SelectedLga);
        ViewBag.DashboardProviders = await dashboardProviders.OrderBy(p => p.Name).ThenBy(p => p.Id)
            .Take(5).ToListAsync(cancellationToken);
        return View("~/Views/Monitoring/Index.cshtml", model);
    }

    [Authorize(Roles = "HMO")]
    [HttpGet]
    public async Task<IActionResult> Lgas(string? state)
    {
        var user = await _userManager.GetUserAsync(User);
        if (user?.HmoId == null) return Forbid();
        return Json(await _context.Enrollees.AsNoTracking()
            .Where(e => e.HmoId == user.HmoId && e.State == state)
            .Select(e => e.LGA).Distinct().OrderBy(lga => lga).ToListAsync());
    }

    [Authorize(Roles = "HMO")]
    public async Task<IActionResult> Capitation(int? hmoId = null, string? reportingMonth = null, decimal? capitationPerEnrollee = null)
    {
        ApplicationUser? currentUser = await _userManager.GetUserAsync(User);
        int? selectedHmoId = User.IsInRole("HMO") ? currentUser?.HmoId : hmoId;
        if (!selectedHmoId.HasValue)
        {
            selectedHmoId = await _context.Hmos
                .AsNoTracking()
                .OrderBy(x => x.Name)
                .Select(x => (int?)x.Id)
                .FirstOrDefaultAsync();
        }

        if (!selectedHmoId.HasValue)
        {
            TempData["Error"] = "No HMO records are available.";
            return RedirectToAction("Index", "Home");
        }

        int selectedHmo = selectedHmoId.Value;
        Hmo? hmo = await _context.Hmos.AsNoTracking().FirstOrDefaultAsync(x => x.Id == selectedHmo);
        if (hmo == null)
        {
            TempData["Error"] = "HMO not found.";
            return RedirectToAction("Index", "Home");
        }

        DateTime month = ParseCapitationReportingMonth(reportingMonth);
        DateTime nextMonth = month.AddMonths(1);
        decimal defaultCapitationPerEnrollee = capitationPerEnrollee.GetValueOrDefault();

        List<Provider> providers = await _context.Providers
            .AsNoTracking()
            .Where(provider => provider.HmoId == selectedHmo
                && provider.IsActive
                && provider.Level == "Primary")
            .OrderBy(provider => provider.Name)
            .ToListAsync();

        List<int> providerIds = providers.Select(provider => provider.Id).ToList();
        Dictionary<int, int> enrolleeCounts = new();
        Dictionary<int, CapitationEncounterVerificationMetrics> encounterMetricsByProvider = new();
        Dictionary<int, CapitationPayment> payments = new();

        if (providerIds.Count > 0)
        {
            enrolleeCounts = await _context.Enrollees
                .AsNoTracking()
                .Where(enrollee => enrollee.HmoId == selectedHmo
                    && enrollee.ProviderId.HasValue
                    && providerIds.Contains(enrollee.ProviderId.Value)
                    && enrollee.Status == "Active")
                .GroupBy(enrollee => enrollee.ProviderId)
                .Select(group => new { ProviderId = group.Key ?? 0, Count = group.Count() })
                .ToDictionaryAsync(x => x.ProviderId, x => x.Count);

            var encounterRows = await _context.Encounters
                .AsNoTracking()
                .Where(encounter => providerIds.Contains(encounter.ProviderId)
                    && encounter.Enrollee != null
                    && encounter.Enrollee.HmoId == selectedHmo
                    && encounter.VisitDate >= month
                    && encounter.VisitDate < nextMonth)
                .Select(encounter => new
                {
                    encounter.ProviderId,
                    encounter.EnrolleeId,
                    encounter.HmoVerificationStatus,
                    encounter.CapitationCharge,
                    ServiceAccessCount = encounter.Services.Count == 0 ? 1 : encounter.Services.Count,
                    HasOpenQuery = encounter.Queries.Any(query => query.Status != "Closed")
                })
                .ToListAsync();

            encounterMetricsByProvider = encounterRows
                .GroupBy(encounter => encounter.ProviderId)
                .ToDictionary(
                    group => group.Key,
                    group => new CapitationEncounterVerificationMetrics
                    {
                        SubmittedEncounterCount = group.Sum(encounter => encounter.ServiceAccessCount),
                        HmoCertifiedEncounterCount = group
                            .Where(encounter => encounter.HmoVerificationStatus == "Certified")
                            .Sum(encounter => encounter.ServiceAccessCount),
                        PendingVerificationEncounterCount = group
                            .Where(encounter => encounter.HmoVerificationStatus == "Submitted")
                            .Sum(encounter => encounter.ServiceAccessCount),
                        QueryRaisedEncounterCount = group
                            .Where(encounter => encounter.HmoVerificationStatus == "Query Raised" || encounter.HasOpenQuery)
                            .Sum(encounter => encounter.ServiceAccessCount),
                        HmoVerifiedUtilizedEnrolleeCount = group
                            .Where(encounter => encounter.HmoVerificationStatus == "Certified")
                            .Select(encounter => encounter.EnrolleeId)
                            .Distinct()
                            .Count(),
                        HmoCertifiedCapitationCharge = group
                            .Where(encounter => encounter.HmoVerificationStatus == "Certified")
                            .Sum(encounter => encounter.CapitationCharge)
                    });

            payments = await _context.CapitationPayments
                .AsNoTracking()
                .Where(payment => payment.HmoId == selectedHmo
                    && providerIds.Contains(payment.ProviderId)
                    && payment.ReportingMonth == month)
                .ToDictionaryAsync(payment => payment.ProviderId);
        }

        ViewBag.AvailableHmos = await _context.Hmos.AsNoTracking().OrderBy(x => x.Name).ToListAsync();
        ViewBag.SelectedHmoId = selectedHmo;
        ViewBag.CanUpdateCapitation = User.IsInRole("HMO");

        var model = new CapitationIndexViewModel
        {
            HmoName = hmo.Name,
            HmoCode = hmo.RegistrationNumber,
            ReportingMonth = month,
            DefaultCapitationPerEnrollee = defaultCapitationPerEnrollee,
            Providers = providers.Select(provider =>
            {
                enrolleeCounts.TryGetValue(provider.Id, out int enrolleeCount);
                encounterMetricsByProvider.TryGetValue(provider.Id, out CapitationEncounterVerificationMetrics? encounterMetrics);
                payments.TryGetValue(provider.Id, out CapitationPayment? payment);

                int hmoVerifiedUtilizedEnrolleeCount = encounterMetrics?.HmoVerifiedUtilizedEnrolleeCount ?? 0;
                int certifiedEncounterCount = encounterMetrics?.HmoCertifiedEncounterCount ?? 0;
                decimal utilizationRate = enrolleeCount == 0
                    ? 0m
                    : Math.Round((decimal)certifiedEncounterCount / enrolleeCount * 100m, 2);

                return new CapitationProviderRowViewModel
                {
                    ProviderId = provider.Id,
                    ProviderName = provider.Name,
                    ProviderCode = provider.Code,
                    ProviderLevel = provider.Level,
                    PaymentPeriod = payment?.PaymentPeriod ?? "Monthly",
                    EnrolleeCount = enrolleeCount,
                    CapitationPerEnrollee = payment?.CapitationPerEnrollee > 0
                        ? payment.CapitationPerEnrollee
                        : defaultCapitationPerEnrollee,
                    UtilizationRate = utilizationRate,
                    SubmittedEncounterCount = encounterMetrics?.SubmittedEncounterCount ?? 0,
                    HmoCertifiedEncounterCount = encounterMetrics?.HmoCertifiedEncounterCount ?? 0,
                    PendingVerificationEncounterCount = encounterMetrics?.PendingVerificationEncounterCount ?? 0,
                    QueryRaisedEncounterCount = encounterMetrics?.QueryRaisedEncounterCount ?? 0,
                    HmoVerifiedUtilizedEnrolleeCount = hmoVerifiedUtilizedEnrolleeCount,
                    HmoCertifiedCapitationCharge = encounterMetrics?.HmoCertifiedCapitationCharge ?? 0m,
                    DueDate = payment?.DueDate ?? month.AddMonths(1).AddDays(-1),
                    ActualPaymentMade = payment?.ActualPaymentMade > 0
                        ? payment.ActualPaymentMade
                        : string.Equals(payment?.PaymentStatus, "Paid", StringComparison.OrdinalIgnoreCase)
                            ? enrolleeCount * (payment.CapitationPerEnrollee > 0 ? payment.CapitationPerEnrollee : defaultCapitationPerEnrollee)
                            : 0m,
                    ProviderPaymentReceivedDate = payment?.ProviderPaymentReceivedDate,
                    PaymentStatus = payment?.PaymentStatus ?? "Pending",
                    PaymentReference = payment?.PaymentReference,
                    ProofOfPaymentPath = payment?.ProofOfPaymentPath
                };
            }).ToList()
        };

        return View(model);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Roles = "HMO")]
    public async Task<IActionResult> UpdateCapitationPayment(
        CapitationPaymentUpdateViewModel model,
        IFormFile? proofOfPayment)
    {
        ApplicationUser? currentUser = await _userManager.GetUserAsync(User);
        if (currentUser?.HmoId == null)
        {
            TempData["Error"] = "Your account is not linked to any HMO.";
            return RedirectToAction("Index", "Home");
        }

        int hmoId = currentUser.HmoId.Value;
        DateTime month = ParseCapitationReportingMonth(model.ReportingMonth);

        if (!ModelState.IsValid)
        {
            TempData["Error"] = "Review the capitation payment details.";
            return RedirectToAction(nameof(Capitation), new
            {
                reportingMonth = month.ToString("yyyy-MM"),
                capitationPerEnrollee = model.CapitationPerEnrollee
            });
        }

        Provider? provider = await _context.Providers.FirstOrDefaultAsync(x =>
            x.Id == model.ProviderId
            && x.HmoId == hmoId
            && x.Level == "Primary");

        if (provider == null)
        {
            TempData["Error"] = "Select a valid PHC provider under your HMO.";
            return RedirectToAction(nameof(Capitation), new
            {
                reportingMonth = month.ToString("yyyy-MM"),
                capitationPerEnrollee = model.CapitationPerEnrollee
            });
        }

        string paymentStatus = NormalizeCapitationPaymentStatus(model.PaymentStatus);
        CapitationPayment? payment = await _context.CapitationPayments.FirstOrDefaultAsync(x =>
            x.HmoId == hmoId
            && x.ProviderId == model.ProviderId
            && x.ReportingMonth == month);

        if (paymentStatus == "Paid" && model.ActualPaymentMade <= 0)
        {
            TempData["Error"] = "Enter the actual payment amount made to the provider.";
            return RedirectToAction(nameof(Capitation), new
            {
                reportingMonth = month.ToString("yyyy-MM"),
                capitationPerEnrollee = model.CapitationPerEnrollee
            });
        }

        if (paymentStatus == "Paid" && !model.ProviderPaymentReceivedDate.HasValue)
        {
            TempData["Error"] = "Enter the date the provider received payment.";
            return RedirectToAction(nameof(Capitation), new
            {
                reportingMonth = month.ToString("yyyy-MM"),
                capitationPerEnrollee = model.CapitationPerEnrollee
            });
        }

        if ((paymentStatus == "Paid" || paymentStatus == "Partially Paid")
            && string.IsNullOrWhiteSpace(model.PaymentReference)
            && proofOfPayment is not { Length: > 0 }
            && string.IsNullOrWhiteSpace(payment?.ProofOfPaymentPath))
        {
            TempData["Error"] = "Enter a payment reference number or upload proof of payment.";
            return RedirectToAction(nameof(Capitation), new
            {
                reportingMonth = month.ToString("yyyy-MM"),
                capitationPerEnrollee = model.CapitationPerEnrollee
            });
        }

        string? proofPath = null;
        try
        {
            if (proofOfPayment is { Length: > 0 })
            {
                proofPath = await SaveCapitationProofAsync(proofOfPayment);
            }
        }
        catch (InvalidOperationException ex)
        {
            TempData["Error"] = ex.Message;
            return RedirectToAction(nameof(Capitation), new
            {
                reportingMonth = month.ToString("yyyy-MM"),
                capitationPerEnrollee = model.CapitationPerEnrollee
            });
        }

        (int enrolleeCount, decimal utilizationRate) = await GetCapitationProviderMetricsAsync(hmoId, model.ProviderId, month);

        if (payment == null)
        {
            payment = new CapitationPayment
            {
                HmoId = hmoId,
                ProviderId = model.ProviderId,
                ReportingMonth = month,
                CreatedAt = DateTime.UtcNow
            };
            _context.CapitationPayments.Add(payment);
        }
        else
        {
            payment.UpdatedAt = DateTime.UtcNow;
        }

        payment.EnrolleeCount = enrolleeCount;
        payment.UtilizationRate = utilizationRate;
        payment.PaymentPeriod = string.IsNullOrWhiteSpace(model.PaymentPeriod) ? "Monthly" : model.PaymentPeriod.Trim();
        payment.CapitationPerEnrollee = model.CapitationPerEnrollee;
        payment.DueDate = model.DueDate ?? month.AddMonths(1).AddDays(-1);
        payment.ActualPaymentMade = model.ActualPaymentMade;
        payment.ProviderPaymentReceivedDate = model.ProviderPaymentReceivedDate;
        payment.PaymentStatus = paymentStatus;
        payment.PaymentReference = string.IsNullOrWhiteSpace(model.PaymentReference)
            ? null
            : model.PaymentReference.Trim();

        if (!string.IsNullOrWhiteSpace(proofPath))
        {
            payment.ProofOfPaymentPath = proofPath;
        }

        await _context.SaveChangesAsync();
        await _auditService.LogAsync(
            "Capitation.Updated",
            AuditActor.Format(currentUser, User.Identity?.Name),
            provider.Code,
            AuditActor.Details(
                $"Provider:{provider.Name}",
                $"Month:{month:yyyy-MM}",
                $"Status:{payment.PaymentStatus}",
                $"CapitationPerEnrollee:NGN {payment.CapitationPerEnrollee:N2}",
                $"Enrollees:{payment.EnrolleeCount}",
                $"Utilization:{payment.UtilizationRate:N2}%",
                $"ActualPaid:NGN {payment.ActualPaymentMade:N2}",
                $"Outstanding:NGN {payment.OutstandingAmount:N2}",
                payment.PaymentTimelinessDays.HasValue ? $"TimelinessDays:{payment.PaymentTimelinessDays.Value}" : null,
                string.IsNullOrWhiteSpace(payment.PaymentReference) ? null : $"PaymentRef:{payment.PaymentReference}",
                string.IsNullOrWhiteSpace(proofPath) ? null : "Proof:Uploaded"),
            HttpContext.RequestAborted);
        TempData["Success"] = $"Capitation payment updated for {provider.Name}.";

        return RedirectToAction(nameof(Capitation), new
        {
            reportingMonth = month.ToString("yyyy-MM"),
            capitationPerEnrollee = model.CapitationPerEnrollee
        });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Roles = "HMO")]
    public async Task<IActionResult> BulkDisburseCapitation(CapitationBulkDisbursementViewModel model)
    {
        ApplicationUser? currentUser = await _userManager.GetUserAsync(User);
        if (currentUser?.HmoId == null)
        {
            TempData["Error"] = "Your account is not linked to any HMO.";
            return RedirectToAction("Index", "Home");
        }

        int hmoId = currentUser.HmoId.Value;
        DateTime month = ParseCapitationReportingMonth(model.ReportingMonth);
        List<int> providerIds = model.ProviderIds
            .Where(providerId => providerId > 0)
            .Distinct()
            .ToList();

        if (providerIds.Count == 0)
        {
            TempData["Error"] = "Select at least one primary provider for capitation disbursement.";
            return RedirectToAction(nameof(Capitation), new
            {
                reportingMonth = month.ToString("yyyy-MM"),
                capitationPerEnrollee = model.CapitationPerEnrollee
            });
        }

        if (!ModelState.IsValid || model.CapitationPerEnrollee <= 0)
        {
            TempData["Error"] = "Enter a valid capitation rate and provider selection.";
            return RedirectToAction(nameof(Capitation), new
            {
                reportingMonth = month.ToString("yyyy-MM"),
                capitationPerEnrollee = model.CapitationPerEnrollee
            });
        }

        List<Provider> providers = await _context.Providers
            .Where(provider => provider.HmoId == hmoId
                && provider.IsActive
                && provider.Level == "Primary"
                && providerIds.Contains(provider.Id))
            .OrderBy(provider => provider.Name)
            .ToListAsync();

        if (providers.Count == 0)
        {
            TempData["Error"] = "No valid primary providers were selected.";
            return RedirectToAction(nameof(Capitation), new
            {
                reportingMonth = month.ToString("yyyy-MM"),
                capitationPerEnrollee = model.CapitationPerEnrollee
            });
        }

        DateTime receivedDate = model.ProviderPaymentReceivedDate?.Date ?? DateTime.Today;
        DateTime dueDate = model.DueDate?.Date ?? month.AddMonths(1).AddDays(-1);
        string paymentPeriod = string.IsNullOrWhiteSpace(model.PaymentPeriod) ? "Monthly" : model.PaymentPeriod.Trim();
        string? paymentReference = string.IsNullOrWhiteSpace(model.PaymentReference)
            ? null
            : model.PaymentReference.Trim();
        decimal totalDisbursed = 0m;

        foreach (Provider provider in providers)
        {
            (int enrolleeCount, decimal utilizationRate) = await GetCapitationProviderMetricsAsync(hmoId, provider.Id, month);
            decimal actualPayment = enrolleeCount * model.CapitationPerEnrollee;
            totalDisbursed += actualPayment;

            CapitationPayment? payment = await _context.CapitationPayments.FirstOrDefaultAsync(x =>
                x.HmoId == hmoId
                && x.ProviderId == provider.Id
                && x.ReportingMonth == month);

            if (payment == null)
            {
                payment = new CapitationPayment
                {
                    HmoId = hmoId,
                    ProviderId = provider.Id,
                    ReportingMonth = month,
                    CreatedAt = DateTime.UtcNow
                };
                _context.CapitationPayments.Add(payment);
            }
            else
            {
                payment.UpdatedAt = DateTime.UtcNow;
            }

            payment.EnrolleeCount = enrolleeCount;
            payment.UtilizationRate = utilizationRate;
            payment.PaymentPeriod = paymentPeriod;
            payment.CapitationPerEnrollee = model.CapitationPerEnrollee;
            payment.DueDate = dueDate;
            payment.ActualPaymentMade = actualPayment;
            payment.ProviderPaymentReceivedDate = receivedDate;
            payment.PaymentStatus = actualPayment > 0 ? "Paid" : "Pending";
            payment.PaymentReference = paymentReference;
        }

        await _context.SaveChangesAsync();
        await _auditService.LogAsync(
            "Capitation.BulkDisbursed",
            AuditActor.Format(currentUser, User.Identity?.Name),
            $"{providers.Count} providers",
            AuditActor.Details(
                $"Month:{month:yyyy-MM}",
                $"Providers:{providers.Count}",
                $"Rate:NGN {model.CapitationPerEnrollee:N2}",
                $"TotalDisbursed:NGN {totalDisbursed:N2}",
                string.IsNullOrWhiteSpace(paymentReference) ? null : $"PaymentRef:{paymentReference}"),
            HttpContext.RequestAborted);

        TempData["Success"] = $"Capitation disbursed to {providers.Count} provider(s). Total: NGN {totalDisbursed:N2}.";
        return RedirectToAction(nameof(Capitation), new
        {
            reportingMonth = month.ToString("yyyy-MM"),
            capitationPerEnrollee = model.CapitationPerEnrollee
        });
    }

    // Helper: Nigerian States
    private List<SelectListItem> GetNigerianStates(string? selectedState = null)
    {
        return StateSelectListHelper.NorthEastStates(selectedState);
    }

    private List<SelectListItem> GetHmoStateSelectList(IEnumerable<string>? selectedStates = null)
    {
        var selected = new HashSet<string>(
            selectedStates ?? Enumerable.Empty<string>(),
            StringComparer.OrdinalIgnoreCase);

        return NorthEastLocationData.States
            .Select(state => new SelectListItem
            {
                Value = state,
                Text = state,
                Selected = selected.Contains(state)
            })
            .ToList();
    }

    private static string GenerateHmoRegistrationNumber()
    {
        return $"HMO-{DateTime.UtcNow:yyyyMMddHHmmssfff}";
    }

    private static string NormalizeNorthEastStates(IEnumerable<string>? states)
    {
        if (states == null)
        {
            return string.Empty;
        }

        List<string> normalizedStates = states
            .Select(NormalizeNorthEastState)
            .Where(state => !string.IsNullOrWhiteSpace(state))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        return string.Join(", ", normalizedStates);
    }

    private static List<string> ParseNorthEastStates(string? states)
    {
        if (string.IsNullOrWhiteSpace(states))
        {
            return new List<string>();
        }

        return states
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(NormalizeNorthEastState)
            .Where(state => !string.IsNullOrWhiteSpace(state))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static bool ContainsInvalidNorthEastState(IEnumerable<string>? states)
    {
        return states?
            .Where(state => !string.IsNullOrWhiteSpace(state))
            .Any(state => !NorthEastLocationData.IsValidState(state)) == true;
    }

    private static string NormalizeNorthEastState(string? state)
    {
        return NorthEastLocationData.States
            .FirstOrDefault(candidate => string.Equals(candidate, state?.Trim(), StringComparison.OrdinalIgnoreCase))
            ?? string.Empty;
    }

    private static string NormalizeHmoStatus(string? status)
    {
        string normalizedStatus = status?.Trim() ?? string.Empty;

        if (string.Equals(normalizedStatus, "true", StringComparison.OrdinalIgnoreCase)
            || string.Equals(normalizedStatus, "true,false", StringComparison.OrdinalIgnoreCase)
            || string.Equals(normalizedStatus, "on", StringComparison.OrdinalIgnoreCase))
        {
            return "Active";
        }

        if (string.Equals(normalizedStatus, "false", StringComparison.OrdinalIgnoreCase)
            || string.Equals(normalizedStatus, "false,false", StringComparison.OrdinalIgnoreCase))
        {
            return "Suspended";
        }

        string[] allowedStatuses = { "Active", "Inactive", "Suspended", "Revoked" };
        return allowedStatuses.FirstOrDefault(candidate =>
            string.Equals(candidate, normalizedStatus, StringComparison.OrdinalIgnoreCase)) ?? string.Empty;
    }

    private static DateTime ParseCapitationReportingMonth(string? reportingMonth)
    {
        if (DateTime.TryParseExact(
                reportingMonth,
                "yyyy-MM",
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out DateTime parsedMonth))
        {
            return new DateTime(parsedMonth.Year, parsedMonth.Month, 1);
        }

        if (DateTime.TryParse(reportingMonth, out parsedMonth))
        {
            return new DateTime(parsedMonth.Year, parsedMonth.Month, 1);
        }

        DateTime today = DateTime.Today;
        return new DateTime(today.Year, today.Month, 1);
    }

    private static string NormalizeCapitationPaymentStatus(string? status)
    {
        string normalizedStatus = status?.Trim() ?? string.Empty;
        string[] allowedStatuses = { "Pending", "Partially Paid", "Paid" };

        return allowedStatuses.FirstOrDefault(candidate =>
            string.Equals(candidate, normalizedStatus, StringComparison.OrdinalIgnoreCase)) ?? "Pending";
    }

    private async Task<(int EnrolleeCount, decimal UtilizationRate)> GetCapitationProviderMetricsAsync(
        int hmoId,
        int providerId,
        DateTime reportingMonth)
    {
        DateTime nextMonth = reportingMonth.AddMonths(1);

        int enrolleeCount = await _context.Enrollees.CountAsync(enrollee =>
            enrollee.HmoId == hmoId
            && enrollee.ProviderId == providerId
            && enrollee.Status == "Active");

        var certifiedEncounterRows = await _context.Encounters
            .Where(encounter => encounter.ProviderId == providerId
                && encounter.Enrollee != null
                && encounter.Enrollee.HmoId == hmoId
                && encounter.VisitDate >= reportingMonth
                && encounter.VisitDate < nextMonth
                && encounter.HmoVerificationStatus == "Certified")
            .Select(encounter => new
            {
                ServiceAccessCount = encounter.Services.Count == 0 ? 1 : encounter.Services.Count
            })
            .ToListAsync();

        int utilizedEnrolleeCount = certifiedEncounterRows.Sum(encounter => encounter.ServiceAccessCount);

        decimal utilizationRate = enrolleeCount == 0
            ? 0m
            : Math.Round((decimal)utilizedEnrolleeCount / enrolleeCount * 100m, 2);

        return (enrolleeCount, utilizationRate);
    }

    private async Task<string> SaveCapitationProofAsync(IFormFile proofOfPayment)
    {
        string extension = Path.GetExtension(proofOfPayment.FileName).ToLowerInvariant();
        if (!CapitationProofFileExtensions.Contains(extension))
        {
            throw new InvalidOperationException("Upload proof as a PDF, JPG, JPEG, or PNG file.");
        }

        string webRootPath = _hostEnvironment.WebRootPath
            ?? Path.Combine(Directory.GetCurrentDirectory(), "wwwroot");
        string uploadFolder = Path.Combine(webRootPath, "uploads", "capitation");
        Directory.CreateDirectory(uploadFolder);

        string originalName = Path.GetFileNameWithoutExtension(proofOfPayment.FileName);
        string safeName = SanitizeCapitationProofFileName(originalName);
        string fileName = $"{DateTime.UtcNow:yyyyMMddHHmmssfff}_{Guid.NewGuid():N}_{safeName}{extension}";
        string filePath = Path.Combine(uploadFolder, fileName);

        await using FileStream stream = new(filePath, FileMode.Create);
        await proofOfPayment.CopyToAsync(stream);

        return $"/uploads/capitation/{fileName}";
    }

    private static string SanitizeCapitationProofFileName(string fileName)
    {
        char[] invalidFileNameChars = Path.GetInvalidFileNameChars();
        string safeName = new(fileName.Where(character => !invalidFileNameChars.Contains(character)).ToArray());
        safeName = safeName.Trim();

        if (string.IsNullOrWhiteSpace(safeName))
        {
            return "proof";
        }

        return safeName.Length > 80 ? safeName[..80] : safeName;
    }


    private sealed class CapitationEncounterVerificationMetrics
    {
        public int SubmittedEncounterCount { get; set; }
        public int HmoCertifiedEncounterCount { get; set; }
        public int PendingVerificationEncounterCount { get; set; }
        public int QueryRaisedEncounterCount { get; set; }
        public int HmoVerifiedUtilizedEnrolleeCount { get; set; }
        public decimal HmoCertifiedCapitationCharge { get; set; }
    }

    private bool IsProviderManagementAdmin()
    {
        return User.IsInRole("Admin") || User.IsInRole("CTSHIPAdmin");
    }

    private bool IsHmoOnlyProviderManager()
    {
        return User.IsInRole("HMO") && !IsProviderManagementAdmin();
    }

    private async Task<int?> GetCurrentHmoIdAsync()
    {
        ApplicationUser? currentUser = await _userManager.GetUserAsync(User);
        return currentUser?.HmoId;
    }

    private async Task<bool> CanManageProviderAsync(Provider provider)
    {
        if (IsProviderManagementAdmin())
        {
            return true;
        }

        if (!User.IsInRole("HMO"))
        {
            return false;
        }

        int? hmoId = await GetCurrentHmoIdAsync();
        return hmoId.HasValue && provider.HmoId == hmoId.Value;
    }

    [Authorize(Roles = "CTSHIPAdmin,Admin,HMO")]
    public IActionResult AddProvider()
    {
        return RedirectToAction("Create", "Providers");
    }

    [Authorize(Roles = "CTSHIPAdmin,Admin,HMO")]
    public async Task<IActionResult> ProDetails(int id)
    {
        var provider = await _context.Providers
            .Include(p => p.Encounters)
            .Include(p => p.Claims)
            .FirstOrDefaultAsync(p => p.Id == id);

        if (provider == null)
        {
            TempData["Error"] = "Provider not found.";
            return RedirectToAction(nameof(Index));
        }

        if (!await CanManageProviderAsync(provider))
        {
            return Forbid();
        }

        // Stats for the view
        ViewBag.TotalEncounters = provider.Encounters?.Count ?? 0;
        ViewBag.TotalClaims = provider.Claims?.Count ?? 0;

        return View(provider);
    }

    [Authorize(Roles = "CTSHIPAdmin,Admin,HMO")]
    public IActionResult EditPro(int? id)
    {
        if (id == null)
        {
            return NotFound();
        }

        return RedirectToAction("Edit", "Providers", new { id = id.Value });
    }

    // EDIT POST
    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Roles = "CTSHIPAdmin,Admin,HMO")]
    public IActionResult EditPro(int id, Provider provider)
    {
        if (id != provider.Id)
        {
            return NotFound();
        }

        TempData["Error"] = "Please review and save this provider from the updated provider form.";
        return RedirectToAction("Edit", "Providers", new { id });
    }

    [Authorize(Roles = "CTSHIPAdmin,Admin,HMO")]
    public IActionResult ProDelete(int? id)
    {
        if (id == null) return NotFound();
        return RedirectToAction("Delete", "Providers", new { id = id.Value });
    }

    [HttpPost, ActionName("ProDelete")]
    [ValidateAntiForgeryToken]
    [Authorize(Roles = "CTSHIPAdmin,Admin,HMO")]
    public async Task<IActionResult> ProDeleteConfirmed(int id)
    {
        var provider = await _context.Providers.FindAsync(id);
        if (provider == null)
        {
            TempData["Error"] = "Provider not found.";
            return RedirectToAction(nameof(MyProviders));
        }

        if (!await CanManageProviderAsync(provider))
        {
            return Forbid();
        }

        try
        {
            _context.Providers.Remove(provider);
            await _context.SaveChangesAsync();
            TempData["Success"] = $"Provider {provider.Name} deleted successfully.";
        }
        catch (DbUpdateException)
        {
            TempData["Error"] = "This provider has linked records. Deactivate it instead of deleting it.";
            return RedirectToAction("Details", "Providers", new { id });
        }

        if (IsHmoOnlyProviderManager())
        {
            return RedirectToAction(nameof(MyProviders));
        }

        return RedirectToAction("Index", "Providers");
    }

    [Authorize(Roles = "HMO")]
    public async Task<IActionResult> MyProviders(string search = "", int page = 1, int pageSize = 20)
    {
        var currentUser = await _userManager.GetUserAsync(User);
        if (currentUser == null || !currentUser.HmoId.HasValue)
        {
            TempData["Error"] = "Your account is not linked to any HMO.";
            return RedirectToAction("Index", "Home");
        }

        var hmoId = currentUser.HmoId.Value;

        var hmo = await _context.Hmos
            .Include(h => h.Providers)
            .FirstOrDefaultAsync(h => h.Id == hmoId);

        if (hmo == null)
        {
            TempData["Error"] = "HMO not found.";
            return RedirectToAction("Index", "Home");
        }

        var query = _context.Providers
            .Where(p => p.HmoId == hmoId);

        // SEARCH
        if (!string.IsNullOrWhiteSpace(search))
        {
            var s = $"%{search.Trim()}%";
            query = query.Where(p =>
                EF.Functions.Like(p.Name, s) ||
                EF.Functions.Like(p.Code, s) ||
                EF.Functions.Like(p.State, s));
        }

        var totalItems = await query.CountAsync();

        var providers = await query
            .OrderBy(p => p.DateRegistered)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync();

        ViewBag.HmoName = hmo.Name;
        ViewBag.HmoCode = hmo.RegistrationNumber;
        ViewBag.TotalProviders = totalItems;
        ViewBag.Search = search;
        ViewBag.CurrentPage = page;
        ViewBag.TotalPages = (int)Math.Ceiling(totalItems / (double)pageSize);

        return View(providers);
    }

    [Authorize(Roles = "CTSHIPAdmin,Admin,HMO,IHSA,NEDCAdmin,NHIA,Monitoring")]
    public async Task<IActionResult> EncountersPerProvider(
    int id,
    string search = "",
    string status = "All",
    int page = 1,
    int pageSize = 20)
    {
        var provider = await _context.Providers
            .Include(p => p.Encounters)
                .ThenInclude(e => e.Enrollee)
            .FirstOrDefaultAsync(p => p.Id == id);

        if (provider == null)
        {
            TempData["Error"] = "Provider not found.";
            return RedirectToAction("Index");
        }

        if (User.IsInRole("HMO"))
        {
            ApplicationUser? currentUser = await _userManager.GetUserAsync(User);
            if (currentUser?.HmoId != provider.HmoId)
            {
                return Forbid();
            }
        }

        var query = _context.Encounters
            .Include(e => e.Enrollee)
                .ThenInclude(e => e.Hmo)
            .Include(e => e.Doctor)
            .Where(e => e.ProviderId == id);

        // SEARCH
        if (!string.IsNullOrWhiteSpace(search))
        {
            var s = $"%{search.Trim()}%";
            query = query.Where(e =>
                EF.Functions.Like(e.Enrollee.FullName, s) ||
                EF.Functions.Like(e.Enrollee.EnrollmentNumber, s) ||
                EF.Functions.Like(e.Diagnosis, s) ||
                EF.Functions.Like(e.ChiefComplaint, s));
        }

        // FILTER BY STATUS (if you have encounter status)
        if (status != "All")
        {
            query = query.Where(e => e.Status == status);
        }

        var totalItems = await query.CountAsync();

        var encounters = await query
            .OrderByDescending(e => e.VisitDate)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync();

        ViewBag.ProviderName = provider.Name;
        ViewBag.ProviderCode = provider.Code;
        ViewBag.ProviderId = id;
        ViewBag.TotalEncounters = totalItems;
        ViewBag.Search = search;
        ViewBag.Status = status;
        ViewBag.CurrentPage = page;
        ViewBag.TotalPages = (int)Math.Ceiling(totalItems / (double)pageSize);

        return View(encounters);
    }

    [Authorize(Roles = "CTSHIPAdmin,Admin,HMO,Reviewer,IHSA,NEDCAdmin,NHIA,Monitoring")]
    public async Task<IActionResult> PrimaryProviderEncountersReport(
        string search = "",
        string status = "All",
        DateTime? fromDate = null,
        DateTime? toDate = null,
        CancellationToken cancellationToken = default)
    {
        IQueryable<Encounter> baseQuery = _context.Encounters
            .AsNoTracking()
            .Include(e => e.Enrollee!)
                .ThenInclude(en => en.Hmo!)
            .Include(e => e.Provider!)
            .Include(e => e.Services)
            .Include(e => e.Queries)
            .Where(e => e.Provider != null && e.Provider.Level == "Primary");

        ApplicationUser? currentUser = await _userManager.GetUserAsync(User);
        if (User.IsInRole("HMO"))
        {
            if (currentUser?.HmoId.HasValue != true) return Forbid();
            int hmoId = currentUser.HmoId.Value;
            baseQuery = baseQuery.Where(e => e.Provider != null && e.Provider.HmoId == hmoId);
        }

        IQueryable<Encounter> query = baseQuery;
        if (!string.IsNullOrWhiteSpace(search))
        {
            string term = $"%{search.Trim()}%";
            query = query.Where(e =>
                EF.Functions.Like(e.EncounterNumber, term) ||
                EF.Functions.Like(e.Enrollee!.FullName, term) ||
                EF.Functions.Like(e.Enrollee!.EnrollmentNumber, term) ||
                EF.Functions.Like(e.Provider!.Name, term) ||
                EF.Functions.Like(e.ReasonForEncounter, term) ||
                EF.Functions.Like(e.Diagnosis, term));
        }

        if (!string.Equals(status, "All", StringComparison.OrdinalIgnoreCase))
        {
            query = query.Where(e => e.HmoVerificationStatus == status || e.Status == status);
        }

        if (fromDate.HasValue)
        {
            query = query.Where(e => e.VisitDate >= fromDate.Value.Date);
        }

        if (toDate.HasValue)
        {
            DateTime exclusiveTo = toDate.Value.Date.AddDays(1);
            query = query.Where(e => e.VisitDate < exclusiveTo);
        }

        List<Encounter> encounters = await query
            .OrderByDescending(e => e.VisitDate)
            .Take(500)
            .ToListAsync(cancellationToken);

        var model = new PrimaryProviderEncountersReportViewModel
        {
            Search = search,
            Status = status,
            FromDate = fromDate,
            ToDate = toDate,
            TotalEncounters = encounters.Count,
            QueryEncounters = encounters.Count(e => e.HmoVerificationStatus == "Query Raised" || e.Queries.Any(q => q.Status != "Closed")),
            HmoCertifiedEncounters = encounters.Count(e => e.HmoVerificationStatus == "Certified"),
            IhsaVerifiedEncounters = encounters.Count(e => e.IhsaVerificationStatus == "Verified"),
            UniqueEnrollees = encounters.Select(e => e.EnrolleeId).Distinct().Count(),
            TotalCapitationCharge = encounters.Sum(e => e.CapitationCharge),
            Encounters = encounters.Select(e => new PrimaryProviderEncounterRowViewModel
            {
                Id = e.Id,
                EncounterNumber = e.EncounterNumber,
                EnrolleeName = e.Enrollee?.FullName ?? "N/A",
                EnrollmentNumber = e.Enrollee?.EnrollmentNumber ?? "N/A",
                ProviderName = e.Provider?.Name ?? "N/A",
                HmoName = e.Enrollee?.Hmo?.Name ?? "N/A",
                State = e.Provider?.State ?? e.Enrollee?.State ?? "N/A",
                VisitDate = e.VisitDate,
                ReasonForEncounter = e.ReasonForEncounter,
                Outcome = e.Status,
                CapitationCharge = e.CapitationCharge,
                HmoVerificationStatus = e.HmoVerificationStatus,
                IhsaVerificationStatus = e.IhsaVerificationStatus,
                OpenQueries = e.Queries.Count(q => q.Status != "Closed")
            }).ToList(),
            ProviderSummaries = encounters
                .GroupBy(e => new { Provider = e.Provider?.Name ?? "N/A", State = e.Provider?.State ?? "N/A" })
                .Select(g => new PrimaryProviderEncounterProviderSummaryViewModel
                {
                    ProviderName = g.Key.Provider,
                    State = g.Key.State,
                    Encounters = g.Count(),
                    UniqueEnrollees = g.Select(e => e.EnrolleeId).Distinct().Count(),
                    CapitationCharge = g.Sum(e => e.CapitationCharge),
                    QueryEncounters = g.Count(e => e.HmoVerificationStatus == "Query Raised" || e.Queries.Any(q => q.Status != "Closed"))
                })
                .OrderByDescending(x => x.Encounters)
                .ToList(),
            ServiceSummaries = encounters
                .SelectMany(e => e.Services.Select(s => s.ServiceName))
                .GroupBy(service => service)
                .Select(g => new PrimaryProviderEncounterServiceSummaryViewModel
                {
                    ServiceName = g.Key,
                    Encounters = g.Count()
                })
                .OrderByDescending(x => x.Encounters)
                .Take(20)
                .ToList()
        };

        return View(model);
    }

    // DETAILS
    [Authorize(Roles = "CTSHIPAdmin,Admin,HMO,IHSA,NEDCAdmin,NHIA,Monitoring")]
    public async Task<IActionResult> EncDetails(int id)
    {
        var encounter = await _context.Encounters
            .Include(e => e.Enrollee).ThenInclude(e => e!.Hmo)
            .Include(e => e.Provider)
            .Include(e => e.Doctor)
            .Include(e => e.Services)
            .Include(e => e.Prescriptions).ThenInclude(p => p.DrugInventoryItem)
            .Include(e => e.Queries)
            .Include(e => e.AuditTrails)
            .Include(e => e.Claim)
            .FirstOrDefaultAsync(e => e.Id == id);
        if (encounter == null) return NotFound();

        ApplicationUser? currentUser = await _userManager.GetUserAsync(User);
        if (User.IsInRole("HMO"))
        {
            if (currentUser?.HmoId != encounter.Provider?.HmoId)
            {
                return Forbid();
            }
        }

        encounter.AttendedBy = currentUser?.Email ?? "Unknown User";
        return View(encounter);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Roles = "HMO,Reviewer")]
    public async Task<IActionResult> RaiseEncounterQuery(int id, string queryRaised, string responsiblePerson, CancellationToken cancellationToken = default)
    {
        Encounter? encounter = await _context.Encounters
            .Include(e => e.Provider)
            .FirstOrDefaultAsync(e => e.Id == id, cancellationToken);
        if (encounter == null) return NotFound();
        if (!await CanAccessHmoScopedEncounterAsync(encounter)) return Forbid();

        if (string.IsNullOrWhiteSpace(queryRaised) || string.IsNullOrWhiteSpace(responsiblePerson))
        {
            TempData["Error"] = "Enter the query and responsible person before returning the encounter.";
            return RedirectToAction(nameof(EncDetails), new { id });
        }

        ApplicationUser? user = await _userManager.GetUserAsync(User);
        string actorName = user?.FullName ?? user?.Email ?? "HMO Reviewer";
        string queryNumber = $"EQ-{DateTime.UtcNow:yyyyMMddHHmmss}-{encounter.Id}";

        _context.EncounterQueries.Add(new EncounterQuery
        {
            EncounterId = encounter.Id,
            QueryNumber = queryNumber,
            QueryRaised = queryRaised.Trim(),
            ResponsiblePerson = responsiblePerson.Trim(),
            RaisedAt = DateTime.UtcNow,
            RaisedByName = actorName,
            Status = "Open"
        });

        encounter.HmoVerificationStatus = "Query Raised";
        encounter.ReturnedForClarificationAt = DateTime.UtcNow;
        encounter.ReturnedForClarificationBy = actorName;
        encounter.ClarificationNote = queryRaised.Trim();

        _context.EncounterAuditTrails.Add(new EncounterAuditTrail
        {
            EncounterId = encounter.Id,
            Action = "HMO.QueryRaised",
            PerformedByName = actorName,
            PerformedAt = DateTime.UtcNow,
            Summary = $"Query {queryNumber} returned electronically to facility. Responsible: {responsiblePerson.Trim()}"
        });

        await _context.SaveChangesAsync(cancellationToken);
        TempData["Success"] = "Encounter query returned electronically to the primary provider.";
        return RedirectToAction(nameof(EncDetails), new { id });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Roles = "HMO,Reviewer")]
    public async Task<IActionResult> CloseEncounterQuery(int queryId, string resolution, string? closureNote = null, CancellationToken cancellationToken = default)
    {
        EncounterQuery? query = await _context.EncounterQueries
            .Include(x => x.Encounter)
                .ThenInclude(e => e!.Provider)
            .FirstOrDefaultAsync(x => x.Id == queryId, cancellationToken);
        if (query?.Encounter == null) return NotFound();
        if (!await CanAccessHmoScopedEncounterAsync(query.Encounter)) return Forbid();

        ApplicationUser? user = await _userManager.GetUserAsync(User);
        string actorName = user?.FullName ?? user?.Email ?? "HMO Reviewer";
        query.Resolution = resolution?.Trim();
        query.ClosureNote = closureNote?.Trim();
        query.ResolvedAt = DateTime.UtcNow;
        query.ResolvedByName = actorName;
        query.ClosedAt = DateTime.UtcNow;
        query.ClosedByName = actorName;
        query.Status = "Closed";

        if (!await _context.EncounterQueries.AnyAsync(x => x.EncounterId == query.EncounterId && x.Id != query.Id && x.Status != "Closed", cancellationToken))
        {
            query.Encounter.HmoVerificationStatus = "Submitted";
        }

        _context.EncounterAuditTrails.Add(new EncounterAuditTrail
        {
            EncounterId = query.EncounterId,
            Action = "HMO.QueryClosed",
            PerformedByName = actorName,
            PerformedAt = DateTime.UtcNow,
            Summary = $"Query {query.QueryNumber} closed. Resolution: {resolution}"
        });

        await _context.SaveChangesAsync(cancellationToken);
        TempData["Success"] = "Encounter query closed with resolution and timestamp.";
        return RedirectToAction(nameof(EncDetails), new { id = query.EncounterId });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Roles = "HMO,Reviewer")]
    public async Task<IActionResult> CertifyEncounter(int id, string? note = null, CancellationToken cancellationToken = default)
    {
        Encounter? encounter = await _context.Encounters
            .Include(e => e.Provider)
            .Include(e => e.Queries)
            .FirstOrDefaultAsync(e => e.Id == id, cancellationToken);
        if (encounter == null) return NotFound();
        if (!await CanAccessHmoScopedEncounterAsync(encounter)) return Forbid();
        if (encounter.Queries.Any(q => q.Status != "Closed"))
        {
            TempData["Error"] = "Close all encounter queries before HMO certification.";
            return RedirectToAction(nameof(EncDetails), new { id });
        }

        ApplicationUser? user = await _userManager.GetUserAsync(User);
        string actorName = user?.FullName ?? user?.Email ?? "HMO Reviewer";
        encounter.HmoVerificationStatus = "Certified";
        encounter.HmoVerifiedBy = actorName;
        encounter.HmoVerifiedAt = DateTime.UtcNow;
        encounter.HmoVerificationNote = note?.Trim();
        encounter.IhsaVerificationStatus = "Ready for IHSA";

        _context.EncounterAuditTrails.Add(new EncounterAuditTrail
        {
            EncounterId = encounter.Id,
            Action = "HMO.Certified",
            PerformedByName = actorName,
            PerformedAt = DateTime.UtcNow,
            Summary = "HMO electronically certified the encounter dataset without overwriting facility source data."
        });

        await _context.SaveChangesAsync(cancellationToken);
        TempData["Success"] = "Encounter certified and moved to IHSA technical oversight.";
        return RedirectToAction(nameof(EncDetails), new { id });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Roles = "IHSA,NEDCAdmin,NHIA,Monitoring,CTSHIPAdmin,Admin")]
    public async Task<IActionResult> VerifyEncounterByIhsa(int id, string verificationStatus, string? note = null, CancellationToken cancellationToken = default)
    {
        if (verificationStatus is not "Verified" and not "Flagged")
        {
            TempData["Error"] = "Select a valid IHSA verification decision.";
            return RedirectToAction(nameof(EncDetails), new { id });
        }

        Encounter? encounter = await _context.Encounters.FindAsync(new object?[] { id }, cancellationToken);
        if (encounter == null) return NotFound();
        if (encounter.HmoVerificationStatus != "Certified")
        {
            TempData["Error"] = "HMO certification is required before IHSA verification.";
            return RedirectToAction(nameof(EncDetails), new { id });
        }

        ApplicationUser? user = await _userManager.GetUserAsync(User);
        string actorName = user?.FullName ?? user?.Email ?? User.Identity?.Name ?? "IHSA";
        encounter.IhsaVerificationStatus = verificationStatus;
        encounter.IhsaVerifiedBy = actorName;
        encounter.IhsaVerifiedAt = DateTime.UtcNow;
        encounter.IhsaVerificationNote = note?.Trim();

        _context.EncounterAuditTrails.Add(new EncounterAuditTrail
        {
            EncounterId = encounter.Id,
            Action = verificationStatus == "Verified" ? "IHSA.Verified" : "IHSA.Flagged",
            PerformedByName = actorName,
            PerformedAt = DateTime.UtcNow,
            Summary = note?.Trim()
        });

        await _context.SaveChangesAsync(cancellationToken);
        TempData["Success"] = "IHSA encounter verification decision saved.";
        return RedirectToAction(nameof(EncDetails), new { id });
    }

    private async Task<bool> CanAccessHmoScopedEncounterAsync(Encounter encounter)
    {
        if (!User.IsInRole("HMO")) return true;
        ApplicationUser? currentUser = await _userManager.GetUserAsync(User);
        return currentUser?.HmoId.HasValue == true && encounter.Provider?.HmoId == currentUser.HmoId.Value;
    }

    [Authorize(Roles = "CTSHIPAdmin,HMO")]
    public async Task<IActionResult> AddEnrollee()
    {
        var enrollee = new Enrollee();
        await PopulateAddEnrolleeDropdownsAsync(enrollee);
        return View(enrollee);
    }

    // POST: Enrollee/Create
    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Roles = "CTSHIPAdmin,HMO")]
    public async Task<IActionResult> AddEnrollee(Enrollee enrollee)
    {
        enrollee.Address = enrollee.Address?.Trim() ?? string.Empty;
        enrollee.Gender = GenderClassification.Normalize(enrollee.Gender) ?? enrollee.Gender;
        // Remove EnrollmentNumber from validation (we generate it)
        ModelState.Remove(nameof(Enrollee.EnrollmentNumber));

        ApplicationUser? currentUser = await _userManager.GetUserAsync(User);
        if (User.IsInRole("HMO"))
        {
            if (currentUser?.HmoId == null)
            {
                ModelState.AddModelError(nameof(Enrollee.HmoId), "Your account is not linked to an HMO.");
            }
            else
            {
                enrollee.HmoId = currentUser.HmoId.Value;
            }
        }

        if (!NorthEastLocationData.IsValidState(enrollee.State))
        {
            ModelState.AddModelError(nameof(enrollee.State), "Select a valid North-East state.");
        }
        else if (!NorthEastLocationData.IsValidLga(enrollee.State, enrollee.LGA))
        {
            ModelState.AddModelError(nameof(enrollee.LGA), "Select an LGA belonging to the selected state.");
        }

        if (enrollee.DateOfBirth >= DateTime.Today)
        {
            ModelState.AddModelError(nameof(enrollee.DateOfBirth), "Date of birth must be earlier than today.");
        }

        await ValidateAddEnrolleeAssignmentAsync(enrollee);

        if (enrollee.NIN.HasValue)
        {
            bool alreadyExists = await _context.Enrollees
                .AnyAsync(e => e.NIN == enrollee.NIN);
            if (alreadyExists)
            {
                ModelState.AddModelError(nameof(Enrollee.NIN), "An enrollee with this NIN already exists.");
            }
        }

        if (ModelState.IsValid)
        {
            enrollee.EnrollmentNumber = await GenerateEnrollmentNumber(enrollee.State);

            if (enrollee.PhotoFile != null)
            {
                try
                {
                    enrollee.PhotoPath = await EnrolleePhotoStorage.SaveAsync(
                        enrollee.PhotoFile,
                        enrollee.EnrollmentNumber,
                        null,
                        _hostEnvironment,
                        HttpContext.RequestAborted);
                }
                catch (InvalidOperationException exception)
                {
                    ModelState.AddModelError(nameof(Enrollee.PhotoFile), exception.Message);
                    await PopulateAddEnrolleeDropdownsAsync(enrollee);
                    return View(enrollee);
                }
            }

            // 3. Set other fields
            enrollee.DateRegistered = DateTime.Now;
            enrollee.Status = "Active";
            enrollee.RegisteredBy = currentUser?.Email ?? User.Identity?.Name;

            // 4. Save to database
            _context.Enrollees.Add(enrollee);
            await _context.SaveChangesAsync();

            TempData["Success"] = $"Enrollee registered successfully! Enrollment ID: {enrollee.EnrollmentNumber}";
            return RedirectToAction(nameof(EnrolleeDashboard));
        }

        // If failed, repopulate dropdowns
        await PopulateAddEnrolleeDropdownsAsync(enrollee);
        return View(enrollee);
    }

    private async Task PopulateAddEnrolleeDropdownsAsync(Enrollee enrollee)
    {
        ApplicationUser? currentUser = await _userManager.GetUserAsync(User);
        int? restrictedHmoId = User.IsInRole("HMO") ? currentUser?.HmoId : null;

        if (restrictedHmoId.HasValue)
        {
            enrollee.HmoId = restrictedHmoId.Value;
        }

        ViewBag.CanChangeHmo = !restrictedHmoId.HasValue;

        IQueryable<Hmo> hmoQuery = _context.Hmos.AsNoTracking();
        if (restrictedHmoId.HasValue)
        {
            hmoQuery = hmoQuery.Where(h => h.Id == restrictedHmoId.Value);
        }

        ViewBag.Hmos = await hmoQuery
            .OrderBy(h => h.Name)
            .Select(h => new SelectListItem
            {
                Value = h.Id.ToString(),
                Text = h.Name,
                Selected = h.Id == enrollee.HmoId
            })
            .ToListAsync();

        int? providerHmoId = restrictedHmoId ?? enrollee.HmoId;
        IQueryable<Provider> providerQuery = _context.Providers.AsNoTracking()
            .Where(p => p.IsActive || p.Id == enrollee.ProviderId);

        if (providerHmoId.HasValue)
        {
            providerQuery = providerQuery.Where(p => p.HmoId == providerHmoId.Value);
        }

        ViewBag.Provider = await providerQuery
            .OrderBy(p => p.Name)
            .Select(p => new SelectListItem
            {
                Value = p.Id.ToString(),
                Text = p.Name,
                Selected = p.Id == enrollee.ProviderId
            })
            .ToListAsync();

        ViewBag.States = GetNigerianStates();
        ViewBag.LGAs = new List<SelectListItem>();
    }

    private async Task ValidateAddEnrolleeAssignmentAsync(Enrollee enrollee)
    {
        if (!enrollee.HmoId.HasValue)
        {
            ModelState.AddModelError(nameof(Enrollee.HmoId), "Select an HMO.");
        }
        else if (!await _context.Hmos.AnyAsync(h => h.Id == enrollee.HmoId.Value))
        {
            ModelState.AddModelError(nameof(Enrollee.HmoId), "Select a valid HMO.");
        }

        if (!enrollee.ProviderId.HasValue)
        {
            ModelState.AddModelError(nameof(Enrollee.ProviderId), "Select an assigned facility.");
        }
        else if (!await _context.Providers.AnyAsync(p =>
            p.Id == enrollee.ProviderId.Value
            && p.HmoId == enrollee.HmoId
            && p.IsActive))
        {
            ModelState.AddModelError(nameof(Enrollee.ProviderId), "Select a facility assigned to this HMO.");
        }
    }

    // EDIT
    [Authorize(Roles = "CTSHIPAdmin,HMO")]
    public async Task<IActionResult> EditEnrollee(int id)
    {
        var enrollee = await _context.Enrollees.AsNoTracking().FirstOrDefaultAsync(e => e.Id == id);
        if (enrollee == null) return NotFound();

        ApplicationUser? currentUser = await _userManager.GetUserAsync(User);
        if (User.IsInRole("HMO")
            && (!(currentUser?.HmoId.HasValue ?? false) || enrollee.HmoId != currentUser!.HmoId))
        {
            return Forbid();
        }

        await PopulateEnrolleeEditDropdownsAsync(
            enrollee,
            User.IsInRole("HMO") ? currentUser?.HmoId : null);
        return View(enrollee);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Roles = "CTSHIPAdmin,HMO")]
    public async Task<IActionResult> EditEnrollee(int id, Enrollee enrollee)
    {
        if (id != enrollee.Id) return NotFound();
        ModelState.Remove(nameof(Enrollee.EnrollmentNumber));

        Enrollee? existing = await _context.Enrollees.FirstOrDefaultAsync(e => e.Id == id);
        if (existing == null) return NotFound();

        ApplicationUser? currentUser = await _userManager.GetUserAsync(User);
        int? restrictedHmoId = User.IsInRole("HMO") ? currentUser?.HmoId : null;
        if (User.IsInRole("HMO")
            && (!restrictedHmoId.HasValue || existing.HmoId != restrictedHmoId))
        {
            return Forbid();
        }

        if (enrollee.NIN.HasValue
            && await _context.Enrollees.AnyAsync(e => e.NIN == enrollee.NIN && e.Id != id))
        {
            ModelState.AddModelError(nameof(Enrollee.NIN), "Another enrollee already uses this NIN.");
        }

        if (enrollee.DateOfBirth >= DateTime.Today)
        {
            ModelState.AddModelError(nameof(Enrollee.DateOfBirth), "Date of birth must be earlier than today.");
        }

        string[] allowedStatuses = ["Active", "Suspended", "Terminated"];
        if (!allowedStatuses.Contains(enrollee.Status, StringComparer.OrdinalIgnoreCase))
        {
            ModelState.AddModelError(nameof(Enrollee.Status), "Select a valid enrollee status.");
        }

        int? requestedHmoId = existing.HmoId;
        if (enrollee.ProviderId.HasValue
            && !await _context.Providers.AnyAsync(p =>
                p.Id == enrollee.ProviderId.Value
                && (!requestedHmoId.HasValue || p.HmoId == requestedHmoId.Value)))
        {
            ModelState.AddModelError(nameof(Enrollee.ProviderId), "Select a facility assigned to this HMO.");
        }

        if (ModelState.IsValid)
        {
            if (enrollee.PhotoFile != null)
            {
                try
                {
                    existing.PhotoPath = await EnrolleePhotoStorage.SaveAsync(
                        enrollee.PhotoFile,
                        existing.EnrollmentNumber,
                        existing.PhotoPath,
                        _hostEnvironment,
                        HttpContext.RequestAborted);
                }
                catch (InvalidOperationException exception)
                {
                    ModelState.AddModelError(nameof(Enrollee.PhotoFile), exception.Message);
                }
            }

            if (ModelState.IsValid)
            {
                ApplyEnrolleeEditableFields(existing, enrollee);
                existing.HmoId = requestedHmoId;
                existing.ProviderId = enrollee.ProviderId;
                existing.Status = enrollee.Status;

                await _context.SaveChangesAsync();

                TempData["Success"] = "Enrollee updated successfully!";
                if (User.IsInRole("HMO"))
                {
                    return RedirectToAction("EnrolleeDashboard", "Hmo");
                }

                return RedirectToAction("Index", "Enrollees");
            }
        }

        enrollee.EnrollmentNumber = existing.EnrollmentNumber;
        enrollee.DateRegistered = existing.DateRegistered;
        enrollee.PhotoPath = existing.PhotoPath;
        enrollee.HmoId = requestedHmoId;
        await PopulateEnrolleeEditDropdownsAsync(enrollee, restrictedHmoId);
        return View(enrollee);
    }

    private async Task PopulateEnrolleeEditDropdownsAsync(
        Enrollee enrollee,
        int? restrictedHmoId = null)
    {
        ViewBag.States = GetNigerianStates();
        ViewBag.CanChangeHmo = false;

        IQueryable<Hmo> hmoQuery = _context.Hmos.AsNoTracking();
        if (enrollee.HmoId.HasValue)
        {
            hmoQuery = hmoQuery.Where(h => h.Id == enrollee.HmoId.Value);
        }

        ViewBag.Hmos = await hmoQuery
            .OrderBy(h => h.Name)
            .Select(h => new SelectListItem
            {
                Value = h.Id.ToString(),
                Text = h.Name,
                Selected = h.Id == enrollee.HmoId
            })
            .ToListAsync();

        int? providerHmoId = restrictedHmoId ?? enrollee.HmoId;
        IQueryable<Provider> providerQuery = _context.Providers.AsNoTracking();
        if (providerHmoId.HasValue)
        {
            providerQuery = providerQuery.Where(p => p.HmoId == providerHmoId.Value);
        }

        ViewBag.Provider = await providerQuery
            .Where(p => p.IsActive || p.Id == enrollee.ProviderId)
            .OrderBy(p => p.Name)
            .Select(p => new SelectListItem
            {
                Value = p.Id.ToString(),
                Text = p.Name,
                Selected = p.Id == enrollee.ProviderId
            })
            .ToListAsync();
    }

    private static void ApplyEnrolleeEditableFields(Enrollee target, Enrollee source)
    {
        target.FullName = source.FullName.Trim();
        target.Gender = GenderClassification.Normalize(source.Gender) ?? source.Gender;
        target.DateOfBirth = source.DateOfBirth;
        target.Phone = string.IsNullOrWhiteSpace(source.Phone) ? null : source.Phone.Trim();
        target.NIN = source.NIN;
        target.State = source.State;
        target.LGA = source.LGA.Trim();
        target.Ward = source.Ward.Trim();
        target.Address = source.Address?.Trim() ?? string.Empty;
        target.IsPregnant = source.IsPregnant;
        target.HasDisability = source.HasDisability;
        target.IsIdp = source.IsIdp;
        target.OtherVulnerableCategory = source.OtherVulnerableCategory?.Trim();
    }

    [Authorize(Roles = "CTSHIPAdmin,HMO")]
    public async Task<IActionResult> EnrolleeDetails(int id, CancellationToken cancellationToken = default)
    {
        var enrollee = await _context.Enrollees
            .Include(e => e.Hmo)
            .Include(e => e.provider)
            .Include(e => e.MedicalHistories)
            .Include(e => e.Encounters).ThenInclude(e => e.Provider)
            .Include(e => e.Encounters).ThenInclude(e => e.Doctor)
            .Include(e => e.Encounters).ThenInclude(e => e.Claim)
            .Include(e => e.Encounters).ThenInclude(e => e.Services)
            .AsSplitQuery()
            .FirstOrDefaultAsync(e => e.Id == id, cancellationToken);
        if (enrollee == null) return NotFound();

        ApplicationUser? currentUser = await _userManager.GetUserAsync(User);
        if (User.IsInRole("HMO")
            && (currentUser == null || !currentUser.HmoId.HasValue || enrollee.HmoId != currentUser.HmoId.Value))
        {
            return Forbid();
        }

        ViewBag.TotalClaims = await _context.Claims.AsNoTracking().CountAsync(claim => claim.EnrolleeId == enrollee.Id, cancellationToken);
        ViewBag.PaidClaims = await _context.Claims.AsNoTracking().CountAsync(claim => claim.EnrolleeId == enrollee.Id && claim.Status == "Paid", cancellationToken);
        ViewBag.TotalEncounters = enrollee.Encounters.Count;
        ViewBag.LastEncounterDate = enrollee.Encounters.OrderByDescending(encounter => encounter.VisitDate).FirstOrDefault()?.VisitDate;

        return View(enrollee);
    }

    private async Task<string> GenerateEnrollmentNumber(string state)
    {
        var stateCode = state switch
        {
            "Adamawa" => "AD",
            "Borno" => "BN",
            "Bauchi" => "BC",
            "Taraba" => "TR",
            "Yobe" => "YB",
            "Gombe" => "GB",
            _ => "NG"
        };

        string number;
        do
        {
            var seq = new Random().Next(1, 999999);
            number = $"CTH-{DateTime.Now:yyyy}-{GetStateCode(state)}-{seq:D6}";
        }
        while (await _context.Enrollees.AnyAsync(e => e.EnrollmentNumber == number));

        return number;
    }



    // GET: Enrollee/Card/5
    public async Task<IActionResult> Card(int? id)
    {
        if (id == null) return NotFound();

        var enrollee = await _context.Enrollees
            .Include(e => e.Hmo)
            .FirstOrDefaultAsync(m => m.Id == id);

        if (enrollee == null) return NotFound();

        // Generate QR Code with enrollment number
        var qrGenerator = new QRCodeGenerator();
        var qrCodeData = qrGenerator.CreateQrCode(enrollee.EnrollmentNumber + enrollee.FullName, QRCodeGenerator.ECCLevel.Q);
        var qrCode = new BitmapByteQRCode(qrCodeData);
        var qrCodeBytes = qrCode.GetGraphic(20);
        ViewBag.QrCodeImage = $"data:image/png;base64,{Convert.ToBase64String(qrCodeBytes)}";

        return View(enrollee);
    }

    // Helper: State Code for Enrollment Number
    private string GetStateCode(string state)
    {
        return state?.ToUpper() switch
        {
            "ADAMAWA" => "AD",
            "BAUCHI" => "BC",
            "BORNO" => "BN",
            "GOMBE" => "GB",
            "TARABA" => "TR",
            "YOBE" => "YB",
            _ => "NG"
        };
    }

    // Optional: Get LGAs by State (you can expand this)
    private List<SelectListItem> GetLGAsByState(string? state)
    {
        // Return dummy or real LGAs based on state
        return new List<SelectListItem>
            {
                new SelectListItem { Value = "Ikeja", Text = "Ikeja" },
                new SelectListItem { Value = "Alimosho", Text = "Alimosho" },
                // Add more per state in real app
            };
    }

    // GET: Enrollee/BulkUpload
    [Authorize(Roles = "CTSHIPAdmin,HMO")]
    public IActionResult BulkUpload()
    {
        return RedirectToAction("BulkUpload", "Enrollees");
    }

    // POST: Enrollee/BulkUpload
    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Roles = "CTSHIPAdmin,HMO")]
    private async Task<IActionResult> LegacyBulkUpload(IFormFile excelFile, int hmoId, int providersId)
    {
        if (excelFile == null || excelFile.Length == 0)
        {
            TempData["Error"] = "Please select an Excel file.";
            return RedirectToAction(nameof(BulkUpload));
        }

        if (!Path.GetExtension(excelFile.FileName).Equals(".xlsx", StringComparison.OrdinalIgnoreCase))
        {
            TempData["Error"] = "Only .xlsx files are allowed.";
            return RedirectToAction(nameof(BulkUpload));
        }

        var enrollees = new List<Enrollee>();
        var errors = new List<string>();
        int rowNumber = 2; // Start from row 2 (after header)

        try
        {
            using var stream = new MemoryStream();
            await excelFile.CopyToAsync(stream);
            stream.Position = 0;

            using var package = new ExcelPackage(stream);
            var worksheet = package.Workbook.Worksheets[0];

            for (rowNumber = 2; rowNumber <= worksheet.Dimension.End.Row; rowNumber++)
            {
                try
                {
                    var row = worksheet.Cells[rowNumber, 1, rowNumber, 9]; // Adjust columns as needed

                    var fullName = row[rowNumber, 1].GetValue<string>()?.Trim();
                    var gender = row[rowNumber, 2].GetValue<string>()?.Trim();
                    var dobStr = row[rowNumber, 3].GetValue<string>()?.Trim();
                    var phone = row[rowNumber, 4].GetValue<string>()?.Trim();
                    var state = row[rowNumber, 5].GetValue<string>()?.Trim();
                    var lga = row[rowNumber, 6].GetValue<string>()?.Trim();
                    var ward = row[rowNumber, 7].GetValue<string>()?.Trim();
                    var address = row[rowNumber, 8].GetValue<string>()?.Trim();
                    long? nin = null;
                    string? ninText = row[rowNumber, 9].GetValue<string>()?.Trim();
                    if (!string.IsNullOrWhiteSpace(ninText))
                    {
                        if (ninText.Length != 11 || !ninText.All(char.IsDigit) || !long.TryParse(ninText, out long parsedNin))
                        {
                            errors.Add($"Row {rowNumber}: NIN must contain exactly 11 digits when provided");
                            continue;
                        }

                        nin = parsedNin;
                    }


                    if (string.IsNullOrEmpty(fullName) || string.IsNullOrEmpty(state))
                    {
                        errors.Add($"Row {rowNumber}: Missing name or state");
                        continue;
                    }

                    if (!DateTime.TryParse(dobStr, out DateTime dob))
                    {
                        errors.Add($"Row {rowNumber}: Invalid date of birth");
                        continue;
                    }


                    var enrollee = new Enrollee
                    {
                        FullName = fullName!,
                        Gender = gender == "M" || gender == "Male" ? "Male" : "Female",
                        DateOfBirth = dob,
                        Phone = string.IsNullOrWhiteSpace(phone) ? null : phone,
                        State = state!,
                        LGA = lga ?? "N/A",
                        Ward = ward ?? "N/A",
                        Address = address ?? "N/A",
                        HmoId = hmoId,
                        ProviderId = providersId,
                        NIN = nin,
                        Status = "Active",
                        DateRegistered = DateTime.Now,
                        RegisteredBy = User.Identity?.Name ?? "Bulk Upload"
                    };

                    // Generate Enrollment Number
                    var stateCode = GetStateCode(state!);
                    var lastEnrollee = await _context.Enrollees
                        .OrderByDescending(e => e.Id)
                        .FirstOrDefaultAsync();

                    int nextSeq = (lastEnrollee?.Id ?? 0) + 1;
                    enrollee.EnrollmentNumber = $"CTH-{DateTime.Now:yyyy}-{stateCode}-{nextSeq:D6}";

                    enrollees.Add(enrollee);
                }
                catch (Exception ex)
                {
                    errors.Add($"Row {rowNumber}: {ex.Message}");
                }
            }

            if (errors.Any())
            {
                TempData["Error"] = $"Upload completed with errors: {errors.Count} rows failed.";
                TempData["ErrorDetails"] = string.Join("<br>", errors.Take(20));
            }
            else
            {
                _context.Enrollees.AddRange(enrollees);
                await _context.SaveChangesAsync();
                TempData["Success"] = $"{enrollees.Count} enrollees uploaded successfully!";
            }
        }
        catch (Exception ex)
        {
            TempData["Error"] = "Error processing file: " + ex.Message;
        }

        return RedirectToAction(nameof(BulkUpload));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Roles = "HMO")]
    public async Task<IActionResult> DeleteSelectedEnrollees(
        int[] ids, string search = "", string status = "All", string state = "All", int page = 1, int pageSize = 30, int? facility = null)
    {
        if (!ModelState.IsValid)
        {
            return BadRequest();
        }

        var currentUser = await _userManager.GetUserAsync(User);
        if (currentUser?.HmoId == null)
        {
            return Forbid();
        }

        var result = await EnrolleeBulkDeletion.DeleteAsync(
            _context, _context.Enrollees.Where(e => e.HmoId == currentUser.HmoId.Value), ids,
            _auditService, AuditActor.Format(currentUser, User.Identity?.Name), HttpContext.RequestAborted);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Message;
        return RedirectToAction(nameof(EnrolleeDashboard), new { search, status, state, page, pageSize, facility });
    }

    // DELETE GET — SHOW CONFIRMATION
    [Authorize(Roles = "CTSHIPAdmin,HMO")]
    public async Task<IActionResult> DeleteEnrollee(int id)
    {
        var enrollee = await (await GetEnrolleesForDeletionAsync())
            .Include(e => e.Encounters)
            .Include(e => e.Claims)
            .FirstOrDefaultAsync(e => e.Id == id);

        if (enrollee == null)
        {
            TempData["Error"] = "Enrollee not found.";
            return RedirectToAction(nameof(EnrolleeDashboard));
        }

        // CHECK FOR DEPENDENCIES
        ViewBag.HasEncounters = enrollee.Encounters?.Any() == true;
        ViewBag.HasClaims = enrollee.Claims?.Any() == true;
        ViewBag.CanDelete = !ViewBag.HasEncounters && !ViewBag.HasClaims;

        return View(enrollee);
    }

    // DELETE POST — SAFE & CONFIRMED
    [HttpPost, ActionName("DeleteEnrollee")]
    [ValidateAntiForgeryToken]
    [Authorize(Roles = "CTSHIPAdmin,HMO")]
    public async Task<IActionResult> DeleteEnrolleeConfirmed(int id)
    {
        var enrollee = await (await GetEnrolleesForDeletionAsync())
            .Include(e => e.Encounters)
            .Include(e => e.Claims)
            .FirstOrDefaultAsync(e => e.Id == id);

        if (enrollee == null)
        {
            TempData["Error"] = "Enrollee not found.";
            return RedirectToAction(nameof(EnrolleeDashboard));
        }

        // FINAL SAFETY CHECK — PREVENT ORPHAN RECORDS
        if (enrollee.Encounters?.Any() == true || enrollee.Claims?.Any() == true)
        {
            TempData["Error"] = "Cannot delete enrollee with existing encounters or claims. Delete those first.";
            return RedirectToAction(nameof(DeleteEnrollee), new { id });
        }

        try
        {
            // Optional: Delete photo file
            if (!string.IsNullOrEmpty(enrollee.PhotoPath))
            {
                var filePath = Path.Combine(Directory.GetCurrentDirectory(), "wwwroot", enrollee.PhotoPath.TrimStart('/'));
                if (System.IO.File.Exists(filePath))
                    System.IO.File.Delete(filePath);
            }

            _context.Enrollees.Remove(enrollee);
            await _context.SaveChangesAsync();

            TempData["Success"] = $"Enrollee {enrollee.FullName} ({enrollee.EnrollmentNumber}) deleted permanently.";
        }
        catch (Exception)
        {
            TempData["Error"] = "Failed to delete enrollee. Please try again.";
        }

        return RedirectToAction(nameof(EnrolleeDashboard));
    }

    private async Task<IQueryable<Enrollee>> GetEnrolleesForDeletionAsync()
    {
        if (!User.IsInRole("HMO"))
        {
            return _context.Enrollees;
        }

        var hmoId = (await _userManager.GetUserAsync(User))?.HmoId;
        return _context.Enrollees.Where(e => hmoId.HasValue && e.HmoId == hmoId);
    }

    [Authorize(Roles = "HMO")]
    public async Task<IActionResult> EnrolleeDashboard(
        string search = "",
        string status = "All",
        string state = "All",
        int page = 1,
        int pageSize = 30,
        int? facility = null)
    {
        var currentUser = await _userManager.GetUserAsync(User);
        if (currentUser?.HmoId == null)
        {
            TempData["Error"] = "Your account is not linked to any HMO.";
            return RedirectToAction("Index", "Home");
        }

        var query = _context.Enrollees.AsQueryable();

        // 1. Primary Filter (HMO ID)
        query = query.Where(e => e.HmoId == currentUser.HmoId.Value);

        // 2. Search
        if (!string.IsNullOrWhiteSpace(search))
        {
            var s = $"%{search.Trim()}%";
            query = query.Where(e => EF.Functions.Like(e.FullName, s) ||
                                     EF.Functions.Like(e.EnrollmentNumber, s));
        }

        // 3. Status (Ensure exact string match)
        if (!string.IsNullOrWhiteSpace(status) && !status.Equals("all", StringComparison.OrdinalIgnoreCase))
        {
            query = query.Where(e => e.Status == status);
        }

        // 4. State (Case-insensitive check for 'all')
        if (!string.IsNullOrWhiteSpace(state) && !state.Equals("all", StringComparison.OrdinalIgnoreCase))
        {
            query = query.Where(e => e.State == state);
        }

        var facilities = _context.Providers.AsNoTracking().Where(p => p.HmoId == currentUser.HmoId.Value);
        if (!string.IsNullOrWhiteSpace(state) && !state.Equals("all", StringComparison.OrdinalIgnoreCase))
        {
            facilities = facilities.Where(p => p.State == state);
        }

        if (facility.HasValue)
        {
            query = query.Where(e => e.ProviderId == facility.Value && facilities.Any(p => p.Id == e.ProviderId));
        }

        var totalItems = await query.CountAsync();
        pageSize = pageSize > 0 ? pageSize : 30;
        var totalPages = (int)Math.Ceiling(totalItems / (double)pageSize);
        page = Math.Clamp(page, 1, Math.Max(1, totalPages));

        // PAGINATION - OrderBy is mandatory for stable Skip/Take
        var enrollees = await query
            .OrderByDescending(e => e.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync();
        //var totalRecords = await enrollees.CountAsync();

      
        // VIEW DATA
        ViewBag.HmoName = enrollees.FirstOrDefault()?.Hmo?.Name ?? "Your HMO";
        ViewBag.TotalEnrollees = totalItems;
        ViewBag.ActiveEnrollees = await _context.Enrollees
            .CountAsync(e => e.HmoId == currentUser.HmoId && e.Status == "Active");
        ViewData["IndicatorScope"] = new CTSHIPDashboard.Services.IndicatorScope(HmoId: currentUser.HmoId);
        var dashboardVisits = _context.VisitMetrics.Where(e => e.HmoId == currentUser.HmoId);
        ViewBag.TotalEncounters = await dashboardVisits.CountAsync();
        ViewBag.TotalVisits = await dashboardVisits.Select(e => new { e.EnrolleeId, e.VisitDate.Date }).Distinct().CountAsync();
        ViewBag.TotalClaims = await _context.Enrollees
            .Where(e => e.HmoId == currentUser.HmoId)
            .SumAsync(e => e.Claims.Count);

        ViewBag.Search = search;
        ViewBag.Status = status;
        ViewBag.State = state;
        ViewBag.Facility = facility?.ToString();
        ViewBag.FacilityList = new SelectList(await facilities.OrderBy(p => p.Name).ThenBy(p => p.Id)
            .Select(p => new { p.Id, p.Name }).ToListAsync(), "Id", "Name", facility);
        ViewBag.CurrentPage = page > 0 ? page : 1;
        ViewBag.TotalPages = totalPages;
        ViewBag.EnrolleePageSize = pageSize;

        return View(enrollees);
    }

    [Authorize(Roles = "HMO")]
    public async Task<IActionResult> ExportEnrollees()
    {
        var currentUser = await _userManager.GetUserAsync(User);
        if (currentUser?.HmoId == null)
        {
            TempData["Error"] = "Your account is not linked to any HMO.";
            return RedirectToAction("Dashboard");
        }

        var hmoId = currentUser.HmoId.Value;

        // Get all enrollees under this HMO
        var enrollees = await _context.Enrollees
            .Include(e => e.Hmo)
            .Where(e => e.HmoId == hmoId)
            .Select(e => new
            {
                FullName = e.FullName,
                EnrollmentNumber = e.EnrollmentNumber,
                NIN = e.NIN,
                Phone = e.Phone ?? "N/A",
                Gender = e.Gender,
                DateOfBirth = e.DateOfBirth.ToString("dd-MMM-yyyy"),
                State = e.State,
                LGA = e.LGA,
                Ward = e.Ward,
                HMO = e.Hmo.Name,
                Status = (e.Status == "Active") ? "Active" : "Inactive",
                DateRegistered = e.DateRegistered.ToString("dd-MMM-yyyy")
            })
            .OrderBy(e => e.FullName)
            .ToListAsync();

        if (!enrollees.Any())
        {
            TempData["Error"] = "No enrollees found under your HMO.";
            return RedirectToAction("EnrolleeDashboard");
        }

        // Generate Excel
        using var package = new ExcelPackage();
        var ws = package.Workbook.Worksheets.Add("Enrollees");

        // Header
        ws.Cells[1, 1].LoadFromCollection(enrollees, true);
        var headerRange = ws.Cells[1, 1, 1, ws.Dimension.End.Column];
        headerRange.Style.Font.Bold = true;
        headerRange.Style.Fill.PatternType = ExcelFillStyle.Solid;
        headerRange.Style.Fill.BackgroundColor.SetColor(Color.FromArgb(0, 100, 0)); // Dark green
        headerRange.Style.Font.Color.SetColor(Color.White);
        headerRange.Style.HorizontalAlignment = ExcelHorizontalAlignment.Center;

        // Auto-fit & date formatting
        ws.Cells[ws.Dimension.Address].AutoFitColumns();
        for (int col = 1; col <= ws.Dimension.End.Column; col++)
        {
            if (ws.Cells[2, col].Value is string dateStr && DateTime.TryParse(dateStr, out _))
                ws.Column(col).Style.Numberformat.Format = "dd-MMM-yyyy";
        }

        var excelBytes = package.GetAsByteArray();

        return File(excelBytes,
                    "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                    $"HMO_Enrollees_{currentUser.hmo?.Name ?? "All"}_{DateTime.Now:yyyyMMdd_HHmm}.xlsx");
    }

    [Authorize(Roles = "HMO")]
    public async Task<IActionResult> ExportClaims()
    {
        var currentUser = await _userManager.GetUserAsync(User);
        if (currentUser?.HmoId == null)
        {
            TempData["Error"] = "Your account is not linked to any HMO.";
            return RedirectToAction("Dashboard");
        }

        var hmoId = currentUser.HmoId.Value;

        // Get all claims under this HMO
        var claims = (await _context.Claims
           .Include(c => c.Enrollee)
           .Include(c => c.Provider)
           .Where(c => c.HmoId == hmoId)
           .WhereProviderCanUseClaims()
           .OrderByDescending(c => c.DateSubmitted) // Sort by the raw DateTime first
           .ToListAsync()) // Data is now in-memory
           .Select(c => new
           {
            ClaimNumber = c.ClaimNumber,
            EnrolleeName = c.Enrollee.FullName,
            EnrollmentNumber = c.Enrollee.EnrollmentNumber,
            ProviderName = c.Provider.Name,
            Amount = c.Amount,
            Status = c.Status,
          // Format the date now that we are on the client side
            DateSubmitted = c.DateSubmitted.ToString("dd-MMM-yyyy"),
            Diagnosis = c.Diagnosis ?? "N/A",
            Treatment = c.Treatment ?? "N/A"
           })
           .ToList();


        if (!claims.Any())
        {
            TempData["Error"] = "No claims found under your HMO.";
            return RedirectToAction("Dashboard", "Claims");
        }

        // Generate Excel
        using var package = new ExcelPackage();
        var ws = package.Workbook.Worksheets.Add("HMO Claims");

        // Load data with headers
        ws.Cells[1, 1].LoadFromCollection(claims, true);

        // Style header row
        var headerRange = ws.Cells[1, 1, 1, ws.Dimension.End.Column];
        headerRange.Style.Font.Bold = true;
        headerRange.Style.Fill.PatternType = ExcelFillStyle.Solid;
        headerRange.Style.Fill.BackgroundColor.SetColor(Color.FromArgb(0, 100, 0)); // Dark green
        headerRange.Style.Font.Color.SetColor(Color.White);
        headerRange.Style.HorizontalAlignment = ExcelHorizontalAlignment.Center;

        // Auto-fit columns & format dates/numbers
        ws.Cells[ws.Dimension.Address].AutoFitColumns();
        ws.Column(7).Style.Numberformat.Format = "dd-MMM-yyyy"; // DateSubmitted
        ws.Column(5).Style.Numberformat.Format = "#,##0.00";     // Amount

        var excelBytes = package.GetAsByteArray();

        // Return as downloadable file
        return File(excelBytes,
                    "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                    $"HMO_Claims_{currentUser.hmo?.Name ?? "All"}_{DateTime.Now:yyyyMMdd_HHmm}.xlsx");
    }
}
