using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;

namespace NotchApp.Services;

internal sealed record CalEvent(string Uid, string Title, DateTime Start, DateTime End, bool AllDay);

/// <summary>
/// Kalender dari alamat iCal (.ics), misalnya "Alamat rahasia dalam format iCal" Google Calendar.
/// Diunduh paling sering tiap 15 menit. Mendukung acara biasa dan pengulangan
/// harian/mingguan/bulanan/tahunan yang umum.
/// </summary>
internal sealed class CalendarService
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };

    private sealed class RawEvent
    {
        public string Uid = "";
        public string Summary = "(Tanpa judul)";
        public DateTime? Start;
        public DateTime? End;
        public bool AllDay;
        public bool Cancelled;
        public Dictionary<string, string>? Rule;
        public readonly HashSet<DateTime> ExDates = new();
    }

    private List<RawEvent> _events = new();
    private DateTime _lastFetch = DateTime.MinValue;
    private string _loadedUrl = "";
    private bool _fetching;

    public string Status { get; private set; } = "Belum diatur";
    public bool HasCalendar => !string.IsNullOrWhiteSpace(AppSettings.Current.CalendarIcsUrl);

    public void Invalidate() => _lastFetch = DateTime.MinValue;

    public async Task RefreshIfNeededAsync()
    {
        string url = AppSettings.Current.CalendarIcsUrl?.Trim() ?? "";
        if (url.Length == 0)
        {
            _events = new List<RawEvent>();
            _loadedUrl = "";
            Status = "Belum diatur";
            return;
        }
        if (_fetching) return;
        if (url == _loadedUrl && (DateTime.Now - _lastFetch).TotalMinutes < 15) return;

        _fetching = true;
        try
        {
            string fetchUrl = url.StartsWith("webcal://", StringComparison.OrdinalIgnoreCase)
                ? "https://" + url.Substring("webcal://".Length)
                : url;
            string text = await Http.GetStringAsync(fetchUrl);
            _events = Parse(text);
            Status = $"{_events.Count} acara dimuat · {DateTime.Now:HH:mm}";
        }
        catch (Exception ex)
        {
            Status = "Gagal memuat: " + ex.Message;
        }
        finally
        {
            _lastFetch = DateTime.Now;
            _loadedUrl = url;
            _fetching = false;
        }
    }

    /// <summary>Semua acara hari ini, urut berdasarkan jam mulai.</summary>
    public List<CalEvent> Today()
    {
        var today = DateTime.Today;
        var result = new List<CalEvent>();
        foreach (var e in _events)
        {
            if (e.Cancelled || e.Start == null) continue;
            var start = OccursOn(e, today);
            if (start == null) continue;
            var duration = (e.End ?? e.Start.Value) - e.Start.Value;
            if (duration < TimeSpan.Zero) duration = TimeSpan.Zero;
            result.Add(new CalEvent(e.Uid, e.Summary, start.Value, start.Value + duration, e.AllDay));
        }
        return result.OrderBy(x => x.AllDay ? 0 : 1).ThenBy(x => x.Start).ToList();
    }

    // ------------------------------------------------------------------
    // Pengulangan
    // ------------------------------------------------------------------
    private static DateTime? OccursOn(RawEvent e, DateTime day)
    {
        var start = e.Start!.Value;
        var date = day.Date;
        if (e.ExDates.Contains(date)) return null;
        if (e.Rule == null) return start.Date == date ? start : null;
        if (date < start.Date) return null;

        var r = e.Rule;
        if (r.TryGetValue("UNTIL", out var until))
        {
            var u = ParseDate("", until, out _);
            if (u != null && date > u.Value.Date) return null;
        }

        int interval = r.TryGetValue("INTERVAL", out var iv) && int.TryParse(iv, out var n) && n > 0 ? n : 1;
        string freq = r.TryGetValue("FREQ", out var f) ? f.ToUpperInvariant() : "";
        int days = (date - start.Date).Days;
        bool match = false;

        switch (freq)
        {
            case "DAILY":
                match = days % interval == 0;
                if (match && r.TryGetValue("COUNT", out var cnt) && int.TryParse(cnt, out var c))
                    match = days / interval < c;
                break;

            case "WEEKLY":
                int weeks = (StartOfWeek(date) - StartOfWeek(start.Date)).Days / 7;
                if (weeks % interval != 0) break;
                match = r.TryGetValue("BYDAY", out var byDay)
                    ? byDay.Split(',').Any(d => d.Length >= 2 && d.Substring(d.Length - 2) == DayCode(date.DayOfWeek))
                    : date.DayOfWeek == start.DayOfWeek;
                break;

            case "MONTHLY":
                int months = (date.Year - start.Year) * 12 + date.Month - start.Month;
                match = months % interval == 0 && date.Day == start.Day;
                break;

            case "YEARLY":
                match = (date.Year - start.Year) % interval == 0 &&
                        date.Month == start.Month && date.Day == start.Day;
                break;
        }

        return match ? date + start.TimeOfDay : null;
    }

    private static DateTime StartOfWeek(DateTime d) => d.AddDays(-(((int)d.DayOfWeek + 6) % 7));

    private static string DayCode(DayOfWeek d) => d switch
    {
        DayOfWeek.Monday => "MO",
        DayOfWeek.Tuesday => "TU",
        DayOfWeek.Wednesday => "WE",
        DayOfWeek.Thursday => "TH",
        DayOfWeek.Friday => "FR",
        DayOfWeek.Saturday => "SA",
        _ => "SU",
    };

    // ------------------------------------------------------------------
    // Parser iCal sederhana
    // ------------------------------------------------------------------
    private static List<RawEvent> Parse(string ics)
    {
        var list = new List<RawEvent>();
        RawEvent? cur = null;

        foreach (var line in Unfold(ics))
        {
            if (line == "BEGIN:VEVENT") { cur = new RawEvent(); continue; }
            if (line == "END:VEVENT")
            {
                if (cur?.Start != null) list.Add(cur);
                cur = null;
                continue;
            }
            if (cur == null) continue;

            int colon = line.IndexOf(':');
            if (colon < 0) continue;
            string left = line.Substring(0, colon);
            string value = line.Substring(colon + 1);
            string name = left.Split(';')[0].ToUpperInvariant();

            switch (name)
            {
                case "UID": cur.Uid = value; break;
                case "SUMMARY": cur.Summary = Unescape(value); break;
                case "DTSTART": cur.Start = ParseDate(left, value, out cur.AllDay); break;
                case "DTEND": cur.End = ParseDate(left, value, out _); break;
                case "STATUS": cur.Cancelled = value.Trim().Equals("CANCELLED", StringComparison.OrdinalIgnoreCase); break;
                case "RRULE":
                    var rule = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var part in value.Split(';'))
                    {
                        int eq = part.IndexOf('=');
                        if (eq > 0) rule[part.Substring(0, eq)] = part.Substring(eq + 1);
                    }
                    cur.Rule = rule;
                    break;
                case "EXDATE":
                    foreach (var v in value.Split(','))
                    {
                        var d = ParseDate(left, v, out _);
                        if (d != null) cur.ExDates.Add(d.Value.Date);
                    }
                    break;
            }
        }
        return list;
    }

    private static List<string> Unfold(string text)
    {
        var result = new List<string>();
        foreach (var raw in text.Replace("\r\n", "\n").Split('\n'))
        {
            if ((raw.StartsWith(' ') || raw.StartsWith('\t')) && result.Count > 0)
                result[^1] += raw.Substring(1);
            else if (raw.Length > 0)
                result.Add(raw.TrimEnd('\r'));
        }
        return result;
    }

    private static string Unescape(string s) =>
        s.Replace("\\n", " ").Replace("\\N", " ").Replace("\\,", ",").Replace("\\;", ";").Replace("\\\\", "\\");

    private static DateTime? ParseDate(string left, string value, out bool allDay)
    {
        allDay = false;
        value = value.Trim();
        try
        {
            if (value.Length == 8)
            {
                allDay = true;
                return DateTime.ParseExact(value, "yyyyMMdd", CultureInfo.InvariantCulture);
            }

            bool utc = value.EndsWith("Z", StringComparison.OrdinalIgnoreCase);
            var dt = DateTime.ParseExact(value.TrimEnd('Z', 'z'), "yyyyMMdd'T'HHmmss", CultureInfo.InvariantCulture);
            if (utc) return DateTime.SpecifyKind(dt, DateTimeKind.Utc).ToLocalTime();

            foreach (var part in left.Split(';'))
            {
                if (!part.StartsWith("TZID=", StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    var tz = TimeZoneInfo.FindSystemTimeZoneById(part.Substring(5).Trim('"'));
                    return TimeZoneInfo.ConvertTime(dt, tz, TimeZoneInfo.Local);
                }
                catch
                {
                    break; // zona tidak dikenal: anggap waktu lokal
                }
            }
            return dt;
        }
        catch
        {
            return null;
        }
    }
}
