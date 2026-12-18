using CTSHIPDashboard.Data;
using CTSHIPDashboard.Models;
using CTSHIPDashboard.Services;

internal static class FacilityIndicatorChecks
{
    public static async Task RunAsync(ApplicationDbContext db, Action<bool, string> check)
    {
        var month = new DateTime(2026, 8, 1);
        var facility = new Provider { Id = 901, Level = "Primary", HmoId = 1, IsActive = true, Name = "Indicator fixture",
            State = "Borno", LGA = "Kaga", Phone = "", Email = "" };
        db.Providers.Add(facility);
        var people = Enumerable.Range(0, 184).Select(i => new Enrollee
        {
            EnrollmentNumber = $"KPI-{i}", FullName = $"Example {i}", HmoId = 1, ProviderId = facility.Id,
            Gender = i < 37 ? "Male" : "Female", DateOfBirth = new DateTime(1995, 1, 1),
            State = "Borno", LGA = "Kaga", Ward = "Test", Status = "Active"
        }).ToArray();
        db.Enrollees.AddRange(people);
        await db.SaveChangesAsync();
        for (int i = 0; i < 246; i++)
        {
            var person = people[i % 159];
            var report = new ReportEncounter
            {
                HmoId = 1, ProviderId = facility.Id, State = facility.State, LGA = facility.LGA,
                EnrollmentNumber = person.EnrollmentNumber, EnrolleeId = person.Id,
                VisitDate = month.AddDays(i >= 159 && i < 214 ? 1 : 0).AddMinutes(i),
                ServiceSetting = i < 110 ? "Outpatient" : i < 138 ? "Inpatient" : null,
                Diagnosis = i < 126 ? "Uncomplicated malaria" : i < 132 ? "Acute respiratory infection"
                    : i < 204 ? "Diarrhea disease" : i < 213 ? "Trauma/Injury" : "Hypertension",
                ServicesProvided = i < 22 ? "ANC, Antenatal care (ANC)" : i < 36 ? "Postnatal care (PNC)"
                    : i < 83 ? "Routine immunization" : i < 93 ? "Family planning" : i < 137 ? "Health promotion" : ""
            };
            report.RefreshServices();
            db.ReportEncounters.Add(report);
        }
        db.CapitationPayments.Add(new CapitationPayment { HmoId = 1, ProviderId = facility.Id, ReportingMonth = month,
            PaymentStatus = "Paid", ActualPaymentMade = 128800m, EnrolleeCount = 184, CapitationPerEnrollee = 800m });
        db.Feedbacks.AddRange(new[] { 7, 9, 6 }.Select((score,i) => new Feedback
            { ProviderId = facility.Id, EnrolleeId = people[i / 2].Id, SatisfactionScore = score, Comments = "Test" }));
        await db.SaveChangesAsync();
        var snapshot = await FacilityIndicatorService.BuildAsync(db, new("Borno", "Kaga", 1, facility.Id), "2026-08", 8, default);
        string Value(string key) => snapshot.Groups.Values.SelectMany(g => g).Single(x => x.Name == key).Value;
        check(Value("Unique enrollees accessing care") == "159" && Value("Enrollee visits") == "214"
            && Value("Service encounters") == "246", "PDF access totals match distinct patients, days and encounters");
        check(Value("Enrollees accessing care") == "86.41%" && Value("Enrollee visit rate") == "134.59%"
            && Value("Service utilization rate") == "154.72%", "PDF access, visit and utilization denominators");
        check(Value("OPD") == "110" && Value("Admissions") == "28" && Value("ANC") == "22"
            && Value("Total preventive services") == "137" && Value("Preventive care rate") == "74.46%",
            "PDF service categories deduplicate aliases and sum five preventive groups");
        check(Value("Total common illnesses") == "213" && Value("Capitation per encounter") == "₦523.58",
            "PDF illness sum and actual paid capitation per encounter");
        check(Value("Respondents surveyed") == "2" && Value("Satisfaction score") == "50.00%",
            "feedback counts each respondent once");
        var excluded = await FacilityIndicatorService.BuildAsync(db, new(HmoId: 2, ProviderId: facility.Id), "2026-08", 8, default);
        check(excluded.Groups["Healthcare access"].All(row => row.Value is "0" or "—"),
            "HMO scope excludes other facilities and handles empty denominators");
        var next = await FacilityIndicatorService.BuildAsync(db, new(ProviderId: facility.Id), "2026-09", 8, default);
        check(next.Groups["Healthcare access"][2].Value == "0", "monthly indicators exclude prior periods");
    }
}
