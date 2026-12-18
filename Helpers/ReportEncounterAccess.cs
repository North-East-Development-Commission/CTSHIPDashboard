using System.Security.Claims;
using CTSHIPDashboard.Data;
using CTSHIPDashboard.Models;
using CTSHIPDashboard.Services;
using Microsoft.EntityFrameworkCore;

namespace CTSHIPDashboard.Helpers;

public static class ReportEncounterAccess
{
    public const string Managers = "Admin,CTSHIPAdmin,HMO";
    public const string Readers = Managers + ",NEDCAdmin,NHIA,IHSA,Monitoring,StateOffice,SSHIA,Provider,ReferralPro,HmoEnrollmentOfficer,Reviewer,Finance";

    public static bool CanManage(ClaimsPrincipal user) =>
        user.IsInRole("Admin") || user.IsInRole("CTSHIPAdmin") || user.IsInRole("HMO");

    public static async Task<IndicatorScope?> ResolveAsync(ApplicationDbContext db, ClaimsPrincipal user, ApplicationUser? account)
    {
        if (account == null || account.IsDeleted) return null;
        if (user.IsInRole("Admin") || user.IsInRole("CTSHIPAdmin")) return new();
        if (user.IsInRole("HMO"))
            return account.HmoId is > 0 ? new(HmoId: account.HmoId) : null;
        if (user.IsInRole("Provider") || user.IsInRole("ReferralPro"))
        {
            if (account.ProviderId is > 0) return new(ProviderId: account.ProviderId);
            if (!user.IsInRole("ReferralPro") || string.IsNullOrWhiteSpace(account.Email)) return null;
            var email = account.Email.Trim().ToUpperInvariant();
            var hospitals = db.ReferralHospitals.Where(h => h.IsActive && h.Email != null && h.Email.ToUpper() == email);
            var ids = await db.Providers.Where(p => p.IsActive && hospitals.Any(h =>
                    (p.Email != "" && p.Email.ToUpper() == email) || p.Name == h.Name))
                .Select(p => p.Id).Take(2).ToListAsync();
            return ids.Count == 1 ? new(ProviderId: ids[0]) : null;
        }
        if (user.IsInRole("HmoEnrollmentOfficer") || user.IsInRole("Reviewer"))
            return account.HmoId is > 0 ? new(HmoId: account.HmoId, ProviderId: account.ProviderId) : null;
        if (user.IsInRole("StateOffice") || user.IsInRole("SSHIA"))
            return string.IsNullOrWhiteSpace(account.State) ? null : new(State: account.State.Trim());
        if (user.IsInRole("NEDCAdmin") || user.IsInRole("NHIA") || user.IsInRole("IHSA") || user.IsInRole("Monitoring"))
            return new();
        if (user.IsInRole("Finance"))
        {
            if (account.HmoId is > 0 || account.ProviderId is > 0)
                return new(HmoId: account.HmoId, ProviderId: account.ProviderId);
            if (!string.IsNullOrWhiteSpace(account.State)) return new(State: account.State.Trim());
        }
        return null;
    }
}
