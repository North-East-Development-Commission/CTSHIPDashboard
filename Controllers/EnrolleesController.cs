using CTSHIPDashboard.Data;
using CTSHIPDashboard.Models;
using CTSHIPDashboard.Models.ViewModels;
using CTSHIPDashboard.Services;
using CTSHIPDashboard.Helpers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;
using OfficeOpenXml;
using QRCoder;
using System.Drawing;
using System.Globalization;
using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using System.Diagnostics.Metrics;
using static Bogus.DataSets.Name;
using static Microsoft.EntityFrameworkCore.DbLoggerCategory;

public class EnrolleesController : Controller
{
    private const string HmoEnrollmentOfficerRole = "HmoEnrollmentOfficer";
    private const string EnrolleeManageRoles = "CTSHIPAdmin,HMO,HmoEnrollmentOfficer";
    private const string EnrolleeViewRoles = "Admin,CTSHIPAdmin,HMO,HmoEnrollmentOfficer,Provider,Monitoring,NHIA,SSHIA,IHSA,NEDCAdmin,StateOffice";
    private const string EnrolleeDashboardRoles = "HMO,HmoEnrollmentOfficer";
    private const string EnrolleeDirectoryRoles = "CTSHIPAdmin,HMO,HmoEnrollmentOfficer,Monitoring,NHIA,SSHIA,IHSA,NEDCAdmin";
    private const int EnrolleePageSize = 30;

    private readonly ApplicationDbContext _context;
    private readonly UserManager<ApplicationUser> _userManager;
    private readonly IWebHostEnvironment _hostEnvironment;
    private readonly IDeathRegisterService _deathRegisterService;
    private readonly CTSHIPDashboard.Services.IAuditService _auditService;

    public EnrolleesController(ApplicationDbContext context, UserManager<ApplicationUser> userManager, IWebHostEnvironment hostEnvironment, IDeathRegisterService deathRegisterService, CTSHIPDashboard.Services.IAuditService auditService)
    {
        _context = context;
        _userManager = userManager;
        _hostEnvironment = hostEnvironment;
        _deathRegisterService = deathRegisterService;
        _auditService = auditService;
    }

    private bool IsHmoEnrollmentScopedUser()
    {
        return User.IsInRole("HMO") || User.IsInRole(HmoEnrollmentOfficerRole);
    }

    private bool IsFacilityEnrollmentOfficer(ApplicationUser? user) =>
        User.IsInRole(HmoEnrollmentOfficerRole) && !User.IsInRole("HMO") && user?.ProviderId != null;

    private IActionResult RedirectAfterEnrollmentChange()
    {
        if (User.IsInRole(HmoEnrollmentOfficerRole))
        {
            return RedirectToAction(nameof(Dashboard));
        }

        if (User.IsInRole("HMO"))
        {
            return RedirectToAction("EnrolleeDashboard", "Hmo");
        }

        return RedirectToAction(nameof(Index));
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


    private bool HasProgramWideEnrolleeAccess()
    {
        return User.IsInRole("Admin")
            || User.IsInRole("CTSHIPAdmin")
            || User.IsInRole("Monitoring")
            || User.IsInRole("NHIA")
            || User.IsInRole("IHSA")
            || User.IsInRole("NEDCAdmin");
    }

    private async Task<bool> CanAccessEnrolleeAsync(
        Enrollee enrollee,
        ApplicationUser? currentUser,
        int? encounterProviderId = null,
        CancellationToken cancellationToken = default)
    {
        if (HasProgramWideEnrolleeAccess())
        {
            return true;
        }

        if (IsHmoEnrollmentScopedUser())
        {
            return currentUser?.HmoId.HasValue == true && enrollee.HmoId == currentUser.HmoId.Value
                && (!IsFacilityEnrollmentOfficer(currentUser) || enrollee.ProviderId == currentUser.ProviderId);
        }

        if (User.IsInRole("SSHIA") || User.IsInRole("StateOffice"))
        {
            return !string.IsNullOrWhiteSpace(currentUser?.State)
                && string.Equals(enrollee.State, currentUser.State.Trim(), StringComparison.OrdinalIgnoreCase);
        }

        if (User.IsInRole("Provider"))
        {
            if (currentUser == null || !currentUser.ProviderId.HasValue)
            {
                return false;
            }

            int providerId = currentUser.ProviderId.Value;
            if (encounterProviderId == providerId || enrollee.ProviderId == providerId)
            {
                return true;
            }

            return await _context.Encounters
                .AsNoTracking()
                .AnyAsync(encounter =>
                    encounter.EnrolleeId == enrollee.Id
                    && encounter.ProviderId == providerId,
                    cancellationToken);
        }

        return false;
    }

    private async Task PopulateEnrolleeEncounterHistoryAsync(Enrollee enrollee, CancellationToken cancellationToken = default)
    {
        List<Encounter> encounters = await _context.Encounters
            .AsNoTracking()
            .Include(encounter => encounter.Provider)
            .Include(encounter => encounter.Doctor)
            .Include(encounter => encounter.Claim)
            .Include(encounter => encounter.Services)
            .Where(encounter => encounter.EnrolleeId == enrollee.Id)
            .OrderByDescending(encounter => encounter.VisitDate)
            .ThenByDescending(encounter => encounter.Id)
            .AsSplitQuery()
            .ToListAsync(cancellationToken);

        enrollee.Encounters = encounters;
        ViewBag.TotalEncounters = encounters.Count;
        ViewBag.LastEncounterDate = encounters.FirstOrDefault()?.VisitDate;
    }

    private async Task PopulateEnrolleeClaimStatsAsync(int enrolleeId, CancellationToken cancellationToken = default)
    {
        ViewBag.TotalClaims = await _context.Claims
            .AsNoTracking()
            .CountAsync(claim => claim.EnrolleeId == enrolleeId, cancellationToken);
        ViewBag.PaidClaims = await _context.Claims
            .AsNoTracking()
            .CountAsync(claim => claim.EnrolleeId == enrolleeId && claim.Status == "Paid", cancellationToken);
    }
    // INDEX — ALL ENROLLEES
    // GET: /Enrollee or /Enrollee/Index
    [Authorize(Roles = EnrolleeDirectoryRoles)]
    public async Task<IActionResult> Index(
        string search = "",      // Search by name, phone, NIN, or enrollment number
        string status = "",      // "Active", "Inactive", "Suspended", etc.
        string state = "",       // Optional: filter by state
        string hmo = "",         // Optional: filter by HMO
        int page = 1,
        int? facility = null)
    {
        // Start building query
        var enrollees = _context.Enrollees
            .Include(e => e.Hmo)
            .AsQueryable();

        ApplicationUser? currentUser = await _userManager.GetUserAsync(User);
        int? restrictedHmoId = IsHmoEnrollmentScopedUser() ? currentUser?.HmoId : null;
        if (IsHmoEnrollmentScopedUser() && !restrictedHmoId.HasValue)
        {
            TempData["Error"] = "Your account is not linked to an HMO.";
            return RedirectToAction("Index", "Home");
        }

        if (restrictedHmoId.HasValue)
        {
            enrollees = enrollees.Where(e => e.HmoId == restrictedHmoId.Value);
            if (IsFacilityEnrollmentOfficer(currentUser))
                enrollees = enrollees.Where(e => e.ProviderId == currentUser!.ProviderId);
            hmo = restrictedHmoId.Value.ToString();
        }

        string? restrictedState = null;
        if (User.IsInRole("SSHIA"))
        {
            restrictedState = currentUser?.State?.Trim();
            if (string.IsNullOrWhiteSpace(restrictedState))
            {
                TempData["Error"] = "Your account is not linked to a state.";
                return RedirectToAction("Index", "Home");
            }

            enrollees = enrollees.Where(e => e.State == restrictedState);
            state = restrictedState;
        }

        // SEARCH — Smart multi-field search
        if (!string.IsNullOrWhiteSpace(search))
        {
            search = search.Trim().ToLowerInvariant();

            enrollees = enrollees.Where(e =>
                e.FullName.ToLower().Contains(search) ||
                e.EnrollmentNumber.ToLower().Contains(search) ||
                (e.Phone != null && e.Phone.Contains(search)) ||
                (e.NIN.HasValue && e.NIN.Value.ToString().Contains(search))
            );
        }

        // FILTER: Status
        if (!string.IsNullOrWhiteSpace(status) && status != "all")
        {
            enrollees = enrollees.Where(e => e.Status == status);
        }

        // FILTER: State
        if (!string.IsNullOrWhiteSpace(state) && state != "all")
        {
            enrollees = enrollees.Where(e => e.State == state);
        }

        // FILTER: HMO
        if (!string.IsNullOrWhiteSpace(hmo) && hmo != "all")
        {
            enrollees = enrollees.Where(e => e.HmoId.ToString() == hmo || (e.Hmo != null && e.Hmo.Name == hmo));
        }

        var facilityOptions = await GetDirectoryFacilitiesAsync(state, hmo, currentUser, HttpContext.RequestAborted);
        if (facility.HasValue)
        {
            enrollees = facilityOptions.Any(option => option.Id == facility.Value)
                ? enrollees.Where(e => e.ProviderId == facility.Value)
                : enrollees.Where(e => false);
        }

        // PAGINATION
        var totalRecords = await enrollees.CountAsync();
        var totalPages = (int)Math.Ceiling(totalRecords / (double)EnrolleePageSize);
        page = Math.Clamp(page, 1, Math.Max(1, totalPages));

        var model = await enrollees
            .OrderByDescending(e => e.Id)
            .Skip((page - 1) * EnrolleePageSize)
            .Take(EnrolleePageSize)
            .Select(e => new EnrolleeListViewModel
            {
                Id = e.Id,
                FullName = e.FullName,
                EnrollmentNumber = e.EnrollmentNumber,
                Gender = e.Gender,
                Phone = e.Phone,
                State = e.State,
                NIN = e.NIN,
                HmoName = e.Hmo != null ? e.Hmo.Name : "Not Assigned",
                Status = e.Status,
                DateRegistered = e.DateRegistered,
                PhotoPath = e.PhotoPath ?? "/img/icon-192.png"
            })
            .ToListAsync();

        // ViewBag — for filters, pagination & dropdowns
        ViewBag.Search = search;
        ViewBag.Status = status;
        ViewBag.State = state;
        ViewBag.Hmo = hmo;
        ViewBag.Facility = facility?.ToString();
        ViewBag.FacilityList = new SelectList(facilityOptions, "Id", "Name", facility);

        ViewBag.CurrentPage = page;
        ViewBag.TotalPages = totalPages;
        ViewBag.TotalRecords = totalRecords;

        // Dropdown data
        ViewBag.StatusList = new SelectList(new[]
        {
        new { Value = "", Text = "All Status" },
        new { Value = "Active", Text = "Active" },
        new { Value = "Inactive", Text = "Inactive" },
        new { Value = "Suspended", Text = "Suspended" }
    }, "Value", "Text", status);

        IQueryable<Enrollee> stateQuery = _context.Enrollees.AsNoTracking();
        if (restrictedHmoId.HasValue)
        {
            stateQuery = stateQuery.Where(e => e.HmoId == restrictedHmoId.Value);
        }

        if (!string.IsNullOrWhiteSpace(restrictedState))
        {
            stateQuery = stateQuery.Where(e => e.State == restrictedState);
        }

        ViewBag.StateList = new SelectList(await stateQuery
            .Select(e => e.State).Distinct().OrderBy(s => s).ToListAsync(), state);

        IQueryable<Hmo> hmoQuery = _context.Hmos.AsNoTracking();
        if (restrictedHmoId.HasValue)
        {
            hmoQuery = hmoQuery.Where(h => h.Id == restrictedHmoId.Value);
        }

        if (!string.IsNullOrWhiteSpace(restrictedState))
        {
            hmoQuery = hmoQuery.Where(h => h.Enrollees.Any(e => e.State == restrictedState));
        }

        ViewBag.HmoList = new SelectList(await hmoQuery
            .Select(h => new { h.Id, h.Name })
            .OrderBy(h => h.Name)
            .ToListAsync(), "Id", "Name", hmo);

        return View(model);
    }

    [HttpGet]
    [Authorize(Roles = EnrolleeDirectoryRoles)]
    public async Task<IActionResult> DirectoryFacilities(string state = "", string hmo = "", CancellationToken cancellationToken = default)
    {
        var currentUser = await _userManager.GetUserAsync(User);
        return Json(await GetDirectoryFacilitiesAsync(state, hmo, currentUser, cancellationToken));
    }

    private Task<List<EnrolleeFacilityOption>> GetDirectoryFacilitiesAsync(
        string state, string hmo, ApplicationUser? currentUser, CancellationToken cancellationToken)
    {
        if (IsHmoEnrollmentScopedUser())
        {
            if (currentUser?.HmoId == null)
            {
                return Task.FromResult(new List<EnrolleeFacilityOption>());
            }

            hmo = currentUser.HmoId.Value.ToString();
        }

        if (User.IsInRole("SSHIA"))
        {
            if (string.IsNullOrWhiteSpace(currentUser?.State))
            {
                return Task.FromResult(new List<EnrolleeFacilityOption>());
            }

            state = currentUser.State.Trim();
        }

        var facilities = _context.Providers.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(state) && !state.Equals("all", StringComparison.OrdinalIgnoreCase))
        {
            facilities = facilities.Where(p => p.State == state);
        }

        if (!string.IsNullOrWhiteSpace(hmo) && hmo != "all")
        {
            facilities = int.TryParse(hmo, out int hmoId)
                ? facilities.Where(p => p.HmoId == hmoId)
                : facilities.Where(p => _context.Hmos.Any(h => h.Id == p.HmoId && h.Name == hmo));
        }

        if (IsFacilityEnrollmentOfficer(currentUser))
        {
            facilities = facilities.Where(p => p.Id == currentUser!.ProviderId);
        }

        return facilities.OrderBy(p => p.Name).ThenBy(p => p.Id)
            .Select(p => new EnrolleeFacilityOption(p.Id, p.Name))
            .ToListAsync(cancellationToken);
    }

    private sealed record EnrolleeFacilityOption(int Id, string Name);

    // CREATE
    // GET: Enrollee/Create
    [Authorize(Roles = EnrolleeManageRoles)]
    public async Task<IActionResult> Create()
    {
        var enrollee = new Enrollee();
        await PopulateCreateDropdownsAsync(enrollee);
        return View(enrollee);
    }

    // POST: Enrollee/Create
    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Roles = EnrolleeManageRoles)]
    public async Task<IActionResult> Create(Enrollee enrollee)
    {
        enrollee.Address = enrollee.Address?.Trim() ?? string.Empty;
        enrollee.Gender = GenderClassification.Normalize(enrollee.Gender) ?? enrollee.Gender;
        enrollee.OtherVulnerableCategory = null;
        ModelState.Remove(nameof(Enrollee.OtherVulnerableCategory));
        // Remove EnrollmentNumber from validation (we generate it)
        ModelState.Remove(nameof(Enrollee.EnrollmentNumber));

        ApplicationUser? currentUser = await _userManager.GetUserAsync(User);
        if (IsHmoEnrollmentScopedUser())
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

        await ValidateEnrollmentAssignmentAsync(enrollee, "Select a facility assigned to the selected HMO.");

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
                    await PopulateCreateDropdownsAsync(enrollee);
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

            await _auditService.LogAsync(
                "Enrollee.Created",
                AuditActor.Format(currentUser, User.Identity?.Name),
                enrollee.EnrollmentNumber,
                AuditActor.Details(
                    $"Name:{enrollee.FullName}",
                    $"HMO:{enrollee.HmoId}",
                    $"Provider:{enrollee.ProviderId}",
                    $"State:{enrollee.State}"),
                HttpContext.RequestAborted);

            TempData["Success"] = $"Enrollee registered successfully! Enrollment ID: {enrollee.EnrollmentNumber}";
            return RedirectAfterEnrollmentChange();
        }

        // If failed, repopulate dropdowns
        await PopulateCreateDropdownsAsync(enrollee);
        return View(enrollee);
    }

    private async Task PopulateCreateDropdownsAsync(Enrollee enrollee)
    {
        ApplicationUser? currentUser = await _userManager.GetUserAsync(User);
        bool facilityScoped = IsFacilityEnrollmentOfficer(currentUser);
        int? restrictedHmoId = IsHmoEnrollmentScopedUser() ? currentUser?.HmoId : null;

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
            .Where(p => !facilityScoped || p.Id == currentUser!.ProviderId)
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

    private async Task ValidateEnrollmentAssignmentAsync(Enrollee enrollee, string providerErrorMessage)
    {
        var officer = await _userManager.GetUserAsync(User);
        if (IsFacilityEnrollmentOfficer(officer) && enrollee.ProviderId != officer!.ProviderId)
            ModelState.AddModelError(nameof(Enrollee.ProviderId), "Select your assigned facility.");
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
            ModelState.AddModelError(nameof(Enrollee.ProviderId), providerErrorMessage);
        }
    }

    // EDIT
    [Authorize(Roles = EnrolleeManageRoles)]
    public async Task<IActionResult> Edit(int id)
    {
        var enrollee = await _context.Enrollees.AsNoTracking().FirstOrDefaultAsync(e => e.Id == id);
        if (enrollee == null) return NotFound();

        ApplicationUser? currentUser = await _userManager.GetUserAsync(User);
        if (IsHmoEnrollmentScopedUser()
            && (!(currentUser?.HmoId.HasValue ?? false) || enrollee.HmoId != currentUser!.HmoId
                || (IsFacilityEnrollmentOfficer(currentUser) && enrollee.ProviderId != currentUser.ProviderId)))
        {
            return Forbid();
        }

        if (User.IsInRole("SSHIA")
            && (string.IsNullOrWhiteSpace(currentUser?.State)
                || !string.Equals(enrollee.State, currentUser.State.Trim(), StringComparison.OrdinalIgnoreCase)))
        {
            return Forbid();
        }

        await PopulateEditDropdownsAsync(enrollee, IsHmoEnrollmentScopedUser() ? currentUser?.HmoId : null);
        return View(enrollee);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Roles = EnrolleeManageRoles)]
    public async Task<IActionResult> Edit(int id, Enrollee enrollee)
    {
        if (id != enrollee.Id) return NotFound();
        ModelState.Remove(nameof(Enrollee.EnrollmentNumber));

        Enrollee? existing = await _context.Enrollees.FirstOrDefaultAsync(e => e.Id == id);
        if (existing == null) return NotFound();

        ApplicationUser? currentUser = await _userManager.GetUserAsync(User);
        int? restrictedHmoId = IsHmoEnrollmentScopedUser() ? currentUser?.HmoId : null;
        if (IsHmoEnrollmentScopedUser()
            && (!restrictedHmoId.HasValue || existing.HmoId != restrictedHmoId
                || (IsFacilityEnrollmentOfficer(currentUser) && existing.ProviderId != currentUser!.ProviderId)))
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
        if (IsFacilityEnrollmentOfficer(currentUser) && enrollee.ProviderId != currentUser!.ProviderId)
            ModelState.AddModelError(nameof(Enrollee.ProviderId), "Select your assigned facility.");
        if (enrollee.ProviderId.HasValue
            && !await _context.Providers.AnyAsync(p =>
                p.Id == enrollee.ProviderId.Value
                && (!requestedHmoId.HasValue || p.HmoId == requestedHmoId.Value)))
        {
            ModelState.AddModelError(nameof(Enrollee.ProviderId), "Select a facility assigned to the selected HMO.");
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
                ApplyEditableFields(existing, enrollee);
                existing.HmoId = requestedHmoId;
                existing.ProviderId = enrollee.ProviderId;
                existing.Status = enrollee.Status;

                await _context.SaveChangesAsync();

                await _auditService.LogAsync(
                    "Enrollee.Updated",
                    AuditActor.Format(currentUser, User.Identity?.Name),
                    existing.EnrollmentNumber,
                    AuditActor.Details(
                        $"Name:{existing.FullName}",
                        $"Status:{existing.Status}",
                        $"HMO:{existing.HmoId}",
                        $"Provider:{existing.ProviderId}",
                        enrollee.PhotoFile != null ? "Photo:Updated" : null),
                    HttpContext.RequestAborted);

                TempData["Success"] = "Enrollee updated successfully!";
                return RedirectAfterEnrollmentChange();
            }
        }

        enrollee.EnrollmentNumber = existing.EnrollmentNumber;
        enrollee.DateRegistered = existing.DateRegistered;
        enrollee.PhotoPath = existing.PhotoPath;
        enrollee.HmoId = requestedHmoId;
        await PopulateEditDropdownsAsync(enrollee, restrictedHmoId);
        return View(enrollee);
    }

    private async Task PopulateEditDropdownsAsync(Enrollee enrollee, int? restrictedHmoId = null)
    {
        var currentUser = await _userManager.GetUserAsync(User);
        bool facilityScoped = IsFacilityEnrollmentOfficer(currentUser);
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
            .Where(p => !facilityScoped || p.Id == currentUser!.ProviderId)
            .OrderBy(p => p.Name)
            .Select(p => new SelectListItem
            {
                Value = p.Id.ToString(),
                Text = p.Name,
                Selected = p.Id == enrollee.ProviderId
            })
            .ToListAsync();
    }

    private static void ApplyEditableFields(Enrollee target, Enrollee source)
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

    // DETAILS
    [Authorize(Roles = EnrolleeViewRoles)]
    public async Task<IActionResult> Details(int id, CancellationToken cancellationToken = default)
    {
        var enrollee = await _context.Enrollees
            .Include(e => e.Hmo)
            .Include(e => e.provider)
            .Include(e => e.MedicalHistories)
            .FirstOrDefaultAsync(e => e.Id == id, cancellationToken);
        if (enrollee == null) return NotFound();

        ApplicationUser? currentUser = await _userManager.GetUserAsync(User);
        if (!await CanAccessEnrolleeAsync(enrollee, currentUser, cancellationToken: cancellationToken))
        {
            return Forbid();
        }

        await PopulateEnrolleeClaimStatsAsync(enrollee.Id, cancellationToken);
        await PopulateEnrolleeEncounterHistoryAsync(enrollee, cancellationToken);

        return View(enrollee);
    }

    [Authorize(Roles = EnrolleeViewRoles)]
    public async Task<IActionResult> EncounterDetails(int id, CancellationToken cancellationToken = default)
    {
        Encounter? encounter = await _context.Encounters
            .Include(e => e.Enrollee).ThenInclude(e => e!.Hmo)
            .Include(e => e.Enrollee).ThenInclude(e => e!.provider)
            .Include(e => e.Provider)
            .Include(e => e.Doctor)
            .Include(e => e.Services)
            .Include(e => e.Prescriptions).ThenInclude(p => p.DrugInventoryItem)
            .Include(e => e.PresentingComplaints)
            .Include(e => e.Queries)
            .Include(e => e.AuditTrails)
            .Include(e => e.Claim)
            .AsSplitQuery()
            .FirstOrDefaultAsync(e => e.Id == id, cancellationToken);

        if (encounter?.Enrollee == null)
        {
            return NotFound();
        }

        ApplicationUser? currentUser = await _userManager.GetUserAsync(User);
        if (!await CanAccessEnrolleeAsync(encounter.Enrollee, currentUser, encounter.ProviderId, cancellationToken))
        {
            return Forbid();
        }

        ViewBag.LinkedReferral = await _context.Referrals
            .Include(referral => referral.ReferredHospital)
            .AsNoTracking()
            .FirstOrDefaultAsync(referral =>
                !referral.IsDeleted
                && referral.EncounterReference == encounter.EncounterNumber,
                cancellationToken);

        return View(encounter);
    }

    // GENERATE UNIQUE ENROLLMENT NUMBER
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
    // Helper: Nigerian States
    private List<SelectListItem> GetNigerianStates()
    {
        return StateSelectListHelper.NorthEastStates();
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

    [HttpGet]
    [Authorize(Roles = EnrolleeManageRoles)]
    public IActionResult GetLgasByState(string state)
    {
        if (!NorthEastLocationData.IsValidState(state))
        {
            return Json(Array.Empty<string>());
        }

        return Json(NorthEastLocationData.GetLgas(state));
    }

    [HttpGet]
    [Authorize(Roles = EnrolleeManageRoles)]
    public async Task<IActionResult> GetWardsByLga(string state, string lga)
    {
        if (!NorthEastLocationData.IsValidLga(state, lga))
        {
            return Json(Array.Empty<string>());
        }

        List<string> wards = await _context.Enrollees
            .AsNoTracking()
            .Where(enrollee =>
                enrollee.State == state
                && enrollee.LGA == lga
                && enrollee.Ward != string.Empty)
            .Select(enrollee => enrollee.Ward)
            .Distinct()
            .OrderBy(ward => ward)
            .Take(250)
            .ToListAsync();

        return Json(wards);
    }


    [HttpGet]
    [Authorize(Roles = EnrolleeManageRoles)]
    public async Task<IActionResult> GetProvidersByHmo(int hmoId, CancellationToken cancellationToken)
    {
        if (hmoId <= 0)
        {
            return Json(new { success = false, providers = Array.Empty<object>() });
        }

        await ReferralProviderSyncHelper.EnsureReferralHospitalsForSecondaryProvidersAsync(_context, hmoId, cancellationToken);

        ApplicationUser? currentUser = await _userManager.GetUserAsync(User);
        IQueryable<Provider> providers = _context.Providers
            .AsNoTracking()
            .Where(provider => provider.IsActive && provider.HmoId == hmoId);

        if (IsHmoEnrollmentScopedUser())
        {
            if (currentUser?.HmoId != hmoId)
            {
                return Forbid();
            }

            if (IsFacilityEnrollmentOfficer(currentUser))
            {
                providers = providers.Where(provider => provider.Id == currentUser.ProviderId);
            }
        }

        List<Provider> providerOptions = await providers
            .OrderBy(provider => provider.Name)
            .ToListAsync(cancellationToken);
        var items = providerOptions.Select(provider => new
        {
            id = provider.Id,
            text = FormatBulkProviderText(provider)
        });

        return Json(new { success = true, providers = items });
    }

    private static string FormatBulkProviderText(Provider provider)
    {
        string text = string.IsNullOrWhiteSpace(provider.State)
            ? provider.Name
            : provider.Name + " - " + provider.State;

        return ReferralProviderSyncHelper.IsReferralProviderLevel(provider.Level)
            ? text + " (Referral Provider)"
            : text;
    }
    // GET: Enrollee/BulkUpload
    [Authorize(Roles = EnrolleeManageRoles)]
    public async Task<IActionResult> BulkUpload()
    {
        ApplicationUser? currentUser = await _userManager.GetUserAsync(User);
        IQueryable<Hmo> hmos = _context.Hmos.AsNoTracking();
        IQueryable<Provider> providers = _context.Providers.AsNoTracking();
        int? selectedHmoId = null;

        if (IsHmoEnrollmentScopedUser())
        {
            if (currentUser?.HmoId == null)
            {
                TempData["Error"] = "Your account is not linked to an HMO.";
                ViewBag.Hmos = new List<SelectListItem>();
                ViewBag.Pros = new List<SelectListItem>();
                return View();
            }

            selectedHmoId = currentUser.HmoId.Value;
            await ReferralProviderSyncHelper.EnsureReferralHospitalsForSecondaryProvidersAsync(_context, selectedHmoId.Value);
            hmos = hmos.Where(hmo => hmo.Id == selectedHmoId.Value);
            providers = providers.Where(provider => provider.HmoId == selectedHmoId.Value);
            if (IsFacilityEnrollmentOfficer(currentUser))
            {
                providers = providers.Where(provider => provider.Id == currentUser.ProviderId);
            }
        }
        else
        {
            providers = providers.Where(provider => false);
        }

        ViewBag.Hmos = await hmos.OrderBy(hmo => hmo.Name).Select(h => new SelectListItem
        {
            Value = h.Id.ToString(),
            Text = h.Name,
            Selected = selectedHmoId.HasValue && h.Id == selectedHmoId.Value
        }).ToListAsync();
        List<Provider> providerOptions = await providers
            .Where(provider => provider.IsActive)
            .OrderBy(provider => provider.Name)
            .ToListAsync();
        ViewBag.Pros = providerOptions.Select(provider => new SelectListItem
        {
            Value = provider.Id.ToString(),
            Text = FormatBulkProviderText(provider)
        }).ToList();

        return View();
    }
    [HttpGet]
    [Authorize(Roles = EnrolleeManageRoles)]
    public IActionResult DownloadBulkUploadTemplate()
    {
        using var package = new ExcelPackage();
        ExcelWorksheet worksheet = package.Workbook.Worksheets.Add("Enrollee Upload");

        for (int index = 0; index < BulkEnrolleeUploadSchema.Columns.Count; index++)
        {
            BulkEnrolleeColumn column = BulkEnrolleeUploadSchema.Columns[index];
            worksheet.Cells[1, index + 1].Value = column.Header;
            worksheet.Cells[2, index + 1].Value = column.Example;
        }

        Dictionary<string, int> templateColumns = BulkEnrolleeUploadSchema.Columns
            .Select((column, index) => new
            {
                Header = BulkEnrolleeUploadSchema.NormalizeHeader(column.Header),
                Column = index + 1
            })
            .ToDictionary(column => column.Header, column => column.Column);

        int TemplateColumn(string header) =>
            templateColumns[BulkEnrolleeUploadSchema.NormalizeHeader(header)];

        worksheet.Cells[2, TemplateColumn("DateOfBirth")].Value = new DateTime(1992, 4, 18);
        worksheet.Cells[2, TemplateColumn("DateOfBirth")].Style.Numberformat.Format = "dd/mm/yyyy";
        worksheet.Cells[2, TemplateColumn("DateRegistered")].Value = new DateTime(2026, 9, 6, 14, 30, 0);
        worksheet.Cells[2, TemplateColumn("DateRegistered")].Style.Numberformat.Format = "dd/mm/yyyy hh:mm";
        foreach (string textHeader in new[] { "EnrollmentNumber", "Phone", "NIN" })
        {
            worksheet.Cells[2, TemplateColumn(textHeader)].Style.Numberformat.Format = "@";
        }

        using (ExcelRange header = worksheet.Cells[1, 1, 1, BulkEnrolleeUploadSchema.Columns.Count])
        {
            header.Style.Font.Bold = true;
            header.Style.Font.Color.SetColor(Color.White);
            header.Style.Fill.PatternType = OfficeOpenXml.Style.ExcelFillStyle.Solid;
            header.Style.Fill.BackgroundColor.SetColor(Color.FromArgb(59, 112, 59));
            header.Style.HorizontalAlignment = OfficeOpenXml.Style.ExcelHorizontalAlignment.Center;
        }

        using (ExcelRange sample = worksheet.Cells[2, 1, 2, BulkEnrolleeUploadSchema.Columns.Count])
        {
            sample.Style.Fill.PatternType = OfficeOpenXml.Style.ExcelFillStyle.Solid;
            sample.Style.Fill.BackgroundColor.SetColor(Color.FromArgb(248, 242, 228));
        }

        worksheet.Cells[worksheet.Dimension.Address].AutoFitColumns();
        worksheet.Column(TemplateColumn("Address")).Width = Math.Max(worksheet.Column(TemplateColumn("Address")).Width, 32);
        worksheet.View.FreezePanes(2, 1);
        worksheet.Cells[1, 1, 2, BulkEnrolleeUploadSchema.Columns.Count].AutoFilter = true;

        ExcelWorksheet guide = package.Workbook.Worksheets.Add("Upload Guide");
        guide.Cells["A1"].Value = "CTSHIP Bulk Enrollee Upload Guide";
        guide.Cells["A1:C1"].Merge = true;
        guide.Cells["A1"].Style.Font.Bold = true;
        guide.Cells["A1"].Style.Font.Size = 16;
        guide.Cells["A1"].Style.Font.Color.SetColor(Color.White);
        guide.Cells["A1"].Style.Fill.PatternType = OfficeOpenXml.Style.ExcelFillStyle.Solid;
        guide.Cells["A1"].Style.Fill.BackgroundColor.SetColor(Color.FromArgb(59, 112, 59));
        guide.Cells["A3"].Value = "Column";
        guide.Cells["B3"].Value = "Requirement";
        guide.Cells["C3"].Value = "Example";

        for (int index = 0; index < BulkEnrolleeUploadSchema.Columns.Count; index++)
        {
            BulkEnrolleeColumn column = BulkEnrolleeUploadSchema.Columns[index];
            int row = index + 4;
            guide.Cells[row, 1].Value = column.Header;
            guide.Cells[row, 2].Value = (column.Required ? "Required. " : "Optional. ") + column.Description;
            guide.Cells[row, 3].Value = column.Example;
        }

        int guideNoteStartRow = BulkEnrolleeUploadSchema.Columns.Count + 5;
        guide.Cells[guideNoteStartRow, 1].Value =
            "Choose the HMO and Provider on the upload page. Do not add them as spreadsheet columns.";
        guide.Cells[guideNoteStartRow, 1, guideNoteStartRow, 3].Merge = true;
        guide.Cells[guideNoteStartRow + 1, 1].Value =
            "Row 2 is an example only. Replace it with real enrollee data or delete it before uploading.";
        guide.Cells[guideNoteStartRow + 1, 1, guideNoteStartRow + 1, 3].Merge = true;
        guide.Cells["A3:C3"].Style.Font.Bold = true;
        guide.Cells["A3:C3"].Style.Font.Color.SetColor(Color.White);
        guide.Cells["A3:C3"].Style.Fill.PatternType = OfficeOpenXml.Style.ExcelFillStyle.Solid;
        guide.Cells["A3:C3"].Style.Fill.BackgroundColor.SetColor(Color.FromArgb(254, 144, 49));
        guide.Cells[guide.Dimension.Address].AutoFitColumns();
        guide.Column(2).Width = Math.Max(guide.Column(2).Width, 60);
        guide.Cells.Style.WrapText = true;

        return File(
            package.GetAsByteArray(),
            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            "CTSHIP-Enrollee-Bulk-Upload-Template.xlsx");
    }

    // POST: Enrollee/BulkUpload
    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Roles = EnrolleeManageRoles)]
    public async Task<IActionResult> BulkUpload(IFormFile excelFile, int hmoId, int providerId)
    {
        if (excelFile == null || excelFile.Length == 0)
        {
            TempData["Error"] = "Please select an Excel file.";
            TempData["ExcelFileError"] = "Select an Excel file containing the enrollee records.";
            return RedirectToAction(nameof(BulkUpload));
        }

        if (!Path.GetExtension(excelFile.FileName).Equals(".xlsx", StringComparison.OrdinalIgnoreCase))
        {
            TempData["Error"] = "Only .xlsx files are allowed.";
            TempData["ExcelFileError"] = "Select an .xlsx file. Other file formats cannot be imported.";
            return RedirectToAction(nameof(BulkUpload));
        }

        ApplicationUser? currentUser = await _userManager.GetUserAsync(User);
        if (IsHmoEnrollmentScopedUser())
        {
            if (currentUser?.HmoId == null)
            {
                TempData["Error"] = "Your account is not linked to an HMO.";
                return RedirectToAction(nameof(BulkUpload));
            }

            hmoId = currentUser.HmoId.Value;
        }

        if (IsFacilityEnrollmentOfficer(currentUser) && providerId != currentUser!.ProviderId)
            return Forbid();

        Hmo? selectedHmo = await _context.Hmos
            .AsNoTracking()
            .FirstOrDefaultAsync(hmo => hmo.Id == hmoId);
        Provider? selectedProvider = await _context.Providers
            .AsNoTracking()
            .FirstOrDefaultAsync(provider =>
                provider.Id == providerId
                && provider.HmoId == hmoId
                && provider.IsActive);

        if (selectedHmo == null || selectedProvider == null)
        {
            TempData["Error"] = "Select a valid HMO and an active provider assigned to that HMO.";
            if (selectedHmo == null) TempData["HmoIdError"] = "Select a valid assigned HMO.";
            if (selectedProvider == null) TempData["ProviderIdError"] = "Select an active facility assigned to the selected HMO.";
            return RedirectToAction(nameof(BulkUpload));
        }

        List<Enrollee> enrollees = new();
        List<BulkEnrolleeUploadError> errors = new();
        int rowNumber = 2;
        string uploadStage = "reading the workbook";
        bool importSaved = false;

        try
        {
            using var stream = new MemoryStream();
            await excelFile.CopyToAsync(stream);
            stream.Position = 0;

            using var package = new ExcelPackage(stream);
            ExcelWorksheet? worksheet = package.Workbook.Worksheets.FirstOrDefault();
            if (worksheet?.Dimension == null)
            {
                TempData["Error"] = "The workbook does not contain any enrollee data.";
                TempData["ExcelFileError"] = "Add enrollee records to the template before uploading it.";
                return RedirectToAction(nameof(BulkUpload));
            }

            Dictionary<string, int> headerMap = new(StringComparer.OrdinalIgnoreCase);
            for (int column = 1; column <= worksheet.Dimension.End.Column; column++)
            {
                string normalized = BulkEnrolleeUploadSchema.NormalizeHeader(
                    worksheet.Cells[1, column].Text);
                if (!string.IsNullOrWhiteSpace(normalized) && !headerMap.ContainsKey(normalized))
                {
                    headerMap[normalized] = column;
                }
            }

            List<string> missingHeaders = BulkEnrolleeUploadSchema.RequiredHeaders
                .Where(header => !headerMap.ContainsKey(
                    BulkEnrolleeUploadSchema.NormalizeHeader(header)))
                .ToList();

            if (missingHeaders.Any())
            {
                TempData["Error"] =
                    "The Excel columns do not match the upload template. Missing required columns: "
                    + string.Join(", ", missingHeaders);
                TempData["BulkUploadErrors"] = JsonSerializer.Serialize(missingHeaders.Select(header =>
                    new BulkEnrolleeUploadError(1, header, null, $"Add the required {header} column to the header row.")));
                TempData["BulkUploadErrorCount"] = missingHeaders.Count;
                return RedirectToAction(nameof(BulkUpload));
            }

            int Column(string header) =>
                headerMap[BulkEnrolleeUploadSchema.NormalizeHeader(header)];

            bool HasColumn(string header) =>
                headerMap.ContainsKey(BulkEnrolleeUploadSchema.NormalizeHeader(header));

            string OptionalCellText(int row, string header) =>
                HasColumn(header) ? worksheet.Cells[row, Column(header)].Text.Trim() : string.Empty;

            void AddRowError(string header, string message) => errors.Add(new(
                rowNumber, header,
                HasColumn(header) ? worksheet.Cells[rowNumber, Column(header)].Address : null,
                message));

            static bool TryParseOptionalDateTime(ExcelRange cell, out DateTime? parsedDateTime)
            {
                parsedDateTime = null;

                if (cell.Value == null && string.IsNullOrWhiteSpace(cell.Text))
                {
                    return true;
                }

                if (cell.Value is DateTime dateTimeValue)
                {
                    parsedDateTime = dateTimeValue;
                    return true;
                }

                string text = cell.Text.Trim();
                if (string.IsNullOrWhiteSpace(text))
                {
                    return true;
                }

                if (cell.Value is double serialValue && TryFromExcelSerialDate(serialValue, out DateTime serialDateTime))
                {
                    parsedDateTime = serialDateTime;
                    return true;
                }

                if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double textSerialValue)
                    && TryFromExcelSerialDate(textSerialValue, out DateTime textSerialDateTime))
                {
                    parsedDateTime = textSerialDateTime;
                    return true;
                }

                string[] acceptedFormats =
                {
                    "dd/MM/yyyy", "d/M/yyyy", "yyyy-MM-dd", "MM/dd/yyyy", "M/d/yyyy",
                    "dd/MM/yyyy HH:mm", "d/M/yyyy H:mm", "yyyy-MM-dd HH:mm", "MM/dd/yyyy HH:mm", "M/d/yyyy H:mm",
                    "dd/MM/yyyy hh:mm tt", "d/M/yyyy h:mm tt", "yyyy-MM-ddTHH:mm:ss", "yyyy-MM-ddTHH:mm"
                };

                if (DateTime.TryParseExact(text, acceptedFormats, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out DateTime exactDateTime)
                    || DateTime.TryParse(text, CultureInfo.CurrentCulture, DateTimeStyles.AllowWhiteSpaces, out exactDateTime)
                    || DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out exactDateTime))
                {
                    parsedDateTime = exactDateTime;
                    return true;
                }

                return false;
            }

            static bool TryFromExcelSerialDate(double serialValue, out DateTime dateTime)
            {
                dateTime = default;
                if (serialValue < 1 || serialValue > 2958465)
                {
                    return false;
                }

                try
                {
                    dateTime = DateTime.FromOADate(serialValue);
                    return true;
                }
                catch (ArgumentException)
                {
                    return false;
                }
            }

            uploadStage = "checking existing enrollee records";
            HashSet<long> knownNins = await _context.Enrollees
                .AsNoTracking()
                .Where(enrollee => enrollee.NIN.HasValue)
                .Select(enrollee => enrollee.NIN!.Value)
                .ToHashSetAsync();
            HashSet<string> knownEnrollmentNumbers = new(
                (await _context.Enrollees
                    .AsNoTracking()
                    .Select(enrollee => enrollee.EnrollmentNumber)
                    .ToListAsync())
                .Where(number => !string.IsNullOrWhiteSpace(number)),
                StringComparer.OrdinalIgnoreCase);
            int nextSequence = await _context.Enrollees
                .AsNoTracking()
                .MaxAsync(enrollee => (int?)enrollee.Id) ?? 0;
            int providedEnrollmentNumberCount = 0;
            int generatedEnrollmentNumberCount = 0;

            Dictionary<string, string> validStates = new(StringComparer.OrdinalIgnoreCase)
            {
                ["Adamawa"] = "Adamawa",
                ["Bauchi"] = "Bauchi",
                ["Borno"] = "Borno",
                ["Gombe"] = "Gombe",
                ["Taraba"] = "Taraba",
                ["Yobe"] = "Yobe"
            };

            uploadStage = "validating enrollee rows";
            for (rowNumber = 2; rowNumber <= worksheet.Dimension.End.Row; rowNumber++)
            {
                try
                {
                    int rowErrorStart = errors.Count;
                    string fullName = worksheet.Cells[rowNumber, Column("FullName")].Text.Trim();
                    string genderValue = worksheet.Cells[rowNumber, Column("Gender")].Text.Trim();
                    ExcelRange dobCell = worksheet.Cells[rowNumber, Column("DateOfBirth")];
                    string phone = OptionalCellText(rowNumber, "Phone");
                    string ninValue = OptionalCellText(rowNumber, "NIN");
                    string stateValue = worksheet.Cells[rowNumber, Column("State")].Text.Trim();
                    string lga = worksheet.Cells[rowNumber, Column("LGA")].Text.Trim();
                    string ward = worksheet.Cells[rowNumber, Column("Ward")].Text.Trim();
                    string address = OptionalCellText(rowNumber, "Address");
                    string enrollmentNumber = worksheet.Cells[rowNumber, Column("EnrollmentNumber")].Text.Trim();
                    string vulnerabilityCategory = OptionalCellText(rowNumber, "VulnerabilityCategory");
                    string otherVulnerableCategory = OptionalCellText(rowNumber, "OtherVulnerableCategory");
                    DateTime dateRegistered = DateTime.Now;
                    if (HasColumn("DateRegistered"))
                    {
                        ExcelRange dateRegisteredCell = worksheet.Cells[rowNumber, Column("DateRegistered")];
                        if (!TryParseOptionalDateTime(dateRegisteredCell, out DateTime? providedDateRegistered))
                        {
                            AddRowError("DateRegistered", "Enter a valid date/time, or leave it blank to use the upload time.");
                        }

                        if (providedDateRegistered.HasValue)
                        {
                            dateRegistered = providedDateRegistered.Value;
                        }
                    }

                    if (new[] { enrollmentNumber, fullName, genderValue, phone, ninValue, stateValue, lga, ward }
                        .All(string.IsNullOrWhiteSpace)
                        && string.IsNullOrWhiteSpace(dobCell.Text))
                    {
                        continue;
                    }

                    string? gender = GenderClassification.Normalize(genderValue);
                    if (gender == null && !string.IsNullOrWhiteSpace(genderValue))
                    {
                        AddRowError("Gender", "Enter M, F, Male, or Female.");
                    }

                    DateTime dob;
                    if (dobCell.Value is DateTime excelDate)
                    {
                        dob = excelDate.Date;
                    }
                    else if (!DateTime.TryParseExact(
                        dobCell.Text.Trim(),
                        new[] { "dd/MM/yyyy", "d/M/yyyy", "yyyy-MM-dd" },
                        CultureInfo.InvariantCulture,
                        DateTimeStyles.None,
                        out dob))
                    {
                        AddRowError("DateOfBirth", "Enter a valid date of birth using dd/MM/yyyy, such as 18/04/1992.");
                    }

                    if (dob.Date >= DateTime.Today)
                    {
                        AddRowError("DateOfBirth", "Date of birth must be earlier than today.");
                    }

                    long? nin = null;
                    string ninDigits = ninValue.Trim();
                    if (!string.IsNullOrWhiteSpace(ninDigits))
                    {
                        if (ninDigits.Length != 11
                            || !ninDigits.All(char.IsDigit)
                            || !long.TryParse(ninDigits, out long parsedNin))
                        {
                            AddRowError("NIN", "Enter exactly 11 digits, or leave it blank if the NIN is unavailable.");
                        }
                        else
                        {
                            nin = parsedNin;
                        }
                    }

                    bool validState = validStates.TryGetValue(stateValue, out string? state);
                    if (!validState && !string.IsNullOrWhiteSpace(stateValue))
                    {
                        AddRowError("State", "Use Adamawa, Bauchi, Borno, Gombe, Taraba, or Yobe.");
                    }

                    if (validState && !string.IsNullOrWhiteSpace(lga) && !NorthEastLocationData.IsValidLga(state!, lga))
                    {
                        AddRowError("LGA", $"LGA '{lga}' does not belong to {state}. Select an LGA in that state.");
                    }

                    var vulnerability = BulkEnrolleeUploadSchema.MergeVulnerabilityCategories(
                        vulnerabilityCategory, otherVulnerableCategory);
                    if (nin.HasValue && knownNins.Contains(nin.Value))
                    {
                        AddRowError("NIN", $"NIN {ninDigits} already exists or is repeated in this file. Check the number before uploading.");
                    }

                    bool hasProvidedEnrollmentNumber = !string.IsNullOrWhiteSpace(enrollmentNumber);
                    if (hasProvidedEnrollmentNumber && knownEnrollmentNumbers.Contains(enrollmentNumber))
                    {
                        AddRowError("EnrollmentNumber", $"Enrollment number {enrollmentNumber} already exists or is repeated in this file.");
                    }

                    Enrollee enrollee = new()
                    {
                        FullName = fullName,
                        EnrollmentNumber = hasProvidedEnrollmentNumber ? enrollmentNumber : "GENERATED",
                        Gender = gender ?? genderValue,
                        DateOfBirth = dob,
                        Phone = string.IsNullOrWhiteSpace(phone) ? null : phone,
                        State = state ?? stateValue,
                        LGA = lga,
                        Ward = ward,
                        Address = address,
                        HmoId = hmoId,
                        ProviderId = providerId,
                        NIN = nin,
                        Status = "Active",
                        IsPregnant = vulnerability.IsPregnant,
                        HasDisability = vulnerability.HasDisability,
                        IsIdp = vulnerability.IsIdp,
                        OtherVulnerableCategory = vulnerability.OtherCategory,
                        IsActive = true,
                        DateRegistered = dateRegistered,
                        RegisteredBy = User.Identity?.Name ?? "Bulk Upload"
                    };
                    List<ValidationResult> validationResults = new();
                    Validator.TryValidateObject(enrollee, new ValidationContext(enrollee), validationResults, true);
                    foreach (ValidationResult result in validationResults)
                    {
                        foreach (string field in result.MemberNames)
                        {
                            AddRowError(field == nameof(Enrollee.OtherVulnerableCategory)
                                && !string.IsNullOrWhiteSpace(vulnerabilityCategory)
                                    ? "VulnerabilityCategory" : field,
                                result.ErrorMessage ?? "Check this value.");
                        }
                    }
                    if (errors.Count > rowErrorStart) continue;

                    if (!hasProvidedEnrollmentNumber)
                    {
                        do
                        {
                            nextSequence++;
                            enrollmentNumber =
                                $"CTH-{DateTime.Now:yyyy}-{GetStateCode(enrollee.State)}-{nextSequence:D6}";
                        }
                        while (knownEnrollmentNumbers.Contains(enrollmentNumber));
                    }

                    if (nin.HasValue)
                    {
                        knownNins.Add(nin.Value);
                    }
                    knownEnrollmentNumbers.Add(enrollmentNumber);

                    enrollee.EnrollmentNumber = enrollmentNumber;

                    if (hasProvidedEnrollmentNumber)
                    {
                        providedEnrollmentNumberCount++;
                    }
                    else
                    {
                        generatedEnrollmentNumberCount++;
                    }

                    enrollees.Add(enrollee);
                }
                catch (Exception)
                {
                    AddRowError("Row", "This row could not be read. Check its values and try again.");
                }
            }

            if (errors.Any())
            {
                TempData["Error"] =
                    $"No enrollees were imported. Fix {errors.Count} issue(s) across {errors.Select(error => error.Row).Distinct().Count()} row(s), then upload again.";
                TempData["BulkUploadErrors"] = JsonSerializer.Serialize(errors.Take(50));
                TempData["BulkUploadErrorCount"] = errors.Count;
            }
            else if (!enrollees.Any())
            {
                TempData["Error"] = "No enrollee rows were found in the workbook.";
            }
            else
            {
                _context.Enrollees.AddRange(enrollees);
                uploadStage = "saving enrollee records";
                await _context.SaveChangesAsync();
                importSaved = true;
                uploadStage = "recording the upload audit";
                await _auditService.LogAsync(
                    "Enrollee.BulkUploaded",
                    AuditActor.Format(currentUser, User.Identity?.Name),
                    selectedProvider.Name,
                    AuditActor.Details(
                        $"Imported:{enrollees.Count}",
                        $"PreservedEnrollmentNumbers:{providedEnrollmentNumberCount}",
                        $"GeneratedEnrollmentNumbers:{generatedEnrollmentNumberCount}",
                        $"HMO:{selectedHmo.Name}",
                        $"Provider:{selectedProvider.Name}",
                        $"File:{excelFile.FileName}"),
                    HttpContext.RequestAborted);
                TempData["Success"] =
                    $"{enrollees.Count} enrollees uploaded successfully! "
                    + $"{providedEnrollmentNumberCount} existing enrolment number(s) preserved; "
                    + $"{generatedEnrollmentNumberCount} new number(s) generated.";
                return RedirectAfterEnrollmentChange();

            }
        }
        catch (Exception ex)
        {
            HttpContext.RequestServices.GetService<ILogger<EnrolleesController>>()?
                .LogError(ex, "Bulk enrollee upload failed while {UploadStage}. Reference: {Reference}",
                    uploadStage, HttpContext.TraceIdentifier);
            if (importSaved)
            {
                TempData["Success"] = $"{enrollees.Count} enrollees were imported, but the upload audit could not be recorded. Do not upload these records again. Contact support with reference {HttpContext.TraceIdentifier}.";
                return RedirectAfterEnrollmentChange();
            }

            TempData["Error"] = uploadStage == "reading the workbook"
                ? "The Excel workbook could not be opened. Save it as a valid .xlsx workbook and try again."
                : $"The upload failed while {uploadStage}. Contact support with reference {HttpContext.TraceIdentifier}.";
            TempData["ErrorDetails"] = "No enrollees were imported. The server log contains the underlying error.";
        }

        return RedirectToAction(nameof(BulkUpload));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Roles = "CTSHIPAdmin,HMO")]
    public async Task<IActionResult> DeleteSelected(
        int[] ids, string search = "", string status = "", string state = "", string hmo = "", int page = 1, int? facility = null)
    {
        if (!ModelState.IsValid)
        {
            return BadRequest();
        }

        ApplicationUser? currentUser = await _userManager.GetUserAsync(User);
        if (currentUser == null)
        {
            return Forbid();
        }

        IQueryable<Enrollee> scope = _context.Enrollees;
        if (User.IsInRole("HMO"))
        {
            if (!currentUser.HmoId.HasValue)
            {
                return Forbid();
            }

            scope = scope.Where(e => e.HmoId == currentUser.HmoId.Value);
        }

        var result = await EnrolleeBulkDeletion.DeleteAsync(
            _context, scope, ids, _auditService, AuditActor.Format(currentUser, User.Identity?.Name),
            HttpContext.RequestAborted);
        TempData[result.Succeeded ? "Success" : "Error"] = result.Message;
        return RedirectToAction(nameof(Index), new { search, status, state, hmo, page, facility });
    }

    private IQueryable<Enrollee> EnrolleesForDeletion(ApplicationUser? currentUser)
    {
        if (!User.IsInRole("HMO"))
        {
            return _context.Enrollees;
        }

        int? hmoId = currentUser?.HmoId;
        return _context.Enrollees.Where(e => hmoId.HasValue && e.HmoId == hmoId);
    }

    // DELETE GET — SHOW CONFIRMATION
    [Authorize(Roles = "CTSHIPAdmin, HMO")]
    public async Task<IActionResult> Delete(int id)
    {
        var currentUser = await _userManager.GetUserAsync(User);
        var enrollee = await EnrolleesForDeletion(currentUser)
            .Include(e => e.Encounters)
            .Include(e => e.Claims)
            .FirstOrDefaultAsync(e => e.Id == id);

        if (enrollee == null)
        {
            TempData["Error"] = "Enrollee not found.";
            return RedirectToAction(nameof(Index));
        }

        // CHECK FOR DEPENDENCIES
        ViewBag.HasEncounters = enrollee.Encounters?.Any() == true;
        ViewBag.HasClaims = enrollee.Claims?.Any() == true;
        ViewBag.CanDelete = !ViewBag.HasEncounters && !ViewBag.HasClaims;

        return View(enrollee);
    }

    // DELETE POST — SAFE & CONFIRMED
    [HttpPost, ActionName("Delete")]
    [ValidateAntiForgeryToken]
    [Authorize(Roles = "CTSHIPAdmin, HMO")]
    public async Task<IActionResult> DeleteConfirmed(int id)
    {
        ApplicationUser? currentUser = await _userManager.GetUserAsync(User);
        var enrollee = await EnrolleesForDeletion(currentUser)
            .Include(e => e.Encounters)
            .Include(e => e.Claims)
            .FirstOrDefaultAsync(e => e.Id == id);

        if (enrollee == null)
        {
            TempData["Error"] = "Enrollee not found.";
            return RedirectToAction(nameof(Index));
        }

        // FINAL SAFETY CHECK — PREVENT ORPHAN RECORDS
        if (enrollee.Encounters?.Any() == true || enrollee.Claims?.Any() == true)
        {
            TempData["Error"] = "Cannot delete enrollee with existing encounters or claims. Delete those first.";
            return RedirectToAction(nameof(Delete), new { id });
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

            await _auditService.LogAsync(
                "Enrollee.Deleted",
                AuditActor.Format(currentUser, User.Identity?.Name),
                enrollee.EnrollmentNumber,
                AuditActor.Details(
                    $"Name:{enrollee.FullName}",
                    $"HMO:{enrollee.HmoId}",
                    $"Provider:{enrollee.ProviderId}"),
                HttpContext.RequestAborted);

            TempData["Success"] = $"Enrollee {enrollee.FullName} ({enrollee.EnrollmentNumber}) deleted permanently.";
        }
        catch (Exception)
        {
            TempData["Error"] = "Failed to delete enrollee. Please try again.";
        }

        return RedirectToAction(nameof(Index));
    }

    [Authorize(Roles = EnrolleeDashboardRoles)]
    public async Task<IActionResult> Dashboard(
    string search = "",
    string status = "All",
    string state = "All",
    int page = 1,
    int pageSize = 20)
    {
        var currentUser = await _userManager.GetUserAsync(User);
        if (currentUser?.HmoId == null)
        {
            TempData["Error"] = "Your account is not linked to any HMO.";
            return RedirectToAction("Index", "Home");
        }

        int currentHmoId = currentUser.HmoId.Value;
        int? dashboardProviderId = IsFacilityEnrollmentOfficer(currentUser) ? currentUser.ProviderId : null;

        var query = _context.Enrollees
            .Include(e => e.Hmo)
            .Where(e => e.HmoId == currentHmoId);

        if (IsFacilityEnrollmentOfficer(currentUser))
            query = query.Where(e => e.ProviderId == currentUser.ProviderId);

        // SEARCH — USE EF.Functions.Like() FOR CASE-INSENSITIVE SEARCH
        if (!string.IsNullOrWhiteSpace(search))
        {
            var s = $"%{search.Trim()}%";
            query = query.Where(e =>
                EF.Functions.Like(e.FullName, s) ||
                EF.Functions.Like(e.EnrollmentNumber, s) ||
                EF.Functions.Like(e.Phone ?? "", s));
        }

        // FILTER BY STATUS (IsActive boolean)
        if (status == "Active")
            query = query.Where(e => e.Status == "Active");
        else if (status == "Inactive")
            query = query.Where(e => e.Status != "Active");

        // FILTER BY STATE
        if (state != "All" && !string.IsNullOrEmpty(state))
            query = query.Where(e => e.State == state);

        // TOTAL COUNT
        var totalItems = await query.CountAsync();

        // PAGINATION
        var enrollees = await query
            .OrderByDescending(e => e.DateRegistered)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync();

        // VIEW DATA
        ViewBag.HmoName = await _context.Hmos
            .Where(h => h.Id == currentHmoId)
            .Select(h => h.Name)
            .FirstOrDefaultAsync() ?? "Your HMO";
        ViewBag.TotalEnrollees = totalItems;
        ViewBag.ActiveEnrollees = await _context.Enrollees
            .CountAsync(e => e.HmoId == currentHmoId && e.Status == "Active"
                && (!dashboardProviderId.HasValue || e.ProviderId == dashboardProviderId));
        ViewData["IndicatorScope"] = new CTSHIPDashboard.Services.IndicatorScope(HmoId: currentHmoId, ProviderId: dashboardProviderId);
        var dashboardVisits = _context.VisitMetrics.Where(e => e.HmoId == currentHmoId && (!dashboardProviderId.HasValue || e.ProviderId == dashboardProviderId));
        ViewBag.TotalEncounters = await dashboardVisits.CountAsync();
        ViewBag.TotalVisits = await dashboardVisits.Select(e => new { e.EnrolleeId, e.VisitDate.Date }).Distinct().CountAsync();
        ViewBag.TotalClaims = await _context.Claims
            .CountAsync(e => e.HmoId == currentHmoId
                && (!dashboardProviderId.HasValue || (e.Enrollee != null && e.Enrollee.ProviderId == dashboardProviderId)));

        ViewBag.Search = search;
        ViewBag.Status = status;
        ViewBag.State = state;
        ViewBag.CurrentPage = page > 0 ? page : 1;
        ViewBag.TotalPages = (int)Math.Ceiling(totalItems / (double)pageSize);

        return View(enrollees);
    }
}








