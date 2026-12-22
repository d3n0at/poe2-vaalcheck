using System.Text.Json;
using System.Text.RegularExpressions;

namespace VaalCheck;

public sealed class ConvertResult
{
    public required string Text { get; init; }
    public required int TotalLines { get; init; }
    public required List<string> Unmatched { get; init; }
}

public sealed class ItemConverter
{
    private sealed class TemplateEntry
    {
        public required string Uk { get; init; }
        public required string En { get; init; }
        public string? EnOne { get; init; }
    }

    private static readonly Regex PlaceholderRx = new(@"\{(\d+)\}", RegexOptions.Compiled);

    public string Version { get; }
    public string Trigger { get; }
    public int TemplateCount { get; private set; }
    public int ExactCount => _exact.Count;

    private readonly Regex _numSigned;
    private readonly Regex _numPlain;
    private readonly Dictionary<string, string> _exact;
    private readonly List<(string Uk, string En)> _prefixes;
    private readonly List<(string Uk, string En)> _suffixes;
    // Ключ = шаблон, де {n} і вшиті числа («на 20 с») замінено на {}. [0] числа зі знаком, [1] без знака.
    private readonly Dictionary<string, List<(TemplateEntry T, int[] Order, string?[] Lit)>>[] _templates;

    // Розширений опис (Ctrl+Alt+C), вимоги, «Дає уміння», багаторядкові властивості (22.12).
    // Старий словник без цих полів теж працює: списки лишаються порожні.
    private List<(string Uk, string En)> _modTypes = new();
    private List<(string Uk, string En)> _modWraps = new();
    private List<(string Uk, string En)> _modTier = new();
    private Dictionary<string, string> _modTags = new(StringComparer.Ordinal);
    private Dictionary<string, string> _requires = new(StringComparer.Ordinal);
    private Regex? _requiresRx;
    private Regex? _grantsRx;
    private string _grantsEn = "";
    private int _maxLines = 1;
    private readonly List<(Regex Uk, string En, string[] How)> _textRx = new();
    private List<(string Uk, string En)> _nested = new();
    private readonly Dictionary<string, string> _names = new(StringComparer.Ordinal);
    private static readonly Regex IncreasedRx = new(@"^([+-]?\d+(?:[.,]\d+)?)% ", RegexOptions.Compiled);

    private static List<(string Uk, string En)> ReadPairs(JsonElement root, string name)
    {
        var list = new List<(string Uk, string En)>();
        if (root.TryGetProperty(name, out var el))
        {
            foreach (var p in el.EnumerateObject())
            {
                list.Add((p.Name, p.Value.GetString() ?? ""));
            }
        }
        return list;
    }

    private void LoadExtras(JsonElement root)
    {
        _modTypes = ReadPairs(root, "mod_types").OrderByDescending(p => p.Uk.Length).ToList();
        _modWraps = ReadPairs(root, "mod_wraps");
        _modTier = ReadPairs(root, "mod_tier");
        foreach (var (uk, en) in ReadPairs(root, "mod_tags")) _modTags[uk] = en;
        foreach (var (uk, en) in ReadPairs(root, "requires")) _requires[uk] = en;
        if (_requires.Count > 0)
        {
            var words = _requires.Keys.OrderByDescending(k => k.Length).Select(Regex.Escape);
            _requiresRx = new Regex(@"(?<!\w)(" + string.Join("|", words) + @")(?!\w)", RegexOptions.Compiled);
        }
        _nested = ReadPairs(root, "nested");
        foreach (var (uk, en) in ReadPairs(root, "names")) _names[uk.ToLowerInvariant()] = en;
        if (root.TryGetProperty("text_rx", out var tr))
        {
            foreach (var t in tr.EnumerateArray())
            {
                var rx = (t.GetProperty("uk").GetString() ?? "$^").Replace("(?P<", "(?<");
                _textRx.Add((new Regex(rx, RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant),
                    t.GetProperty("en").GetString() ?? "",
                    t.GetProperty("how").EnumerateArray().Select(h => h.GetString() ?? "raw").ToArray()));
            }
        }
        if (root.TryGetProperty("grants", out var g))
        {
            _grantsRx = new Regex(g.GetProperty("uk").GetString() ?? "$^", RegexOptions.Compiled);
            _grantsEn = g.GetProperty("en").GetString() ?? "";
        }
        if (root.TryGetProperty("max_lines", out var ml))
        {
            _maxLines = ml.GetInt32();
        }
    }

    /// <summary>Шаблони з текстом усередині: назва пасивки, назва вміння, вкладена властивість.</summary>
    private string? MatchText(string s)
    {
        foreach (var (rx, en, how) in _textRx)
        {
            var m = rx.Match(s);
            if (!m.Success) continue;
            return PlaceholderRx.Replace(en, q =>
            {
                var i = int.Parse(q.Groups[1].Value);
                var v = m.Groups["a" + i].Value;
                return how[i] == "name" && _names.TryGetValue(v.ToLowerInvariant(), out var n) ? n : v;
            });
        }
        foreach (var (uk, en) in _nested)
        {
            if (!s.StartsWith(uk, StringComparison.Ordinal)) continue;
            var (r, ok) = ConvertLine(s.Substring(uk.Length));
            return ok ? en + r : null;
        }
        return null;
    }

    private (string Result, bool Matched) ConvertHeader(string s)
    {
        var parts = s.Substring(1, s.Length - 2).Trim().Split(" \u2014 ");
        var h = parts[0];
        var wrap = "";
        var ok = true;
        var again = true;
        while (again)
        {
            again = false;
            foreach (var (uk, en) in _modWraps)
            {
                if (h.StartsWith(uk, StringComparison.Ordinal))
                {
                    h = h.Substring(uk.Length);
                    wrap += en;
                    again = true;
                }
            }
        }
        var typed = false;
        foreach (var (uk, en) in _modTypes)
        {
            if (h.StartsWith(uk, StringComparison.Ordinal))
            {
                h = en + h.Substring(uk.Length);
                typed = true;
                break;
            }
        }
        ok &= typed;
        h = h.Replace(" «", " \"").Replace("»", "\"");
        foreach (var (uk, en) in _modTier)
        {
            h = h.Replace(uk, en);
        }
        var res = new List<string> { wrap + h };
        for (int i = 1; i < parts.Length; i++)
        {
            var m = IncreasedRx.Match(parts[i]);
            if (m.Success)
            {
                res.Add(m.Groups[1].Value + "% Increased");
                continue;
            }
            var tags = parts[i].Split(", ");
            for (int k = 0; k < tags.Length; k++)
            {
                if (_modTags.TryGetValue(tags[k], out var en)) tags[k] = en;
                else ok = false;
            }
            res.Add(string.Join(", ", tags));
        }
        return ("{ " + string.Join(" \u2014 ", res) + " }", ok);
    }

    private (string Core, string Tail) CutSuffixes(string s)
    {
        var tail = "";
        var again = true;
        while (again)
        {
            again = false;
            foreach (var (uk, en) in _suffixes)
            {
                if (s.EndsWith(uk, StringComparison.Ordinal))
                {
                    s = s.Substring(0, s.Length - uk.Length);
                    tail = en + tail;
                    again = true;
                    break;
                }
            }
        }
        return (s, tail);
    }

    /// <summary>Кілька рядків поспіль як одна властивість; null, якщо такої нема.</summary>
    private string[]? ConvertBlock(string[] lines, int start, int count)
    {
        var cut = new (string Core, string Tail)[count];
        for (int i = 0; i < count; i++) cut[i] = CutSuffixes(lines[start + i]);
        var joined = string.Join("\n", cut.Select(c => c.Core.Trim()));
        var en = _exact.TryGetValue(joined.ToLowerInvariant(), out var ex) ? ex : MatchTemplate(joined) ?? MatchText(joined);
        if (en is null) return null;
        var res = en.Split('\n');
        for (int i = 0; i < res.Length; i++)
        {
            res[i] += i == res.Length - 1 ? cut[count - 1].Tail : cut[0].Tail;
        }
        return res;
    }

    private static bool CanJoin(string s) => s.Length > 0 && s[0] != '{' && !IsSeparator(s);

    private ItemConverter(
        string version,
        string trigger,
        string numberPattern,
        Dictionary<string, string> exact,
        List<(string Uk, string En)> prefixes,
        List<(string Uk, string En)> suffixes,
        List<TemplateEntry> templates)
    {
        Version = version;
        Trigger = trigger;
        _numSigned = new Regex(numberPattern, RegexOptions.Compiled);
        var plainPattern = ReplaceFirst(numberPattern, "[+-]?", "");
        _numPlain = new Regex(plainPattern, RegexOptions.Compiled);
        _exact = exact;
        _prefixes = prefixes;
        _suffixes = suffixes;
        TemplateCount = templates.Count;
        _templates = new[] { BuildIndex(templates, numberPattern), BuildIndex(templates, plainPattern) };
    }

    public static ItemConverter Load(string path)
    {
        using var fs = File.OpenRead(path);
        using var doc = JsonDocument.Parse(fs);
        var root = doc.RootElement;

        var version = root.TryGetProperty("version", out var vEl) ? (vEl.GetString() ?? "") : "";
        var trigger = root.GetProperty("trigger").GetString()
            ?? throw new InvalidDataException("Missing 'trigger' in dictionary.");
        var numberPattern = root.GetProperty("number_pattern").GetString()
            ?? throw new InvalidDataException("Missing 'number_pattern' in dictionary.");

        var exact = new Dictionary<string, string>(StringComparer.Ordinal);
        if (root.TryGetProperty("exact", out var exEl))
        {
            foreach (var prop in exEl.EnumerateObject())
            {
                var key = prop.Name.ToLowerInvariant();
                exact[key] = prop.Value.GetString() ?? "";
            }
        }

        var prefixes = new List<(string Uk, string En)>();
        if (root.TryGetProperty("prefixes", out var prefEl))
        {
            foreach (var prop in prefEl.EnumerateObject())
            {
                prefixes.Add((prop.Name, prop.Value.GetString() ?? ""));
            }
        }

        var suffixes = new List<(string Uk, string En)>();
        if (root.TryGetProperty("suffixes", out var sufEl))
        {
            foreach (var prop in sufEl.EnumerateObject())
            {
                suffixes.Add((prop.Name, prop.Value.GetString() ?? ""));
            }
        }

        var templates = new List<TemplateEntry>();
        if (root.TryGetProperty("templates", out var tplEl))
        {
            foreach (var item in tplEl.EnumerateArray())
            {
                string? enOne = null;
                if (item.TryGetProperty("en_one", out var oneEl) && oneEl.ValueKind == JsonValueKind.String)
                {
                    enOne = oneEl.GetString();
                }
                templates.Add(new TemplateEntry
                {
                    Uk = item.GetProperty("uk").GetString() ?? "",
                    En = item.GetProperty("en").GetString() ?? "",
                    EnOne = enOne
                });
            }
        }

        var conv = new ItemConverter(version, trigger, numberPattern, exact, prefixes, suffixes, templates);
        conv.LoadExtras(root);
        return conv;
    }

    public bool IsTriggered(string text) =>
        !string.IsNullOrEmpty(text) && text.StartsWith(Trigger, StringComparison.Ordinal);

    private static Dictionary<string, List<(TemplateEntry T, int[] Order, string?[] Lit)>> BuildIndex(
        List<TemplateEntry> templates, string numberPattern)
    {
        var rx = new Regex(@"\{(\d+)\}|" + numberPattern, RegexOptions.Compiled);
        var index = new Dictionary<string, List<(TemplateEntry T, int[] Order, string?[] Lit)>>(StringComparer.Ordinal);
        foreach (var t in templates)
        {
            var order = new List<int>();
            var lit = new List<string?>();
            var key = rx.Replace(t.Uk, m =>
            {
                var ph = m.Groups[1].Success;
                order.Add(ph ? int.Parse(m.Groups[1].Value) : -1);
                lit.Add(ph ? null : m.Value);
                return "{}";
            }).ToLowerInvariant();
            if (!index.TryGetValue(key, out var list)) index[key] = list = new();
            list.Add((t, order.ToArray(), lit.ToArray()));
        }
        return index;
    }

    private string? MatchTemplate(string line)
    {
        for (int q = 0; q < 2; q++)
        {
            var rx = q == 0 ? _numSigned : _numPlain;
            var matches = rx.Matches(line);
            if (matches.Count == 0)
            {
                return null;
            }

            if (!_templates[q].TryGetValue(rx.Replace(line, "{}").ToLowerInvariant(), out var list))
            {
                continue;
            }

            // Вшиті числа мають збігтися; більше збігів = точніший шаблон, порівну = перший у словнику.
            var best = -1;
            var bestLit = -1;
            for (int c = 0; c < list.Count; c++)
            {
                int n = 0;
                bool fits = true;
                for (int i = 0; i < list[c].Lit.Length && fits; i++)
                {
                    if (list[c].Lit[i] is not { } want) continue;
                    if (want == matches[i].Value) n++;
                    else fits = false;
                }
                if (fits && n > bestLit)
                {
                    best = c;
                    bestLit = n;
                }
            }
            if (best < 0)
            {
                continue;
            }

            var tpl = list[best].T;
            var args = new Dictionary<int, string>();
            for (int i = 0; i < matches.Count; i++)
            {
                if (list[best].Order[i] >= 0) args.TryAdd(list[best].Order[i], matches[i].Value);
            }

            var en = tpl.En;
            if (tpl.EnOne is not null && args.TryGetValue(0, out var a0) && a0.TrimStart('+') == "1")
            {
                en = tpl.EnOne;
            }

            return PlaceholderRx.Replace(en, m =>
            {
                var idx = int.Parse(m.Groups[1].Value);
                return args.TryGetValue(idx, out var val) ? val : m.Value;
            });
        }

        return null;
    }

    public (string Result, bool Matched) ConvertLine(string s)
    {
        if (string.IsNullOrEmpty(s) || IsSeparator(s))
        {
            return (s, true);
        }

        if (_modTypes.Count > 0 && s[0] == '{' && s[^1] == '}')
        {
            return ConvertHeader(s);
        }

        var lower = s.ToLowerInvariant();
        if (_exact.TryGetValue(lower, out var exactEn))
        {
            return (exactEn, true);
        }

        foreach (var (uk, en) in _prefixes)
        {
            if (s.StartsWith(uk, StringComparison.Ordinal))
            {
                var rest = s.Substring(uk.Length);
                if (en == "Requires: " && _requiresRx is not null)
                {
                    return (en + _requiresRx.Replace(rest, m => _requires[m.Groups[1].Value]), true);
                }
                if (en == "Grants Skill: " && _grantsRx is not null)
                {
                    var g = _grantsRx.Match(rest);
                    return (en + (g.Success ? _grantsEn.Replace("{1}", g.Groups[1].Value).Replace("{2}", g.Groups[2].Value) : rest), true);
                }
                if (_exact.TryGetValue(rest.ToLowerInvariant(), out var restEn))
                {
                    return (en + restEn, true);
                }
                return (en + rest, true);
            }
        }

        foreach (var (uk, en) in _suffixes)
        {
            if (s.EndsWith(uk, StringComparison.Ordinal))
            {
                var (core, ok) = ConvertLine(s.Substring(0, s.Length - uk.Length));
                return (core + en, ok);
            }
        }

        var tpl = MatchTemplate(s) ?? MatchText(s);
        return tpl is not null ? (tpl, true) : (s, false);
    }

    public ConvertResult? ConvertText(string input)
    {
        if (!IsTriggered(input))
        {
            return null;
        }

        var lines = input.Replace("\r\n", "\n").Split('\n');
        var output = new List<string>(lines.Length + 4);
        var unmatched = new List<string>();

        bool inFirstBlock = true;
        bool seenRarity = false;

        for (int i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            if (IsSeparator(line))
            {
                inFirstBlock = false;
            }

            if (CanJoin(line))
            {
                int n = 1;
                while (n < _maxLines && i + n < lines.Length && CanJoin(lines[i + n])) n++;
                string[]? got = null;
                while (n > 1 && (got = ConvertBlock(lines, i, n)) is null) n--;
                if (got is not null)
                {
                    output.AddRange(got);
                    i += n - 1;
                    continue;
                }
            }

            var (converted, ok) = ConvertLine(line);
            output.Add(converted);

            if (inFirstBlock && converted.StartsWith("Rarity:", StringComparison.Ordinal))
            {
                seenRarity = true;
                continue;
            }

            if (!ok)
            {
                // Рядки першого блоку після Rarity (назва й базовий тип) уже англійською, у журнал не пишемо
                if (!(inFirstBlock && seenRarity))
                {
                    unmatched.Add(line);
                }
            }
        }

        return new ConvertResult
        {
            Text = string.Join("\r\n", output),
            TotalLines = lines.Length,
            Unmatched = unmatched
        };
    }

    private static bool IsSeparator(string s)
    {
        if (s.Length == 0) return false;
        for (int i = 0; i < s.Length; i++)
        {
            if (s[i] != '-') return false;
        }
        return true;
    }

    private static string ReplaceFirst(string text, string search, string replace)
    {
        int pos = text.IndexOf(search, StringComparison.Ordinal);
        return pos < 0 ? text : text.Substring(0, pos) + replace + text.Substring(pos + search.Length);
    }
}
