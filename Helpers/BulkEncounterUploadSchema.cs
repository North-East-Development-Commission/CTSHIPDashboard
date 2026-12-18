using System.Globalization;
using System.Text;
using System.Text.Json;
using CTSHIPDashboard.Models;
using CTSHIPDashboard.Services;
using OfficeOpenXml;

namespace CTSHIPDashboard.Helpers;

public static class BulkEncounterUploadSchema
{
    public const string Primary = "Primary";
    public const string Secondary = "Secondary";
    public static readonly string[] RequiredHeaders =
    [
        "EnrollmentNumber", "VisitDate", "ChiefComplaint", "Diagnosis", "TreatmentGiven",
        "ReasonForEncounter", "ServiceSetting", "ServicesProvided"
    ];
    public static readonly string[] OptionalHeaders =
    [
        "PatientOutcome", "Notes", "Medicines", "MedicineDosages", "MedicineQuantities",
        "ReferralHospital", "ReferralReason", "ReferralPriority"
    ];

    public static string? NormalizeLevel(string? level) => level?.Trim().ToLowerInvariant() switch
    {
        null or "" or "primary" => Primary,
        "secondary" => Secondary,
        _ => null
    };

    public static string[] Headers(string level) => level == Secondary
        ? [.. RequiredHeaders, .. OptionalHeaders, "ReferralReference"]
        : [.. RequiredHeaders, .. OptionalHeaders];

    // Day-first is deliberate for Nigerian workbooks; unambiguous US dates also work.
    public static bool TryReadDate(ExcelRangeBase cell, out DateTime value)
    {
        value = default;
        if (cell.Value is DateTime date)
        {
            value = DateTime.SpecifyKind(date, DateTimeKind.Unspecified);
            return true;
        }
        string text = cell.Text.Trim();
        if (DateTime.TryParseExact(text, new[] { "yyyyMMdd", "yyyyMMddHHmmss", "yyyy-MM-ddTHH:mm:ss.FFFFFFF" },
            CultureInfo.InvariantCulture, DateTimeStyles.None, out value)) return true;
        if (cell.Value is double or float or decimal or int or long
            || double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out _))
        {
            if (double.TryParse(Convert.ToString(cell.Value, CultureInfo.InvariantCulture),
                NumberStyles.Float, CultureInfo.InvariantCulture, out double serial)
                && serial >= 1 && serial + (cell.Worksheet.Workbook.Date1904 ? 1462 : 0) < 2958466)
            {
                value = DateTime.FromOADate(serial + (cell.Worksheet.Workbook.Date1904 ? 1462 : 0));
                return true;
            }
        }
        // An explicit timezone is converted to West Africa time instead of the server timezone.
        if (System.Text.RegularExpressions.Regex.IsMatch(text, @"(?:Z|[+-]\d{2}:?\d{2})$", System.Text.RegularExpressions.RegexOptions.IgnoreCase)
            && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var offset))
        {
            value = CtshipClock.ToLocal(offset.UtcDateTime);
            return true;
        }
        var cultures = new[] { CultureInfo.GetCultureInfo("en-GB"), CultureInfo.InvariantCulture, CultureInfo.GetCultureInfo("en-US") };
        foreach (var culture in cultures)
        {
            if (DateTime.TryParse(text, culture, DateTimeStyles.AllowWhiteSpaces | DateTimeStyles.NoCurrentDateDefault, out value)
                && value.Year > 1)
            {
                value = DateTime.SpecifyKind(value, DateTimeKind.Unspecified);
                return true;
            }
        }
        return false;
    }

    public static List<string> SplitValues(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return [];
        text = text.Trim();
        if (text.StartsWith('['))
        {
            try
            {
                var values = JsonSerializer.Deserialize<string[]>(text);
                if (values != null) return Clean(values);
            }
            catch (JsonException) { }
        }
        var result = new List<string>();
        var part = new StringBuilder();
        int depth = 0;
        bool quoted = false;
        for (int index = 0; index < text.Length; index++)
        {
            char character = text[index];
            if (character == '"') { quoted = !quoted; continue; }
            if (!quoted && character == '(') depth++;
            if (!quoted && character == ')') depth = Math.Max(0, depth - 1);
            bool spacedSeparator = character is '/' or '+' && index > 0 && index + 1 < text.Length
                && char.IsWhiteSpace(text[index - 1]) && char.IsWhiteSpace(text[index + 1]);
            if (!quoted && depth == 0 && (character is ',' or ';' or '|' or '\r' or '\n' or '\t' or '•' || spacedSeparator))
            {
                result.Add(part.ToString());
                part.Clear();
            }
            else part.Append(character);
        }
        result.Add(part.ToString());
        return Clean(result);
    }

    private static List<string> Clean(IEnumerable<string> values) => values
        .Select(value => value.Trim().TrimStart('•').Trim())
        .Where(value => value.Length > 0).ToList();

    public static string Canonical(string value, IEnumerable<string> known) =>
        known.FirstOrDefault(item => string.Equals(item, value, StringComparison.OrdinalIgnoreCase)) ?? value;

    public static List<string> Services(string value) => SplitValues(value)
        .Select(item => Canonical(item, EncounterLookups.ServicesProvided
            .Concat(EncounterServiceCatalog.OutpatientServices).Concat(EncounterServiceCatalog.InpatientServices)))
        .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    public static string NormalizeHeader(string header)
    {
        string key = new(header.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
        string? expected = Headers(Secondary).FirstOrDefault(item => string.Equals(item, key, StringComparison.OrdinalIgnoreCase));
        return expected ?? key switch
        {
            "hmo" or "hmoname" or "nameofhmo" or "healthmaintenanceorganization" or "healthmaintenanceorganisation" => "HmoName",
            "facility" or "facilityname" or "nameoffacility" or "provider" or "providername" or "nameofprovider"
                or "healthfacility" or "healthfacilityname" or "hospital" or "hospitalname" or "healthcareprovider" or "hcp" or "hcpname" => "FacilityName",
            "hmocode" or "hmoregistrationnumber" => "HmoCode",
            "facilitycode" or "providercode" or "hcpcode" => "FacilityCode",
            "localgovernmentarea" or "localgovernment" => "LGA",
            "enrolmentnumber" or "enrolleenumber" or "enrolmentno" or "enrollmentno" => "EnrollmentNumber",
            "date" or "visitdatetime" or "dateofvisit" or "encounterdate" => "VisitDate",
            "reason" or "encounterreason" => "ReasonForEncounter",
            "setting" => "ServiceSetting",
            "services" or "serviceprovided" => "ServicesProvided",
            "outcome" => "PatientOutcome",
            "drugs" or "medicinenames" or "drugnames" => "Medicines",
            "dosage" or "dosages" => "MedicineDosages",
            "quantity" or "quantities" => "MedicineQuantities",
            "referredhospital" or "referralhospitalid" => "ReferralHospital",
            "reasonforreferral" => "ReferralReason",
            _ => header.Trim()
        };
    }
}
