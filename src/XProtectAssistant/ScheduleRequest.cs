using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace XProtectAssistant;

/// <summary>A scheduled report asked for in the chat ("every Monday at 7 save the camera report to D:\Reports").
/// Read with fixed rules, not the AI model. It only fills in the wizard: nothing is scheduled until the person saves it.</summary>
public sealed record ScheduleRequest(string Report, Frequency Frequency, string Folder, List<string> EmailTo, List<string> Notes)
{
    private const RegexOptions I = RegexOptions.IgnoreCase;
    private const string DayWords = "sunday|monday|tuesday|wednesday|thursday|friday|saturday";
    private static readonly string[] Days = DayWords.Split('|');

    private static readonly Regex AskRe = new(@"\b(schedule|save|write|run|send|e-?mail|generate|create|make|export|store|report)\b", I);
    // Asks to change XProtect on a schedule are not reports; they go to the model as before.
    private static readonly Regex ChangeRe = new(@"\b(set(?!\s+up)|change|update|modify|delete|remove|rename|enable|disable|acknowledge|close|" +
        @"assign|restart|turn|switch|lock|unlock|add)\b", I);
    private static readonly Regex EmailRe = new(@"[A-Za-z0-9._%+\-]+@[A-Za-z0-9.\-]+\.[A-Za-z]{2,}");
    private static readonly Regex QuotedPathRe = new(@"[""“']((?:[A-Za-z]:\\|\\\\)[^""”'\r\n]*)[""”']");
    private static readonly Regex PathRe = new(@"(?<!\w)((?:[A-Za-z]:\\|\\\\)[^""<>|?*\r\n,;]*?)(?=\s+(?:and|at|every|each|on|then|daily|weekly|monthly|hourly)\b|\s*[.?!]?\s*$|[,;])", I);
    private static readonly Regex HoursRe = new(@"\bevery\s+(\d{1,2})\s+hours?\b", I);
    private static readonly Regex HourlyRe = new(@"\b(?:hourly|every\s+hour)\b", I);
    private static readonly Regex WeekdaysRe = new(@"\b(?:every\s+|each\s+|on\s+)?(?:weekdays?|week\s+days?|working\s+days?)\b", I);
    private static readonly Regex WeeklyRe = new($@"\b(?:every|each)\s+({DayWords})s?\b|\bon\s+({DayWords})s\b|\b(?:weekly|every\s+week|once\s+a\s+week|each\s+week)\b(?:\s+on\s+(?:a\s+)?({DayWords})s?\b)?", I);
    private static readonly Regex AnyDayRe = new($@"\b({DayWords})s?\b", I);
    private static readonly Regex MonthlyRe = new(@"\b(?:monthly|(?:every|each|once\s+a|of\s+the)\s+month)\b", I);
    private static readonly Regex MonthDayRe = new(@"\b(?:on\s+)?(?:the\s+)?(?:day\s+(\d{1,2})\b|(\d{1,2})(?:st|nd|rd|th)\b|(first)\b)", I);
    private static readonly Regex DailyRe = new(@"\b(?:daily|(?:every|each)\s+(?:day|morning|evening|night)|once\s+a\s+day)\b", I);
    private static readonly Regex TimeRe = new(@"\b(?:at|from)\s+(\d{1,2})(?:[:.](\d{2}))?\s*(am|pm|a\.m\.|p\.m\.)?(?![\w:%])|\b(\d{1,2})(?:[:.](\d{2}))?\s*(am|pm)\b|\b(\d{1,2}):(\d{2})\b|\b(noon|midday|midnight)\b", I);

    // "the storage report": words before "report" that the usual matching does not take on their own
    private static readonly (Regex Re, string Id)[] Named =
    {
        (new(@"\b(?:storage|disks?|disk\s+usage)\s+report\b", I), "storage"),
        (new(@"\bhealth\s+report\b", I), "health"),
        (new(@"\balarms?\s+report\b|\breport\b.*\balarms\b", I), "open_alarms"),
        (new(@"\bretention\b", I), "retention"),
        (new(@"\bsecurity\s+report\b", I), "security"),
        (new(@"\brecording\s+servers?\b|\brecorders?\s+report\b", I), "recorders"),
        (new(@"\bpasswords?\s+report\b", I), "passwords"),
        (new(@"\bmotion\b", I), "motion"),
        (new(@"\b(?:hardware|inventory)\s+report\b", I), "inventory"),
        (new(@"\bfirmware\s+report\b", I), "firmware"),
        (new(@"\bnaming\s+report\b|\bcamera\s+names\s+report\b", I), "naming"),
        (new(@"\bclocks?\s+report\b", I), "clocks"),
        (new(@"\brecording\s+report\b", I), "recording"),
        (new(@"\b(?:roles?|access)\s+report\b|\broles\s+and\s+users\b", I), "access"),
        (new(@"\bevidence\b", I), "evidence"),
        (new(@"\brules?\s+report\b", I), "rules"),
        (new(@"\blogs?\s+report\b", I), "log"),
    };

    public static ScheduleRequest? Parse(string? message, ReportCatalog catalog)
    {
        var text = (message ?? "").Trim();
        if (text.Length is 0 or > 500) return null;
        var emails = EmailRe.Matches(text).Select(m => m.Value).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var rest = EmailRe.Replace(text, " ");
        var folder = "";
        foreach (var re in new[] { QuotedPathRe, PathRe })
            if (re.Match(rest) is { Success: true } m) { folder = m.Groups[1].Value.Trim(); rest = rest.Remove(m.Index, m.Length).Insert(m.Index, " "); break; }

        if (!AskRe.IsMatch(rest) || ChangeRe.IsMatch(rest)) return null;
        var notes = new List<string>();
        if (FrequencyOf(rest, notes) is not { } freq || freq.Problem() is not null) return null;
        var id = ReportOf(rest, catalog);
        if (id is null || !catalog.Reports.TryGetValue(id, out var rep) || rep.Changes) return null;
        return new ScheduleRequest(id, freq, folder, emails, notes);
    }

    private static string? ReportOf(string text, ReportCatalog catalog)
    {
        // The report's own name first, the longest one that is in the text
        var named = catalog.Reports.Values.Where(r => !r.Changes && text.Contains(r.Label, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(r => r.Label.Length).FirstOrDefault();
        if (named is not null) return named.Id;
        if (ReportCatalog.ReportFor(text) is { } id) return id;
        foreach (var (re, report) in Named) if (re.IsMatch(text)) return report;
        return null;
    }

    private static Frequency? FrequencyOf(string text, List<string> notes)
    {
        string kind; int day = 0, every = 0;
        if (HoursRe.Match(text) is { Success: true } h)
        {
            kind = "hourly"; every = int.Parse(h.Groups[1].Value, CultureInfo.InvariantCulture);
            if (!XProtectAssistant.Frequency.HourSteps.Contains(every)) return null;
        }
        else if (HourlyRe.IsMatch(text)) { kind = "hourly"; every = 1; }
        else if (WeekdaysRe.IsMatch(text)) kind = "weekdays";
        else if (WeeklyRe.Match(text) is { Success: true } w)
        {
            kind = "weekly";
            var name = w.Groups.Cast<Group>().Skip(1).FirstOrDefault(g => g.Success)?.Value
                       ?? (AnyDayRe.Match(text) is { Success: true } d ? d.Groups[1].Value : null);
            if (AnyDayRe.Matches(text).Select(m => m.Groups[1].Value.ToLowerInvariant()).Distinct().Count() > 1)
                notes.Add("A schedule has one day of the week, so make another one for the other day.");
            if (name is null) { name = "monday"; notes.Add("No day was given, so it is set to Monday."); }
            day = Array.IndexOf(Days, name.ToLowerInvariant());
        }
        else if (MonthlyRe.IsMatch(text))
        {
            kind = "monthly"; day = 1;
            if (MonthDayRe.Match(text) is { Success: true } m)
            {
                var g = m.Groups[1].Success ? m.Groups[1] : m.Groups[2];
                if (g.Success) day = int.Parse(g.Value, CultureInfo.InvariantCulture);
                if (day > 28) { day = 28; notes.Add("A monthly report runs on day 28 at the latest, so that every month has it."); }
            }
            else notes.Add("No day was given, so it is set to day 1.");
        }
        else if (DailyRe.IsMatch(text)) kind = "daily";
        else return null;

        var time = TimeOf(text);
        if (time is null)
        {
            time = Regex.IsMatch(text, @"\bevening\b", I) ? "18:00" : Regex.IsMatch(text, @"\bnight\b", I) ? "22:00" : "07:00";
            notes.Add($"No time was given, so it is set to {time}.");
        }
        return new Frequency(kind, time, day, every);
    }

    private static string? TimeOf(string text)
    {
        if (TimeRe.Match(text) is not { Success: true } m) return null;
        if (m.Groups[9].Success) return m.Groups[9].Value.Equals("midnight", StringComparison.OrdinalIgnoreCase) ? "00:00" : "12:00";
        var o = m.Groups[1].Success ? 1 : m.Groups[4].Success ? 4 : 7;
        var hour = int.Parse(m.Groups[o].Value, CultureInfo.InvariantCulture);
        var min = m.Groups[o + 1].Success ? int.Parse(m.Groups[o + 1].Value, CultureInfo.InvariantCulture) : 0;
        var half = o < 7 ? m.Groups[o + 2].Value.Replace(".", "").ToLowerInvariant() : "";
        if (half.Length > 0)
        {
            if (hour is < 1 or > 12) return null;
            hour = hour % 12 + (half == "pm" ? 12 : 0);
        }
        return hour < 24 && min < 60 ? $"{hour:00}:{min:00}" : null;
    }

    public JsonObject ToJson() => new()
    {
        ["report"] = Report, ["frequency"] = Frequency.ToJson(), ["folder"] = Folder, ["email_to"] = string.Join(", ", EmailTo),
    };
}
