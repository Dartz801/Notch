using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace NotchApp.Services;

/// <summary>
/// Lirik tersinkron (per baris) dari LRCLIB (lrclib.net, gratis, tanpa API key).
/// Diambil sekali per lagu lalu disimpan di memori.
/// </summary>
internal sealed class LyricsService
{
    public sealed record Line(TimeSpan Time, string Text);

    private static readonly HttpClient Http = CreateClient();
    private readonly Dictionary<string, List<Line>?> _cache = new();
    private string _currentKey = "";

    public List<Line>? Current { get; private set; }
    public bool HasLyrics => Current is { Count: > 0 };

    private static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("Notch/1.7 (https://github.com/Dartz801/Notch)");
        return c;
    }

    /// <summary>Muat lirik untuk lagu ini. Kembalikan true jika lagu masih sama saat selesai.</summary>
    public async Task<bool> LoadAsync(string title, string artist, TimeSpan duration)
    {
        var (t, a) = Clean(title, artist);
        string key = (a + "|" + t).ToLowerInvariant();
        _currentKey = key;

        if (_cache.TryGetValue(key, out var cached))
        {
            Current = cached;
            return true;
        }

        Current = null;
        List<Line>? lines = null;
        try
        {
            lines = await FetchAsync(t, a, duration);
        }
        catch
        {
            // tidak ada koneksi / server sibuk
        }

        if (_cache.Count > 50) _cache.Clear();
        _cache[key] = lines;

        if (_currentKey != key) return false; // lagu sudah berganti
        Current = lines;
        return true;
    }

    public void Clear()
    {
        _currentKey = "";
        Current = null;
    }

    /// <summary>Baris yang sedang dinyanyikan pada posisi ini (index -1 = sebelum baris pertama).</summary>
    public int IndexAt(TimeSpan position)
    {
        var lines = Current;
        if (lines == null || lines.Count == 0) return -1;
        int lo = 0, hi = lines.Count - 1, ans = -1;
        while (lo <= hi)
        {
            int mid = (lo + hi) / 2;
            if (lines[mid].Time <= position) { ans = mid; lo = mid + 1; }
            else hi = mid - 1;
        }
        return ans;
    }

    // ------------------------------------------------------------------
    private static async Task<List<Line>?> FetchAsync(string title, string artist, TimeSpan duration)
    {
        if (title.Length == 0) return null;

        // 1) Pencarian tepat (judul + artis [+ durasi])
        if (artist.Length > 0)
        {
            string url = "https://lrclib.net/api/get?track_name=" + Uri.EscapeDataString(title) +
                         "&artist_name=" + Uri.EscapeDataString(artist);
            if (duration.TotalSeconds > 5) url += "&duration=" + (int)Math.Round(duration.TotalSeconds);

            using var resp = await Http.GetAsync(url);
            if (resp.IsSuccessStatusCode)
            {
                using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
                var lines = ParseLrc(GetString(doc.RootElement, "syncedLyrics"));
                if (lines != null) return lines;
            }
        }

        // 2) Pencarian bebas, pilih yang punya lirik tersinkron & durasi paling mirip
        string q = Uri.EscapeDataString((artist + " " + title).Trim());
        string json = await Http.GetStringAsync("https://lrclib.net/api/search?q=" + q);
        using var sdoc = JsonDocument.Parse(json);
        if (sdoc.RootElement.ValueKind != JsonValueKind.Array) return null;

        JsonElement? best = null;
        double bestDiff = double.MaxValue;
        foreach (var item in sdoc.RootElement.EnumerateArray())
        {
            if (string.IsNullOrEmpty(GetString(item, "syncedLyrics"))) continue;
            double diff = 0;
            if (duration.TotalSeconds > 5 && item.TryGetProperty("duration", out var d) && d.ValueKind == JsonValueKind.Number)
                diff = Math.Abs(d.GetDouble() - duration.TotalSeconds);
            if (diff < bestDiff) { bestDiff = diff; best = item; }
        }

        if (best == null || (duration.TotalSeconds > 5 && bestDiff > 8)) return null;
        return ParseLrc(GetString(best.Value, "syncedLyrics"));
    }

    private static string? GetString(JsonElement el, string name)
        => el.ValueKind == JsonValueKind.Object && el.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString()
            : null;

    private static readonly Regex TimeTag = new(@"\[(\d{1,3}):(\d{1,2})(?:[.:](\d{1,3}))?\]", RegexOptions.Compiled);

    private static List<Line>? ParseLrc(string? lrc)
    {
        if (string.IsNullOrWhiteSpace(lrc)) return null;
        var list = new List<Line>();
        foreach (var raw in lrc.Split('\n'))
        {
            var matches = TimeTag.Matches(raw);
            if (matches.Count == 0) continue;
            string text = TimeTag.Replace(raw, "").Trim();
            foreach (Match m in matches)
            {
                int min = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                int sec = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
                int ms = 0;
                if (m.Groups[3].Success)
                {
                    string f = m.Groups[3].Value;
                    ms = int.Parse(f, CultureInfo.InvariantCulture) * (f.Length == 1 ? 100 : f.Length == 2 ? 10 : 1);
                }
                list.Add(new Line(new TimeSpan(0, 0, min, sec, ms), text));
            }
        }
        if (list.Count == 0) return null;
        return list.OrderBy(l => l.Time).ToList();
    }

    private static readonly Regex Brackets = new(@"\s*[\(\[【][^\)\]】]*[\)\]】]", RegexOptions.Compiled);
    private static readonly Regex Junk = new(
        @"\b(official\s*(music\s*)?(video|audio|mv|lyric(s)?\s*video)|lyrics?|lirik|mv|hd|4k|visualizer)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>Rapikan judul YouTube: "Artis - Judul (Official Video)" → (Judul, Artis).</summary>
    private static (string Title, string Artist) Clean(string title, string artist)
    {
        string t = Brackets.Replace(title ?? "", "");
        t = Junk.Replace(t, "").Trim(' ', '-', '|', '·');
        string a = (artist ?? "").Replace(" - Topic", "", StringComparison.OrdinalIgnoreCase)
                                 .Replace("VEVO", "", StringComparison.OrdinalIgnoreCase).Trim();

        int dash = t.IndexOf(" - ", StringComparison.Ordinal);
        if (dash > 0)
        {
            string left = t.Substring(0, dash).Trim();
            string right = t.Substring(dash + 3).Trim();
            // Judul video biasanya "Artis - Judul"; kanal YouTube sering bukan nama artis
            if (a.Length == 0 || !right.Contains(a, StringComparison.OrdinalIgnoreCase))
            {
                a = left;
                t = right;
            }
        }

        int ft = t.IndexOf(" ft.", StringComparison.OrdinalIgnoreCase);
        if (ft < 0) ft = t.IndexOf(" feat.", StringComparison.OrdinalIgnoreCase);
        if (ft > 0) t = t.Substring(0, ft).Trim();

        return (t, a);
    }
}
