using CTSHIPDashboard.Data;
using CTSHIPDashboard.Enums;
using CTSHIPDashboard.Helpers;
using CTSHIPDashboard.Models;
using CTSHIPDashboard.Models.Enums;
using Microsoft.EntityFrameworkCore;
using System.Globalization;
using System.Text.RegularExpressions;

namespace CTSHIPDashboard.Services;

public record IndicatorScope(string? State = null, string? Lga = null, int? HmoId = null, int? ProviderId = null);
public record IndicatorRow(string Name, string Value, string? Detail = null);
public record FacilityIndicators(DateTime Start, DateTime End, string Month,
    Dictionary<string, List<IndicatorRow>> Groups);

public static class FacilityIndicatorService
{
    public static (DateTime Start, DateTime End, string Month) Period(string? month)
    {
        if (DateTime.TryParseExact(month, "yyyy-MM", CultureInfo.InvariantCulture, DateTimeStyles.None, out var first)
            && first.Year is >= 1900 and < 9999)
            return (first, first.AddMonths(1), month!);
        var today = CtshipClock.Today;
        return (today.AddDays(-29), today.AddDays(1), "");
    }

    public static async Task<FacilityIndicators> BuildAsync(ApplicationDbContext db, IndicatorScope scope,
        string? month, int satisfactionThreshold, CancellationToken ct)
    {
        var (start, end, selected) = Period(month);
        var (state, lga, hmo, provider) = scope;
        var people = db.Enrollees.AsNoTracking();
        var facilities = db.Providers.AsNoTracking();
        var visits = db.VisitMetrics.Where(v => v.VisitDate >= start && v.VisitDate < end);
        var complaints = db.Complaints.Where(c => c.DateReceived >= start && c.DateReceived < end);
        var payments = db.CapitationPayments.Where(p => p.PaymentStatus == "Paid"
            && (p.ProviderPaymentReceivedDate ?? p.ReportingMonth) >= start
            && (p.ProviderPaymentReceivedDate ?? p.ReportingMonth) < end);
        var feedback = db.Feedbacks.Where(f => f.SatisfactionScore >= 1 && f.SatisfactionScore <= 10);
        // Referral timestamps are UTC. The reporting window is in West Africa time.
        var utcStart = start.AddHours(-1);
        var utcEnd = end.AddHours(-1);
        var referrals = db.Referrals.Where(r => !r.IsDeleted && r.Status != ReferralStatus.Draft
            && r.CreatedAt >= utcStart && r.CreatedAt < utcEnd);
        if (!string.IsNullOrWhiteSpace(state))
        {
            people = people.Where(e => e.State == state);
            visits = visits.Where(e => e.State == state);
            facilities = facilities.Where(p => p.State == state);
            complaints = complaints.Where(c => c.State == state);
            if (!string.IsNullOrWhiteSpace(lga))
            {
                people = people.Where(e => e.LGA == lga);
                visits = visits.Where(e => e.LGA == lga);
                facilities = facilities.Where(p => p.LGA == lga);
                complaints = complaints.Where(c => c.Lga == lga);
            }
        }
        if (hmo.HasValue)
        {
            people = people.Where(e => e.HmoId == hmo);
            visits = visits.Where(e => e.HmoId == hmo);
            facilities = facilities.Where(p => p.HmoId == hmo);
            complaints = complaints.Where(c => c.HmoId == hmo);
            payments = payments.Where(p => p.HmoId == hmo);
            referrals = referrals.Where(r => db.Hmos.Any(h => h.Id == hmo &&
                ((h.RegistrationNumber != "" && r.HmoCode == h.RegistrationNumber)
                || ((r.HmoCode == null || r.HmoCode == "") && r.HmoName == h.Name))));
        }
        if (provider.HasValue)
        {
            people = people.Where(e => e.ProviderId == provider);
            visits = visits.Where(e => e.ProviderId == provider);
            facilities = facilities.Where(p => p.Id == provider);
            complaints = complaints.Where(c => c.ProviderId == provider);
        }
        if (provider.HasValue || !string.IsNullOrWhiteSpace(state))
            referrals = referrals.Where(r => facilities.Any(p => r.FromProviderId == p.Id.ToString()
                || (p.Code != "" && r.FromProviderId == p.Code)
                || ((r.FromProviderId == null || r.FromProviderId == "") && r.FromProviderName == p.Name)));

        var population = await people.Select(e => new { e.Status, e.Gender, e.IsPregnant, e.HasDisability,
            e.IsIdp, e.DateOfBirth, e.OtherVulnerableCategory }).ToListAsync(ct);
        int total = population.Count;
        int active = population.Count(e => string.Equals(e.Status, "Active", StringComparison.OrdinalIgnoreCase));
        int target = hmo.HasValue || provider.HasValue || !string.IsNullOrWhiteSpace(lga) ? 0 :
            await MonitoringIndicatorService.GetEnrollmentTargetAsync(db,
                string.IsNullOrWhiteSpace(state) ? MonitoringIndicatorService.CtsTargetScope : state, ct);
        var today = CtshipClock.Today;
        int pregnant = population.Count(e => GenderClassification.IsFemale(e.Gender)
            && VulnerabilityClassification.IsPregnant(e.IsPregnant, e.OtherVulnerableCategory));
        int children = population.Count(e => e.DateOfBirth > today.AddYears(-5) && e.DateOfBirth <= today);
        int disability = population.Count(e => VulnerabilityClassification.HasDisability(e.HasDisability, e.OtherVulnerableCategory));
        int elderly = population.Count(e => e.DateOfBirth != default && e.DateOfBirth <= today.AddYears(-60));
        int other = population.Count(e => e.IsIdp || (VulnerabilityClassification.HasCategory(e.OtherVulnerableCategory)
            && !VulnerabilityClassification.HasDisability(false, e.OtherVulnerableCategory)
            && !VulnerabilityClassification.IsPregnant(false, e.OtherVulnerableCategory)));

        var facts = await visits.Select(v => new { v.Id, v.EnrolleeId, Day = v.VisitDate.Date,
            v.Diagnosis, v.ServiceSetting }).ToListAsync(ct);
        int users = facts.Select(v => v.EnrolleeId).Distinct().Count();
        int days = facts.Select(v => (v.EnrolleeId, v.Day)).Distinct().Count();
        var services = await db.ServicesFor(visits).Select(s => new { s.EncounterId, s.ServiceName }).ToListAsync(ct);
        var counts = ClassifyServices(services.Select(s => (s.EncounterId, s.ServiceName)),
            facts.Select(v => (v.Id, v.ServiceSetting)));
        int preventive = new[] { "ANC", "PNC", "Routine immunization", "Family planning", "Health promotion" }
            .Sum(key => counts[key]);
        var illnesses = ClassifyIllnesses(facts.Select(f => f.Diagnosis));
        var statuses = await referrals.Select(r => r.Status).ToListAsync(ct);
        int completed = statuses.Count(s => s is ReferralStatus.Audited or ReferralStatus.Closed);
        var facilityIds = facilities.Select(p => p.Id);
        var paidRows = await payments.Where(p => facilityIds.Contains(p.ProviderId))
            .Select(p => new { p.ActualPaymentMade, p.EnrolleeCount, p.CapitationPerEnrollee }).ToListAsync(ct);
        decimal paid = paidRows.Sum(p => p.ActualPaymentMade > 0 ? p.ActualPaymentMade : p.EnrolleeCount * p.CapitationPerEnrollee);
        var issues = await ComplaintMetricsService.BuildAsync(complaints, ct);
        var peopleIds = people.Select(e => e.Id);
        int deaths = await db.DeathRegisters.Where(d => !d.IsDeleted && d.Status == DeathRegisterStatus.Audited
            && d.DateOfDeath >= start && d.DateOfDeath < end && d.EnrolleeId.HasValue
            && people.Any(e => e.Id == d.EnrolleeId.Value && e.Status == "Active"))
            .Select(d => d.EnrolleeId).Distinct().CountAsync(ct);
        var scores = await feedback.Where(f => peopleIds.Contains(f.EnrolleeId) && facilityIds.Contains(f.ProviderId))
            .GroupBy(f => f.EnrolleeId).Select(g => g.Average(f => f.SatisfactionScore)).ToListAsync(ct);
        int satisfied = scores.Count(s => s >= satisfactionThreshold);

        static string Rate(int n, int d) => d == 0 ? "—" : $"{100m * n / d:N2}%";
        static IndicatorRow Count(string label, int n) => new(label, n.ToString("N0"));
        IndicatorRow Share(string label, int n) => new(label, n.ToString("N0"), Rate(n, total));
        var groups = new Dictionary<string, List<IndicatorRow>>
        {
            ["Enrolment and coverage · current"] = [
                new("Target enrollees", target > 0 ? target.ToString("N0") : "—"),
                Count("Enrolled beneficiaries", total), Count("Active enrollees", active),
                new("Coverage", Rate(active, target), "Active / target"),
                new("Active enrollee rate", Rate(active, total), "Active / enrolled"),
                Share("Males enrolled", population.Count(e => GenderClassification.IsMale(e.Gender))),
                Share("Females enrolled", population.Count(e => GenderClassification.IsFemale(e.Gender)))],
            ["Vulnerable groups · current"] = [
                Share("Pregnant women", pregnant), Share("Children under 5", children),
                Share("People with disabilities", disability), Share("Elderly (60+)", elderly),
                Share("Other, including IDPs", other),
                new("Group percentage sum", Rate(pregnant + children + disability + elderly + other, total), "Groups may overlap")],
            ["Healthcare access"] = [
                Count("Unique enrollees accessing care", users), Count("Enrollee visits", days),
                Count("Service encounters", facts.Count), new("Enrollees accessing care", Rate(users, active), "Care users / active"),
                new("Enrollee visit rate", Rate(days, users), "Visits / care users"),
                new("Service utilization rate", Rate(facts.Count, users), "Encounters / care users")],
            ["Services provided"] = counts.Select(x => Count(x.Key, x.Value)).ToList(),
            ["Common illnesses"] = [.. illnesses.Select(x => Count(x.Key, x.Value)), Count("Total common illnesses", illnesses.Values.Sum())],
            ["Preventive services"] = [Count("Total preventive services", preventive),
                new("Preventive care rate", Rate(preventive, active), "Preventive services / active")],
            ["Referral management"] = [Count("Referrals made", statuses.Count), Count("Completed referrals", completed),
                new("Referral rate", Rate(statuses.Count, days), "Referrals / visits"),
                new("Completion rate", Rate(completed, statuses.Count), "Completed / referrals")],
            ["Provider payments"] = [new("Capitation paid", $"₦{paid:N2}"),
                new("Capitation per encounter", facts.Count == 0 ? "—" : $"₦{paid / facts.Count:N2}")],
            ["Complaints"] = [Count("Complaints received", issues.TotalComplaints), Count("Complaints resolved", issues.ResolvedComplaints),
                new("Resolution rate", Rate(issues.ResolvedComplaints, issues.TotalComplaints))],
            ["Beneficiary satisfaction · all time"] = [Count("Respondents surveyed", scores.Count),
                new("Satisfied respondents", satisfied.ToString("N0"), $"Average score ≥ {satisfactionThreshold}/10"),
                new("Satisfaction score", Rate(satisfied, scores.Count), "Satisfied / respondents")],
            ["Mortality"] = [Count("Audited deaths among active enrollees", deaths),
                new("Crude mortality rate", Rate(deaths, active), "Deaths / active enrollees")]
        };
        return new(start, end, selected, groups);
    }

    // A visit may receive multiple types of care, but contributes once to each type.
    internal static Dictionary<string, int> ClassifyServices(IEnumerable<(int Id, string Name)> services,
        IEnumerable<(int Id, string Name)> settings)
    {
        var categories = new Dictionary<string, string[]>
        {
            ["OPD"] = ["opd", "outpatient", "outpatient department", "general outpatient consultation"],
            ["Admissions"] = ["inpatient", "admission", "admissions", "ipd"],
            ["ANC"] = ["anc", "antenatal", "antenatal care", "antenatal care (anc)"],
            ["PNC"] = ["pnc", "postnatal", "postnatal care", "postnatal care (pnc)"],
            ["Deliveries"] = ["delivery", "deliveries", "normal delivery", "vaginal delivery", "caesarean section"],
            ["Child health services"] = ["child health", "child health services", "child welfare", "imci",
                "integrated management of childhood illnesses (imci)", "growth monitoring", "immediate newborn care",
                "observation for uncomplicated childhood illnesses", "monitoring of children requiring short-term care"],
            ["Routine immunization"] = ["routine immunization", "routine immunisation", "immunization", "immunisation"],
            ["Family planning"] = ["family planning", "family planning services", "fp"],
            ["Health promotion"] = ["health promotion", "health promotion and education", "health education",
                "environmental health education", "health education on ncd prevention"],
            ["Nutrition services"] = ["nutrition", "nutrition services", "nutrition assessment", "nutrition counselling",
                "nutrition counseling", "vitamin a supplementation"],
            ["Lab tests and diagnostics"] = ["laboratory services", "laboratory", "lab", "lab tests", "diagnostics",
                "lab tests & diagnostics", "lab tests and diagnostics", "urinalysis", "malaria rapid diagnostic test (rdt)",
                "pregnancy test", "blood glucose testing", "hemoglobin estimation", "hiv rapid testing"],
            ["Emergency services"] = ["emergency", "emergency services", "emergency care", "emergency first aid and stabilization", "first aid and emergency care",
                "stabilization of emergencies before referral", "management of uncomplicated emergencies"]
        };
        var names = categories.SelectMany(c => c.Value.Select(alias => (alias, c.Key)))
            .ToDictionary(x => x.alias, x => x.Key, StringComparer.OrdinalIgnoreCase);
        var ids = categories.Keys.ToDictionary(k => k, _ => new HashSet<int>());
        foreach (var (id, name) in services.Concat(settings))
            if (names.TryGetValue(name.Trim(), out var category)) ids[category].Add(id);
        return ids.ToDictionary(x => x.Key, x => x.Value.Count);
    }

    internal static Dictionary<string, int> ClassifyIllnesses(IEnumerable<string?> diagnoses)
    {
        var patterns = new Dictionary<string, string>
        {
            ["Malaria"] = @"\b(malaria|b5[0-4])\b",
            ["Respiratory infections"] = @"\b(respiratory (tract )?infections?|pneumonia|urti|lrti|ari|bronchitis|j0[0-6]|j1[2-8]|j2[0-2])\b",
            ["Diarrhoeal diseases"] = @"\b(diarrh(o?ea)(l)?|gastroenteritis|a09)\b",
            ["Minor injuries / other"] = @"\b(injur(y|ies)|trauma|laceration|abrasion|sprain)\b|^other$"
        };
        var counts = patterns.Keys.ToDictionary(k => k, _ => 0);
        foreach (string? diagnosis in diagnoses)
        {
            if (string.IsNullOrWhiteSpace(diagnosis)) continue;
            foreach (var (category, pattern) in patterns)
                if (Regex.IsMatch(diagnosis.Trim(), pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
                    counts[category]++;
        }
        return counts;
    }
}
