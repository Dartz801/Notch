using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace NotchApp.Services;

/// <summary>
/// Ubah teks Jepang (kanji/hiragana/katakana) menjadi romaji (huruf latin).
/// Kanji dibaca memakai Microsoft IME Jepang bawaan Windows (IFELanguage),
/// lalu kana diubah ke romaji Hepburn dengan tabel sendiri.
/// Harus dipanggil dari thread UI (STA).
/// </summary>
internal static class Romaji
{
    [ComImport]
    [Guid("019F7152-E6DB-11d0-83C3-00C04FDDB82E")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFELanguage
    {
        [PreserveSig] int Open();
        [PreserveSig] int Close();
        [PreserveSig] int GetJMorphResult(uint request, uint mode, int length,
            [MarshalAs(UnmanagedType.LPWStr)] string input, IntPtr info, out IntPtr result);
        [PreserveSig] int GetConversionModeCaps(out uint caps);
        [PreserveSig] int GetPhonetic([MarshalAs(UnmanagedType.BStr)] string text, int start, int length,
            [MarshalAs(UnmanagedType.BStr)] out string result);
        [PreserveSig] int GetConversion([MarshalAs(UnmanagedType.BStr)] string text, int start, int length,
            [MarshalAs(UnmanagedType.BStr)] out string result);
    }

    private static IFELanguage? _ime;
    private static bool _tried;

    private static IFELanguage? Ime
    {
        get
        {
            if (_tried) return _ime;
            _tried = true;
            try
            {
                var type = Type.GetTypeFromProgID("MSIME.Japan");
                if (type != null && Activator.CreateInstance(type) is IFELanguage ime && ime.Open() == 0)
                    _ime = ime;
            }
            catch
            {
                _ime = null; // IME Jepang tidak terpasang
            }
            return _ime;
        }
    }

    private static bool? _analyzerOk;

    /// <summary>Penganalisis bawaan Windows (Windows.Globalization) — tidak butuh paket bahasa Jepang.</summary>
    private static bool AnalyzerOk
    {
        get
        {
            if (_analyzerOk.HasValue) return _analyzerOk.Value;
            try
            {
                var words = Windows.Globalization.JapanesePhoneticAnalyzer.GetWords("日本");
                _analyzerOk = words.Count > 0 && words.Any(w => !string.IsNullOrEmpty(w.YomiText));
            }
            catch
            {
                _analyzerOk = false;
            }
            return _analyzerOk.Value;
        }
    }

    /// <summary>True jika kanji bisa dibaca.</summary>
    public static bool KanjiSupported => AnalyzerOk || Ime != null;

    public static bool IsKana(char c) => c is >= '぀' and <= 'ヿ' || c == 'ー';
    public static bool IsKanji(char c) => c is >= '一' and <= '鿿' || c is >= '㐀' and <= '䶿' || c == '々';
    public static bool HasJapanese(string s) => s.Any(c => IsKana(c) || IsKanji(c));

    /// <summary>Satu baris lirik → romaji. Teks non-Jepang dibiarkan.</summary>
    public static string ToRomaji(string line)
    {
        if (string.IsNullOrEmpty(line) || !HasJapanese(line)) return line;

        if (AnalyzerOk)
        {
            try
            {
                string viaAnalyzer = ToRomajiAnalyzer(line);
                if (!viaAnalyzer.Any(IsKanji)) return viaAnalyzer;
            }
            catch { /* lanjut ke cara IME */ }
        }
        return ToRomajiIme(line);
    }

    /// <summary>Pakai Windows.Globalization.JapanesePhoneticAnalyzer: cara baca + pemisahan kata.</summary>
    private static string ToRomajiAnalyzer(string line)
    {
        var sb = new StringBuilder();
        // API membatasi 100 karakter per panggilan
        for (int start = 0; start < line.Length; start += 100)
        {
            string chunk = line.Substring(start, Math.Min(100, line.Length - start));
            foreach (var w in Windows.Globalization.JapanesePhoneticAnalyzer.GetWords(chunk))
            {
                string display = w.DisplayText ?? "";
                string yomi = string.IsNullOrEmpty(w.YomiText) ? display : w.YomiText;

                string r = display switch
                {
                    "は" => "wa",   // partikel
                    "へ" => "e",
                    "を" => "o",
                    _ => HasJapanese(display) ? KanaToRomaji(yomi) : display,
                };
                r = r.Trim();
                if (r.Length == 0) continue;

                bool punct = r.Length == 1 && (char.IsPunctuation(r[0]) || char.IsSymbol(r[0]));
                if (sb.Length > 0 && sb[^1] != ' ' && !punct) sb.Append(' ');
                sb.Append(r);
            }
        }
        return CleanSpaces(sb.ToString());
    }

    private static string CleanSpaces(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (char c in s)
        {
            if (c == ' ' && sb.Length > 0 && sb[^1] == ' ') continue;
            sb.Append(c);
        }
        return sb.ToString().Trim();
    }

    /// <summary>Cara lama: Microsoft IME Jepang (jika terpasang) + tabel kana.</summary>
    private static string ToRomajiIme(string line)
    {

        var sb = new StringBuilder();
        foreach (var token in Tokenize(line))
        {
            string piece = token;
            if (piece.Any(IsKanji) && Ime != null)
            {
                try
                {
                    if (Ime.GetPhonetic(piece, 1, -1, out var reading) == 0 && !string.IsNullOrEmpty(reading))
                        piece = reading;
                }
                catch { }
            }

            // Partikel は/へ di akhir kelompok kata dibaca "wa"/"e"
            if (token.Length > 1 && token.Any(IsKanji) && piece.Length > 0)
            {
                if (token[^1] == 'は' && piece[^1] == 'は') piece = piece[..^1] + "わ";
                else if (token[^1] == 'へ' && piece[^1] == 'へ') piece = piece[..^1] + "え";
            }
            else if (token == "は") piece = "わ";

            string r = KanaToRomaji(piece).Trim();
            if (r.Length == 0) continue;
            if (sb.Length > 0 && sb[^1] != ' ' && !char.IsPunctuation(r[0])) sb.Append(' ');
            sb.Append(r);
        }
        return sb.ToString();
    }

    /// <summary>
    /// Potong baris jadi kelompok kata sederhana: kanji + hiragana yang mengikutinya,
    /// rangkaian katakana, dan teks latin. Memberi spasi agar romaji mudah dibaca.
    /// </summary>
    private static IEnumerable<string> Tokenize(string s)
    {
        var cur = new StringBuilder();
        int prev = -1; // 0 = kanji, 1 = hiragana, 2 = katakana, 3 = lain
        foreach (char c in s)
        {
            int kind = IsKanji(c) ? 0 : c is >= '぀' and <= 'ゟ' ? 1 : (c is >= '゠' and <= 'ヿ') ? 2 : 3;
            bool split =
                cur.Length > 0 &&
                ((kind == 0 && prev != 0) ||            // kanji baru setelah kana/latin
                 (kind == 2 && prev != 2) ||            // katakana baru
                 (kind != 2 && prev == 2 && c != 'ー') ||
                 (kind == 3 && prev != 3) ||
                 (kind != 3 && prev == 3) ||
                 char.IsWhiteSpace(c));
            if (split)
            {
                yield return cur.ToString();
                cur.Clear();
            }
            if (!char.IsWhiteSpace(c)) cur.Append(c);
            prev = kind;
        }
        if (cur.Length > 0) yield return cur.ToString();
    }

    // ------------------------------------------------------------------
    // Kana → romaji (Hepburn)
    // ------------------------------------------------------------------
    private static readonly Dictionary<string, string> Table = BuildTable();

    private static Dictionary<string, string> BuildTable()
    {
        var t = new Dictionary<string, string>
        {
            ["あ"] = "a", ["い"] = "i", ["う"] = "u", ["え"] = "e", ["お"] = "o",
            ["か"] = "ka", ["き"] = "ki", ["く"] = "ku", ["け"] = "ke", ["こ"] = "ko",
            ["さ"] = "sa", ["し"] = "shi", ["す"] = "su", ["せ"] = "se", ["そ"] = "so",
            ["た"] = "ta", ["ち"] = "chi", ["つ"] = "tsu", ["て"] = "te", ["と"] = "to",
            ["な"] = "na", ["に"] = "ni", ["ぬ"] = "nu", ["ね"] = "ne", ["の"] = "no",
            ["は"] = "ha", ["ひ"] = "hi", ["ふ"] = "fu", ["へ"] = "he", ["ほ"] = "ho",
            ["ま"] = "ma", ["み"] = "mi", ["む"] = "mu", ["め"] = "me", ["も"] = "mo",
            ["や"] = "ya", ["ゆ"] = "yu", ["よ"] = "yo",
            ["ら"] = "ra", ["り"] = "ri", ["る"] = "ru", ["れ"] = "re", ["ろ"] = "ro",
            ["わ"] = "wa", ["ゐ"] = "i", ["ゑ"] = "e", ["を"] = "o", ["ん"] = "n",
            ["が"] = "ga", ["ぎ"] = "gi", ["ぐ"] = "gu", ["げ"] = "ge", ["ご"] = "go",
            ["ざ"] = "za", ["じ"] = "ji", ["ず"] = "zu", ["ぜ"] = "ze", ["ぞ"] = "zo",
            ["だ"] = "da", ["ぢ"] = "ji", ["づ"] = "zu", ["で"] = "de", ["ど"] = "do",
            ["ば"] = "ba", ["び"] = "bi", ["ぶ"] = "bu", ["べ"] = "be", ["ぼ"] = "bo",
            ["ぱ"] = "pa", ["ぴ"] = "pi", ["ぷ"] = "pu", ["ぺ"] = "pe", ["ぽ"] = "po",
            ["ゔ"] = "vu",
            ["ぁ"] = "a", ["ぃ"] = "i", ["ぅ"] = "u", ["ぇ"] = "e", ["ぉ"] = "o",
            ["ゃ"] = "ya", ["ゅ"] = "yu", ["ょ"] = "yo", ["ゎ"] = "wa",
            // gabungan (yōon)
            ["きゃ"] = "kya", ["きゅ"] = "kyu", ["きょ"] = "kyo",
            ["しゃ"] = "sha", ["しゅ"] = "shu", ["しょ"] = "sho", ["しぇ"] = "she",
            ["ちゃ"] = "cha", ["ちゅ"] = "chu", ["ちょ"] = "cho", ["ちぇ"] = "che",
            ["にゃ"] = "nya", ["にゅ"] = "nyu", ["にょ"] = "nyo",
            ["ひゃ"] = "hya", ["ひゅ"] = "hyu", ["ひょ"] = "hyo",
            ["みゃ"] = "mya", ["みゅ"] = "myu", ["みょ"] = "myo",
            ["りゃ"] = "rya", ["りゅ"] = "ryu", ["りょ"] = "ryo",
            ["ぎゃ"] = "gya", ["ぎゅ"] = "gyu", ["ぎょ"] = "gyo",
            ["じゃ"] = "ja", ["じゅ"] = "ju", ["じょ"] = "jo", ["じぇ"] = "je",
            ["びゃ"] = "bya", ["びゅ"] = "byu", ["びょ"] = "byo",
            ["ぴゃ"] = "pya", ["ぴゅ"] = "pyu", ["ぴょ"] = "pyo",
            // bunyi asing (umumnya di katakana)
            ["ふぁ"] = "fa", ["ふぃ"] = "fi", ["ふぇ"] = "fe", ["ふぉ"] = "fo",
            ["てぃ"] = "ti", ["でぃ"] = "di", ["とぅ"] = "tu", ["どぅ"] = "du",
            ["うぃ"] = "wi", ["うぇ"] = "we", ["うぉ"] = "wo",
            ["ゔぁ"] = "va", ["ゔぃ"] = "vi", ["ゔぇ"] = "ve", ["ゔぉ"] = "vo",
            ["つぁ"] = "tsa", ["つぃ"] = "tsi", ["つぇ"] = "tse", ["つぉ"] = "tso",
            ["いぇ"] = "ye",
        };
        return t;
    }

    private static string KanaToRomaji(string text)
    {
        // Katakana → hiragana agar cukup satu tabel
        var h = new StringBuilder(text.Length);
        foreach (char c in text)
            h.Append(c is >= 'ァ' and <= 'ヶ' ? (char)(c - 0x60) : c);
        string s = h.ToString();

        var sb = new StringBuilder();
        bool geminate = false; // っ: gandakan konsonan berikutnya
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (c == 'っ') { geminate = true; continue; }
            if (c == 'ー')
            {
                // perpanjang vokal terakhir
                char last = sb.Length > 0 ? sb[^1] : '\0';
                if ("aiueo".IndexOf(last) >= 0) sb.Append(last);
                continue;
            }

            string? roma = null;
            int used = 1;
            if (i + 1 < s.Length && Table.TryGetValue(s.Substring(i, 2), out var two)) { roma = two; used = 2; }
            else if (Table.TryGetValue(c.ToString(), out var one)) roma = one;

            if (roma == null)
            {
                geminate = false;
                sb.Append(c switch { '、' => ",", '。' => ".", '「' or '」' or '『' or '』' => "\"", '！' => "!", '？' => "?", '　' => " ", '・' => " ", _ => c.ToString() });
                continue;
            }

            if (geminate)
            {
                sb.Append(roma.StartsWith("ch") ? 't' : roma[0]);
                geminate = false;
            }

            // ん sebelum vokal/y → n'
            if (roma == "n" && i + used < s.Length && Table.TryGetValue(s[i + used].ToString(), out var next) &&
                next.Length > 0 && "aiueoy".IndexOf(next[0]) >= 0)
                roma = "n'";

            sb.Append(roma);
            i += used - 1;
        }
        return sb.ToString();
    }
}
