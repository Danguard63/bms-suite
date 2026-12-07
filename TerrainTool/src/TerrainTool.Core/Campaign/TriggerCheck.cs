using System.Globalization;
using System.Text.RegularExpressions;

namespace TerrainTool.Core.Campaign;

/// <summary>A problem in a campaign trigger file (.tri): level, physical line (1-based, 0 = the whole file), message.</summary>
public sealed record TriIssue(IssueLevel Level, int Line, string Message);

/// <summary>What the campaign has, to check the numbers a .tri uses (null = not checked).</summary>
public sealed class TriContext
{
    /// <summary>Objective CampIds.</summary>
    public HashSet<int>? Objectives { get; init; }
    /// <summary>Unit CampIds.</summary>
    public HashSet<int>? Units { get; init; }
    /// <summary>Team indexes present in the .tea.</summary>
    public HashSet<int>? Teams { get; init; }

    public static TriContext From(CampaignDoc d) => new()
    {
        Objectives = d.Objectives.Select(o => (int)o.CampId).ToHashSet(),
        Units = d.Units?.Units.Select(u => (int)u.CampId).ToHashSet(),
        Teams = d.Teams?.Teams.Select(t => t.Index).ToHashSet(),
    };
}

/// <summary>
/// Checks a campaign trigger file (.tri): the init section up to #ENDINIT, then the script up to #ENDSCRIPT, with the rules
/// BMS 4.38 follows (tested on the campaign files of the 4.38 theaters). Errors are what stops or crashes BMS; warnings are
/// lines that don't do what they seem to (ignored, always true / false); info are notes.
/// </summary>
public static class TriggerCheck
{
    private static readonly CultureInfo Ci = CultureInfo.InvariantCulture;
    private static readonly Regex Num = new(@"^[+-]?\d", RegexOptions.Compiled);
    private static readonly string[] Ops = { "G", ">=", "L", "<=" };
    private static readonly string[] Relations = { "NoRelations", "Allied", "Friendly", "Neutral", "Hostile", "War" };
    public const int MaxDepth = 9;

    // token kinds of a keyword's parameters: n = number, t = team number, o = objective CampId, u = unit CampId,
    // e = event number, p = 0..100 priority, op = operator, s = side (F or other), rel = relation, any = anything
    private sealed record Spec(int Min, int Max, string[] Kinds);
    private static Spec S(params string[] k) => new(k.Length + 1, k.Length + 1, k);

    private static readonly Dictionary<string, Spec> Conditions = new()
    {
        ["#IF_EVENT_PLAYED"] = S("e"), ["#IF_NOT_EVENT_PLAYED"] = S("e"),
        ["#IF_MAIN_TARGET"] = S("s", "o"), ["#IF_NOT_MAIN_TARGET"] = S("s", "o"),
        ["#IF_TROOPS_COMMITTED"] = S("s", "o"), ["#IF_NOT_TROOPS_COMMITTED"] = S("s", "o"),
        ["#IF_CONTROLLED"] = new(3, int.MaxValue, new[] { "t", "andor", "o*" }), ["#IF_NOT_CONTROLLED"] = new(3, int.MaxValue, new[] { "t", "andor", "o*" }),
        ["#IF_INITIATIVE"] = S("t", "op", "n"), ["#IF_SUPPLY"] = S("t", "op", "n"), ["#IF_REINFORCEMENT"] = S("t", "op", "n"),
        ["#IF_PLAYER_DIFFICULTY"] = S("op", "n"), ["#IF_PRI_CONTROLLED_LT"] = S("s", "n"),
        ["#IF_ON_OFFENSIVE"] = S("t"), ["#IF_FORCE_RATIO"] = S("any", "t", "t", "op", "n"),
        ["#IF_BORDOM_HOURS"] = S("n"), ["#IF_CAMPAIGN_DAY"] = S("op", "n"),
        ["#IF_RANDOM_CHANCE"] = new(2, 4, new[] { "n", "n", "n" }),
    };

    private static readonly Dictionary<string, Spec> Actions = new()
    {
        ["#DO_EVENT"] = S("ev"), ["#RESET_EVENT"] = S("ev"), ["#CLEAR_EVENT"] = S("ev"),
        ["#PLAY_MOVIE"] = S("n"), ["#END_GAME"] = S("n"), ["#RESET_BORDOM_TIMEOUT"] = S(),
        ["#CHANGE_RELATIONS"] = S("t", "t", "rel"), ["#SHIFT_INITIATIVE"] = S("t", "t", "n"),
        ["#SET_MINIMUM_SUPPLIES"] = S("t", "n", "n", "n"),
        ["#SET_PAK_PRIORITY"] = S("t", "o", "p"), ["#SET_PAK_PRIORITY_AIR"] = S("t", "o", "p"), ["#SET_PAK_PRIORITY_GND"] = S("t", "o", "p"),
        ["#RESET_PAK_PRIORITY"] = S("t", "o"),
        ["#ACTIVATE_UNITS"] = new(1, int.MaxValue, new[] { "u*" }), ["#SUPPLY_UNITS"] = new(1, int.MaxValue, new[] { "u*" }),
        ["#DO_MONOLOG"] = new(1, int.MaxValue, new[] { "any*" }),
    };

    private static readonly HashSet<string> NoEffect = new() { "#SET_TEMPO", "#CHANGE_PRIORITIES", "#POST_MESSAGE" };
    private static readonly HashSet<string> InitOnly = new() { "#SET_EVENT", "#BULLSEYE_X", "#BULLSEYE_Y", "#FLOT_SORTDIRECTION", "#FLOT_DRAWDISTANCE" };

    /// <summary>Tokens of a line as BMS splits it: space / tab, everything from the first token containing '/' dropped.</summary>
    public static List<string> Tokens(string line)
    {
        var res = new List<string>();
        foreach (var t in line.Split(new[] { ' ', '\t', '\r' }, StringSplitOptions.RemoveEmptyEntries))
        {
            if (t.Contains('/')) break;
            res.Add(t);
        }
        return res;
    }

    private static int Lead(string s)
    {
        var m = Regex.Match(s, @"^[+-]?\d+");
        return m.Success && int.TryParse(m.Value, NumberStyles.Integer, Ci, out int v) ? v : 0;
    }

    public static List<TriIssue> Check(string text, TriContext? ctx = null)
    {
        var res = new List<TriIssue>();
        void Add(IssueLevel l, int line, string msg) => res.Add(new TriIssue(l, line, msg));
        var raw = text.Replace("\r\n", "\n").Split('\n');

        // #TOTAL_EVENTS (ReadNumberOfEvents): any line containing it with exactly 2 tokens and a value below 32768
        int total = -1, totalLine = 0;
        for (int i = 0; i < raw.Length && total < 0; i++)
        {
            if (!raw[i].Contains("#TOTAL_EVENTS")) continue;
            var t = Tokens(raw[i]);
            if (t.Count == 2 && Num.IsMatch(t[1]) && Lead(t[1]) is int v && v >= 0 && v < 0x8000) { total = v; totalLine = i + 1; }
        }
        if (total < 0) Add(IssueLevel.Error, 0, "No valid '#TOTAL_EVENTS <n>' line: BMS stops when it reads the file.");
        else if (totalLine > 500) Add(IssueLevel.Error, totalLine, "#TOTAL_EVENTS must be within the first 500 lines, BMS stops looking after that.");
        int tot = Math.Max(total, 0);

        // runtime start: first line whose first token is #ENDINIT; init readers need the exact line "#ENDINIT"
        int initEnd = Array.FindIndex(raw, l => Tokens(l) is { Count: > 0 } t && t[0] == "#ENDINIT");
        int exactInit = Array.FindIndex(raw, l => l.TrimEnd('\r') == "#ENDINIT");
        if (initEnd < 0) Add(IssueLevel.Error, 0, "No #ENDINIT line: none of the script runs, and the init readers loop to the end of the file.");
        else if (exactInit < 0) Add(IssueLevel.Error, initEnd + 1, "#ENDINIT must be alone on its line, at the start, without spaces or a comment: otherwise the init reader runs past the end of the file.");

        // init section (old C reader: column 0, a space before the number)
        int initLast = initEnd < 0 ? raw.Length : initEnd;
        for (int i = 0; i < initLast; i++)
        {
            string l = raw[i].TrimEnd('\r');
            string tr = l.TrimStart();
            string? kw = new[] { "#SET_EVENT", "#RESET_EVENT", "#CLEAR_EVENT" }.FirstOrDefault(k => tr.StartsWith(k, StringComparison.Ordinal));
            if (kw != null)
            {
                if (tr.Length != l.Length) { Add(IssueLevel.Warning, i + 1, $"{kw} is not at the start of the line (column 0): the init reader doesn't apply it."); continue; }
                int sp = l.IndexOf(' ');
                if (sp < 0) { Add(IssueLevel.Error, i + 1, $"{kw}: the number must follow a space, not a tab (BMS crashes reading it)."); continue; }
                string after = l[(sp + 1)..].TrimStart();
                if (!Num.IsMatch(after)) { Add(IssueLevel.Warning, i + 1, $"{kw}: no number after it, it is read as event 0."); continue; }
                int e = Lead(after);
                if (kw == "#SET_EVENT" && total >= 0 && e >= total)
                    Add(IssueLevel.Error, i + 1, $"#SET_EVENT {e}: events go from 0 to {total - 1} (#TOTAL_EVENTS {total}): BMS stops here.");
                continue;
            }
            var t = Tokens(l);
            if (t.Count == 0) continue;
            if (t[0] == "#SET_TEMPO") Add(IssueLevel.Info, i + 1, "#SET_TEMPO has no effect in BMS 4.38.");
            else if (t[0] == "#FLOT_SORTDIRECTION" && (t.Count != 2 || !Num.IsMatch(t[1]) || Lead(t[1]) is not (0 or 1)))
                Add(IssueLevel.Warning, i + 1, "#FLOT_SORTDIRECTION takes 0 or 1: this line is ignored.");
            else if (t[0] is "#BULLSEYE_X" or "#BULLSEYE_Y" or "#FLOT_DRAWDISTANCE" && (t.Count != 2 || !Num.IsMatch(t[1])))
                Add(IssueLevel.Warning, i + 1, $"{t[0]} takes one number: this line is ignored.");
        }

        // #ENDSCRIPT: the runtime reader loops on end of file without it
        int endScript = Array.FindIndex(raw, l => Tokens(l).Count > 0 && l.Contains("#ENDSCRIPT"));
        if (endScript < 0) Add(IssueLevel.Error, 0, "No #ENDSCRIPT line: the runtime reader loops at the end of the file and BMS stops.");
        if (initEnd < 0) return res;

        // runtime script
        var open = new Stack<(string Kw, int Line)>();
        bool deepReported = false;
        int last = endScript < 0 ? raw.Length : endScript;
        for (int i = initEnd + 1; i < last; i++)
        {
            int ln = i + 1;
            string l = raw[i];
            var first = l.Split(new[] { ' ', '\t', '\r' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
            if (first != null && first.StartsWith('#') && first.Contains('/'))
            {
                Add(IssueLevel.Warning, ln, $"'{first}': a keyword glued to a comment ('/') is dropped with the comment, so the whole line is ignored.");
                continue;
            }
            var t = Tokens(l);
            if (t.Count == 0) continue;
            string k = t[0];
            if (k == "#ENDSCRIPT") break;
            if (k.Contains("#IF"))
            {
                open.Push((k, ln));
                if (open.Count > MaxDepth && !deepReported)
                {
                    Add(IssueLevel.Error, ln, $"More than {MaxDepth} nested #IF: BMS stops the whole check here, the lines after it never run.");
                    deepReported = true;
                }
                CheckCondition(t, ln, tot, total >= 0, ctx, open, Add);
                continue;
            }
            if (k == "#ELSE") { if (open.Count == 0) Add(IssueLevel.Info, ln, "#ELSE outside any #IF: ignored."); continue; }
            if (k == "#ENDIF") { if (open.Count == 0) Add(IssueLevel.Info, ln, "#ENDIF without an #IF: ignored."); else open.Pop(); continue; }
            if (k is "#ENDINIT" or "#TOTAL_EVENTS") continue;
            if (NoEffect.Contains(k)) { Add(IssueLevel.Info, ln, $"{k} has no effect in BMS 4.38."); continue; }
            if (InitOnly.Contains(k))
            {
                Add(IssueLevel.Warning, ln, k == "#SET_EVENT" ? "#SET_EVENT only works before #ENDINIT; in the script use #DO_EVENT." : $"{k} is only read before #ENDINIT: ignored here.");
                continue;
            }
            if (!Actions.TryGetValue(k, out var spec)) { Add(IssueLevel.Warning, ln, $"'{k}' is unrecognized: BMS ignores the line."); continue; }
            if (t.Count < spec.Min || t.Count > spec.Max)
            {
                Add(IssueLevel.Warning, ln, $"{k} takes {Words(spec)}: with {t.Count - 1} BMS ignores the line.");
                continue;
            }
            CheckParams(t, spec, ln, tot, total >= 0, ctx, Add, action: true);
        }
        foreach (var (kw, line) in open) Add(IssueLevel.Warning, line, $"{kw} has no #ENDIF.");
        return res.OrderBy(r => r.Line).ToList();
    }

    private static string Words(Spec s) => s.Max == int.MaxValue ? $"at least {s.Min - 1} values" : s.Min == s.Max ? $"{s.Min - 1} value{(s.Min == 2 ? "" : "s")}" : $"{s.Min - 1} to {s.Max - 1} values";

    private static void CheckCondition(List<string> t, int ln, int total, bool totalKnown, TriContext? ctx, Stack<(string Kw, int Line)> open, Action<IssueLevel, int, string> add)
    {
        string k = t[0];
        if (!Conditions.TryGetValue(k, out var spec)) { add(IssueLevel.Warning, ln, $"'{k}' is not a condition BMS knows: the block always runs (always true)."); return; }
        if (t.Count < spec.Min || t.Count > spec.Max) { add(IssueLevel.Warning, ln, $"{k} takes {Words(spec)}: with {t.Count - 1} BMS skips the test and the block is always true."); return; }
        if (k is "#IF_CONTROLLED" or "#IF_NOT_CONTROLLED" && t[2] is not ("A" or "AND" or "O" or "OR"))
        {
            add(IssueLevel.Warning, ln, $"{k}: '{t[2]}' must be AND, A, OR or O; otherwise the block is always true.");
            return;
        }
        if (!CheckParams(t, spec, ln, total, totalKnown, ctx, add, action: false)) return;
        if (totalKnown && k is "#IF_EVENT_PLAYED" or "#IF_NOT_EVENT_PLAYED" && Lead(t[1]) >= total)
            add(IssueLevel.Warning, ln, k == "#IF_EVENT_PLAYED"
                ? $"Event {Lead(t[1])} is not below #TOTAL_EVENTS {total}: always false."
                : $"Event {Lead(t[1])} is not below #TOTAL_EVENTS {total}: always true (it can never be played).");
        if (k == "#IF_RANDOM_CHANCE" && !open.Skip(1).Any(o => o.Kw.Contains("EVENT_PLAYED")))
            add(IssueLevel.Info, ln, "#IF_RANDOM_CHANCE is rolled again every 5 game minutes: put it inside an event check (#IF_NOT_EVENT_PLAYED n … #DO_EVENT n) so it happens once.");
    }

    /// <summary>Checks the values of a line; false when something makes the line unusable (a crash or an ignored test).</summary>
    private static bool CheckParams(List<string> t, Spec spec, int ln, int total, bool totalKnown, TriContext? ctx, Action<IssueLevel, int, string> add, bool action)
    {
        string k = t[0];
        bool ok = true;
        for (int i = 1; i < t.Count; i++)
        {
            string kind = spec.Kinds[Math.Min(i - 1, spec.Kinds.Length - 1)];
            if (kind.EndsWith('*')) kind = kind[..^1];
            string v = t[i];
            switch (kind)
            {
                case "any": case "andor": case "s": continue;
                case "op":
                    if (!Ops.Contains(v)) { add(IssueLevel.Warning, ln, $"{k}: operator '{v}' — only G, >=, L, <= work; the test is always false."); ok = false; }
                    continue;
                case "rel":
                    if (Relations.Contains(v)) continue;
                    if (Num.IsMatch(v)) { if (Lead(v) is < 0 or > 5) { add(IssueLevel.Warning, ln, $"{k}: relation {v} is out of range (0-5): ignored."); ok = false; } continue; }
                    string? fix = Relations.FirstOrDefault(r => r.Equals(v, StringComparison.OrdinalIgnoreCase));
                    add(IssueLevel.Error, ln, $"{k}: '{v}' is not a relation BMS knows" + (fix != null ? $" (it is case sensitive: write {fix})" : "") +
                        "; BMS reads it as a number and crashes. Use NoRelations, Allied, Friendly, Neutral, Hostile, War or 0-5.");
                    ok = false; continue;
            }
            if (!Num.IsMatch(v)) { add(IssueLevel.Error, ln, $"{k}: '{v}' is not a number; BMS crashes reading it."); ok = false; continue; }
            int n = Lead(v);
            switch (kind)
            {
                case "t":
                    if (n < 0 || n > 7) { add(IssueLevel.Warning, ln, $"{k}: team {n} — teams go from 0 to 7."); ok = false; }
                    else if (ctx?.Teams != null && !ctx.Teams.Contains(n)) add(IssueLevel.Warning, ln, $"{k}: team {n} is not in this campaign.");
                    break;
                case "o":
                    if (ctx?.Objectives != null && !ctx.Objectives.Contains(n)) add(IssueLevel.Warning, ln, $"{k}: objective {n} is not in this campaign; BMS skips it.");
                    break;
                case "u":
                    if (ctx?.Units != null && !ctx.Units.Contains(n)) add(IssueLevel.Warning, ln, $"{k}: unit {n} is not in this campaign; BMS skips it.");
                    break;
                case "p":
                    if (n is < 0 or > 100) { add(IssueLevel.Warning, ln, $"{k}: priority {n} must be 0-100; BMS ignores the line."); ok = false; }
                    break;
                case "ev":
                    if (totalKnown && (n <= 0 || n >= total)) { add(IssueLevel.Warning, ln, $"{k} {n}: ignored — events in the script go from 1 to {total - 1} (#TOTAL_EVENTS {total})."); ok = false; }
                    break;
            }
        }
        return ok;
    }
}
