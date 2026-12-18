using CTSHIPDashboard.Data;
using CTSHIPDashboard.Models;
using Microsoft.EntityFrameworkCore;

namespace CTSHIPDashboard.Helpers;

// Match only registered names/codes. Never choose the first of several possible providers.
internal sealed class ReportFacilityDirectory
{
    private readonly Dictionary<int, Provider> providers;
    private readonly ILookup<string, Provider> byName;
    private readonly ILookup<string, Provider> byCode;
    private readonly ILookup<string, int> hmoNames;
    private readonly ILookup<string, int> hmoCodes;
    private static string Key(string value) => string.Join(" ", value.Split((char[]?)null,
        StringSplitOptions.RemoveEmptyEntries)).ToUpperInvariant();

    private ReportFacilityDirectory(List<Provider> facilities, List<Hmo> hmos)
    {
        providers = facilities.ToDictionary(p => p.Id);
        byName = facilities.ToLookup(p => Key(p.Name));
        byCode = facilities.Where(p => !string.IsNullOrWhiteSpace(p.Code)).ToLookup(p => Key(p.Code));
        hmoNames = hmos.ToLookup(h => Key(h.Name), h => h.Id);
        hmoCodes = hmos.Where(h => !string.IsNullOrWhiteSpace(h.RegistrationNumber))
            .ToLookup(h => Key(h.RegistrationNumber), h => h.Id);
    }

    public static async Task<ReportFacilityDirectory> LoadAsync(ApplicationDbContext db, int hmoId,
        int providerId, CancellationToken ct)
    {
        var facilities = await db.Providers.AsNoTracking()
            .Where(p => p.IsActive && (hmoId == 0 || p.HmoId == hmoId) && (providerId == 0 || p.Id == providerId))
            .ToListAsync(ct);
        var hmos = await db.Hmos.AsNoTracking().Where(h => hmoId == 0 || h.Id == hmoId).ToListAsync(ct);
        return new(facilities, hmos);
    }

    public Provider? Resolve(int providerId, string? hmoName, string? hmoCode, string? name, string? code,
        string? state, bool secondary, out string error)
    {
        error = "Supply a facility name or code, or select a facility on the upload page.";
        IEnumerable<Provider> matches;
        if (providerId > 0 && providers.TryGetValue(providerId, out var selected)) matches = [selected];
        else if (code != null) matches = byCode[Key(code)];
        else if (name != null) matches = byName[Key(name)];
        else return null;

        if (hmoName != null || hmoCode != null)
        {
            var ids = hmoName != null ? hmoNames[Key(hmoName)] : hmoCodes[Key(hmoCode!)];
            if (hmoName != null && hmoCode != null) ids = ids.Intersect(hmoCodes[Key(hmoCode)]);
            var allowed = ids.ToArray();
            error = "HMO name or code does not match an available HMO.";
            if (allowed.Length == 0) return null;
            matches = matches.Where(p => allowed.Contains(p.HmoId));
        }
        if (name != null) matches = matches.Where(p => Key(p.Name) == Key(name));
        if (code != null) matches = matches.Where(p => Key(p.Code ?? "") == Key(code));
        if (state != null) matches = matches.Where(p => Key(p.State) == Key(state));
        var options = matches.Where(p => secondary ? ProviderClaimAccessHelper.CanUseClaims(p.Level)
            : string.Equals(p.Level, "Primary", StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
        error = options.Length > 1
            ? "Several facilities match. Supply the HMO and facility codes."
            : "Check the facility name, code, HMO, state and encounter level.";
        return options.Length == 1 ? options[0] : null;
    }
}
