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
    public async Task<bool> LoadAsync(string title, string artist, TimeSpan duration,
        bool preferRomaji = true, bool allowApprox = true)
    {
        var (t, a) = Clean(title, artist);
        string key = (a + "|" + t + "|" + preferRomaji + allowApprox).ToLowerInvariant();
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
            lines = await FetchAsync(t, a, duration, preferRomaji, allowApprox);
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

    /// <summary>Ubah lirik Jepang yang sedang aktif ke romaji (panggil dari thread UI).</summary>
    public void ApplyRomaji()
    {
        var lines = Current;
        if (lines == null || !lines.Any(l => Romaji.HasJapanese(l.Text))) return;
        Current = lines.Select(l => l with { Text = Romaji.ToRomaji(l.Text) }).ToList();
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
    /// <summary>
    /// Urutan sumber: LRCLIB (tepat) → LRCLIB (cari) → NetEase Cloud Music →
    /// lirik tanpa timing yang dibagi rata sepanjang lagu (perkiraan).
    /// </summary>
    private static async Task<List<Line>?> FetchAsync(string title, string artist, TimeSpan duration,
        bool preferRomaji, bool allowApprox)
    {
        if (title.Length == 0) return null;
        string? plain = null;

        // 1) LRCLIB: pencarian tepat (judul + artis [+ durasi])
        if (artist.Length > 0)
        {
            try
            {
                string url = "https://lrclib.net/api/get?track_name=" + Uri.EscapeDataString(title) +
                             "&artist_name=" + Uri.EscapeDataString(artist);
                if (duration.TotalSeconds > 5) url += "&duration=" + (int)Math.Round(duration.TotalSeconds);

                using var resp = await Http.GetAsync(url);
                if (resp.IsSuccessStatusCode)
                {
                    using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
                    var lines = ParseLrc(GetString(doc.RootElement, "syncedLyrics"));
                    if (lines != null) return await PreferRomajiAsync(lines, title, artist, duration, preferRomaji);
                    plain ??= GetString(doc.RootElement, "plainLyrics");
                }
            }
            catch { }
        }

        // 2) LRCLIB: pencarian bebas (artis + judul), lalu judul saja
        try
        {
            var found = await SearchAsync((artist + " " + title).Trim(), duration, 8);
            if (found == null && artist.Length > 0) found = await SearchAsync(title, duration, 4);
            if (found != null) return await PreferRomajiAsync(found, title, artist, duration, preferRomaji);
        }
        catch { }

        // 3) NetEase Cloud Music: koleksi besar (Jepang/anime/Korea/Mandarin/barat), ada romaji
        try
        {
            var ne = await NetEaseAsync(title, artist, duration, preferRomaji);
            if (ne != null) return ne;
        }
        catch { }

        // 4) Lirik tanpa timing → dibagi rata (perkiraan)
        if (allowApprox)
        {
            try
            {
                plain ??= await PlainSearchAsync((artist + " " + title).Trim(), duration);
                var approx = Approximate(plain, duration);
                if (approx != null) return approx;
            }
            catch { }
        }
        return null;
    }

    // ------------------------------------------------------------------
    // NetEase Cloud Music (API publik tidak resmi)
    // ------------------------------------------------------------------
    private static readonly HttpClient NetEase = CreateNetEaseClient();

    private static HttpClient CreateNetEaseClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd(
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0 Safari/537.36");
        c.DefaultRequestHeaders.Referrer = new Uri("https://music.163.com/");
        return c;
    }

    /// <summary>Lirik Jepang + ingin romaji → coba romaji resmi dari NetEase dulu.</summary>
    private static async Task<List<Line>> PreferRomajiAsync(List<Line> lines, string title, string artist,
        TimeSpan duration, bool preferRomaji)
    {
        if (!preferRomaji || !lines.Any(l => Romaji.HasJapanese(l.Text))) return lines;
        try
        {
            var roma = await NetEaseAsync(title, artist, duration, preferRomaji: true, romajiOnly: true);
            if (roma != null) return roma;
        }
        catch { }
        return lines; // dikonversi Notch sendiri nanti
    }

    private static async Task<List<Line>?> NetEaseAsync(string title, string artist, TimeSpan duration,
        bool preferRomaji, bool romajiOnly = false)
    {
        string q = Uri.EscapeDataString((title + " " + artist).Trim());
        string json = await NetEase.GetStringAsync($"https://music.163.com/api/search/get/web?s={q}&type=1&limit=10&offset=0");
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("result", out var result) ||
            !result.TryGetProperty("songs", out var songs) || songs.ValueKind != JsonValueKind.Array)
            return null;

        long bestId = 0;
        double bestScore = double.MaxValue;
        foreach (var song in songs.EnumerateArray())
        {
            if (!song.TryGetProperty("id", out var idEl)) continue;
            double score = 0;
            if (duration.TotalSeconds > 5 && song.TryGetProperty("duration", out var d) && d.ValueKind == JsonValueKind.Number)
            {
                double diff = Math.Abs(d.GetDouble() / 1000.0 - duration.TotalSeconds);
                if (diff > 6) continue; // durasi beda jauh: kemungkinan lagu lain
                score += diff;
            }
            string name = GetString(song, "name") ?? "";
            if (!name.Contains(title, StringComparison.OrdinalIgnoreCase) &&
                !title.Contains(name, StringComparison.OrdinalIgnoreCase))
                score += 20;
            if (score < bestScore) { bestScore = score; bestId = idEl.GetInt64(); }
        }
        if (bestId == 0 || (duration.TotalSeconds <= 5 && bestScore >= 20)) return null;

        string lj = await NetEase.GetStringAsync($"https://music.163.com/api/song/lyric?id={bestId}&lv=1&kv=1&tv=-1&rv=-1");
        using var ldoc = JsonDocument.Parse(lj);
        var root = ldoc.RootElement;

        if (preferRomaji)
        {
            var roma = ParseLrc(NestedLyric(root, "romalrc"));
            if (roma != null && roma.Count > 3) return roma;
        }
        return romajiOnly ? null : ParseLrc(NestedLyric(root, "lrc"));
    }

    private static string? NestedLyric(JsonElement root, string name)
        => root.ValueKind == JsonValueKind.Object && root.TryGetProperty(name, out var o) ? GetString(o, "lyric") : null;

    // ------------------------------------------------------------------
    // Lirik tanpa timing (perkiraan)
    // ------------------------------------------------------------------
    private static async Task<string?> PlainSearchAsync(string query, TimeSpan duration)
    {
        if (query.Length == 0) return null;
        string json = await Http.GetStringAsync("https://lrclib.net/api/search?q=" + Uri.EscapeDataString(query));
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array) return null;
        foreach (var item in doc.RootElement.EnumerateArray())
        {
            string? plain = GetString(item, "plainLyrics");
            if (string.IsNullOrWhiteSpace(plain)) continue;
            if (duration.TotalSeconds > 5 && item.TryGetProperty("duration", out var d) &&
                d.ValueKind == JsonValueKind.Number && Math.Abs(d.GetDouble() - duration.TotalSeconds) > 8)
                continue;
            return plain;
        }
        return null;
    }

    private static List<Line>? Approximate(string? plain, TimeSpan duration)
    {
        if (string.IsNullOrWhiteSpace(plain) || duration.TotalSeconds < 30) return null;
        var texts = plain.Replace("\r", "").Split('\n')
            .Select(l => l.Trim())
            .Where(l => l.Length > 0)
            .ToList();
        if (texts.Count == 0) return null;

        // Intro ±8%, outro ±7%: sisanya dibagi rata
        double start = duration.TotalSeconds * 0.08;
        double span = duration.TotalSeconds * 0.85;
        double step = span / texts.Count;
        return texts.Select((t, i) => new Line(TimeSpan.FromSeconds(start + i * step), t)).ToList();
    }

    private static async Task<List<Line>?> SearchAsync(string query, TimeSpan duration, double maxDiff)
    {
        if (query.Length == 0) return null;
        string json = await Http.GetStringAsync("https://lrclib.net/api/search?q=" + Uri.EscapeDataString(query));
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

        if (best == null || (duration.TotalSeconds > 5 && bestDiff > maxDiff)) return null;
        return ParseLrc(GetString(best.Value, "syncedLyrics"));
    }

    private static string? GetString(JsonElement el, string name)
        => el.ValueKind == JsonValueKind.Object && el.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString()
            : null;

    private static readonly Regex Credit = new(
        @"^(作词|作曲|编曲|制作人|混音|母带|和声|吉他|贝斯|鼓|弦乐|录音|监制|出品|发行|词|曲|Lyricist|Composer|Arranger|Producer|Lyrics by|Music by)\s*[:：]",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex TimeTag = new(@"\[(\d{1,3}):(\d{1,2})(?:[.:](\d{1,3}))?\]", RegexOptions.Compiled);

    private static List<Line>? ParseLrc(string? lrc)
    {
        if (string.IsNullOrWhiteSpace(lrc)) return null;
        var list = new List<Line>();
        foreach (var raw in lrc.Split('\n'))
        {
            if (raw.TrimStart().StartsWith("{")) continue; // baris kredit format JSON (NetEase)
            var matches = TimeTag.Matches(raw);
            if (matches.Count == 0) continue;
            string text = TimeTag.Replace(raw, "").Trim();
            if (Credit.IsMatch(text)) continue;             // "作词 : …", "Composer: …"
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
