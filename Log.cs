// The lasting log and the transcript reader. No screen in here.
// Folder %USERPROFILE%\.tally: usage.jsonl is the truth (append only), state.json only saves time and can be deleted.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using Json = System.Collections.Generic.Dictionary<string, object>;

// One answer: numbers, model, folder, session and time. Never any prompt or answer text.
class Row {
    public string Id, At, Model, Folder, Session;
    public long In, Cache, Write, WriteLong, Out;
    public void Grow(long i, long c, long w, long l, long o) {
        In = Math.Max(In, i); Cache = Math.Max(Cache, c); Write = Math.Max(Write, w); WriteLong = Math.Max(WriteLong, l); Out = Math.Max(Out, o);
    }
    public string Line() { return Text.Join(Id, At, Model, Folder, Session, In, Cache, Write, WriteLong, Out); }
}

class DayTotal { public string Day, Model, Group; public long Tokens, Answers; public double Cost; }

// One JSON array per line, written and read without a JSON library: 115,000 lines load at every start.
static class Text {
    public static string Join(params object[] v) {
        return "[" + string.Join(",", v.Select(x => x is string ? Quote((string)x) : Convert.ToString(x, CultureInfo.InvariantCulture))) + "]";
    }
    static string Quote(string s) {
        var b = new StringBuilder("\"");
        foreach (char c in s) if (c == '"' || c == '\\') b.Append('\\').Append(c); else if (c < ' ') b.Append("\\u").Append(((int)c).ToString("x4")); else b.Append(c);
        return b.Append('"').ToString();
    }
    // null = not a whole line
    public static string[] Cut(string s) {
        s = s.TrimEnd(',');
        int end = s.Length - 1, i = 1, j;
        if (end < 1 || s[0] != '[' || s[end] != ']') return null;
        var r = new List<string>(10);
        while (i < end) {
            if (s[i] == '"') {
                bool esc = false;
                for (j = i + 1; j < end && s[j] != '"'; j++) if (s[j] == '\\') { esc = true; j++; }
                if (j >= end) return null;
                var v = s.Substring(i + 1, j - i - 1);
                try { r.Add(esc ? Regex.Unescape(v) : v); } catch (ArgumentException) { return null; }
                i = j + 1;
            } else {
                j = s.IndexOf(',', i, end - i); if (j < 0) j = end;
                r.Add(s.Substring(i, j - i)); i = j;
            }
            if (i < end && s[i++] != ',') return null;
        }
        return r.ToArray();
    }
}

static class Price {
    // USD per million tokens: input, output, cache read, cache write, 1-hour cache write. Public API prices of 2026-12-23,
    // platform.claude.com/docs/en/about-claude/pricing and developers.openai.com/api/docs/pricing.
    // ponytail: today's price for all days, long-prompt surcharge only for Haiku. It is an estimate, never a bill.
    static readonly Dictionary<string, double[]> Rates = new Dictionary<string, double[]> {
        {"claude-fable-5-2", R(8,40,.2,10,16)}, {"claude-fable-5-1", R(10,50,.25,12.5,20)}, {"claude-fable-5", R(10,50,1,12.5,20)},
        {"claude-opus-5-6", R(4,20,.2,5,8)}, {"claude-opus-5-5", R(4,20,.2,5,8)}, {"claude-opus-5", R(5,25,.5,6.25,10)},
        {"claude-opus-4-8", R(5,25,.5,6.25,10)}, {"claude-opus-4-7", R(5,25,.5,6.25,10)}, {"claude-opus-4-6", R(5,25,.5,6.25,10)}, {"claude-opus-4-5", R(5,25,.5,6.25,10)},
        {"claude-sonnet-5-6", R(2,10,.1,2.5,4)}, {"claude-sonnet-5-5", R(2,10,.1,2.5,4)}, {"claude-sonnet-5", R(2,10,.2,2.5,4)},
        {"claude-sonnet-4-6", R(3,15,.3,3.75,6)}, {"claude-sonnet-4-5", R(3,15,.3,3.75,6)},
        {"claude-haiku-5-5", R(.1,.5,.01,.125,.2)}, {"claude-haiku-4-5", R(1,5,.1,1.25,2)},
        {"gpt-6.3-astra", R(8,40,.4,10,20)}, {"gpt-6.2-astra", R(8,40,.4,10,20)}, {"gpt-6-astra", R(10,50,1,12.5,25)},
        {"gpt-6.2-sol", R(2,10,.1,2.5,5)}, {"gpt-6.1-sol", R(2,10,.1,2.5,5)}, {"gpt-6-sol", R(2,10,.2,2.5,5)}, {"gpt-5.6-sol", R(5,30,.5,6.25,12.5)}, {"gpt-5.6-terra", R(2,12,.2,2.5,5)}, {"gpt-5.5", R(5,30,.5,5,5)},
        {"gpt-6.1-terra", R(1,5,.05,1.25,2.5)}, {"gpt-6-luna", R(.1,.5,.01,.125,.25)} };
    static double[] R(params double[] r) { return r; }
    static readonly Dictionary<string, double[]> known = new Dictionary<string, double[]>();   // also holds dated names and unknown models
    static double[] Rate(string model) {
        double[] r;
        lock (known) if (!known.TryGetValue(model, out r)) { Rates.TryGetValue(Regex.Replace(model, @"-20\d{6}$", ""), out r); known[model] = r; }
        return r;
    }
    public static bool Known(string model) { return Rate(model) != null; }
    public static double Of(string model, long i, long c, long w, long l, long o) {
        var r = Rate(model); if (r == null) return 0;
        l = Math.Min(l, w);
        double usd = (i * r[0] + o * r[1] + c * r[2] + (w - l) * r[3] + l * r[4]) / 1e6;
        return model.StartsWith("claude-haiku-5-5", StringComparison.Ordinal) && i + c + w > 100000 ? usd * 5 : usd;
    }
}

// Codex packs older sessions as .jsonl.zst. Windows has an unpacker for that inside: the library behind its own tar.exe (libarchive with zstd).
class Unpack : IDisposable {
    const string Lib = "archiveint.dll"; const CallingConvention C = CallingConvention.Cdecl;
    [DllImport(Lib, CallingConvention = C)] static extern IntPtr archive_read_new();
    [DllImport(Lib, CallingConvention = C)] static extern int archive_read_support_filter_zstd(IntPtr a);
    [DllImport(Lib, CallingConvention = C)] static extern int archive_read_support_format_raw(IntPtr a);
    [DllImport(Lib, CallingConvention = C, CharSet = CharSet.Unicode)] static extern int archive_read_open_filename_w(IntPtr a, string path, UIntPtr block);
    [DllImport(Lib, CallingConvention = C)] static extern int archive_read_next_header(IntPtr a, out IntPtr entry);
    [DllImport(Lib, CallingConvention = C)] static extern IntPtr archive_read_data(IntPtr a, IntPtr to, UIntPtr size);
    [DllImport(Lib, CallingConvention = C)] static extern int archive_read_free(IntPtr a);
    readonly IntPtr a;
    public Unpack(string path) {
        a = archive_read_new(); IntPtr entry;
        if (archive_read_support_filter_zstd(a) != 0 || archive_read_support_format_raw(a) != 0 || archive_read_open_filename_w(a, path, (UIntPtr)65536) != 0 || archive_read_next_header(a, out entry) != 0) { Dispose(); throw new InvalidDataException(); }
    }
    public int Read(byte[] to, int at, int size) {
        var pin = GCHandle.Alloc(to, GCHandleType.Pinned);
        try { long n = (long)archive_read_data(a, pin.AddrOfPinnedObject() + at, (UIntPtr)size); if (n < 0) throw new InvalidDataException(); return (int)n; } finally { pin.Free(); }
    }
    public void Dispose() { archive_read_free(a); }
}

class Engine {
    struct Seen { public int In, Cache, Write, WriteLong, Out, Total; }
    class FilePos { public long Pos; public string Session = "", Folder = "", Model = ""; }

    readonly string home, user, oldCache, log, state;
    readonly Dictionary<ulong, Seen> seen = new Dictionary<ulong, Seen>();          // every answer in the log, about 40 bytes each
    readonly List<DayTotal> totals = new List<DayTotal>();
    readonly Dictionary<string, int> index = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
    Dictionary<string, FilePos> files = new Dictionary<string, FilePos>(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> marked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    readonly List<FileSystemWatcher> watchers = new List<FileSystemWatcher>();
    readonly AutoResetEvent wake = new AutoResetEvent(false);
    readonly JavaScriptSerializer json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue, RecursionLimit = 1000 };
    long imported, bytesRead; volatile bool checkAll;
    readonly HashSet<string> failed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    public int Settle = 5000, Gap = 30000, Poll = 60000, Full = 3600000;            // read 5 s after a change, at most every 30 s; look at known files every minute, at all folders every hour
    public readonly ManualResetEvent Quit = new ManualResetEvent(false);

    // what the screen shows; replaced as a whole, never changed in place
    public volatile DayTotal[] Shown = new DayTotal[0];
    public volatile string Since = "", Progress = "", Problem = "";
    public volatile DayTotal[] Complete;                                            // totals for sync: null until the first read is through
    bool starting;
    public DateTime Updated;
    public int Unreadable, Failed;                                                  // lines, and whole files that could not be unpacked
    public event Action Changed = delegate { };

    public Engine(string home, string user, string oldCache) {
        this.home = home; this.user = user; this.oldCache = oldCache;
        log = Path.Combine(home, "usage.jsonl"); state = Path.Combine(home, "state.json");
        try { Shown = ReadState(); } catch (IOException) { }                        // saved totals, on screen before the log is loaded
    }

    // ---- the log ----

    static ulong Hash(string s) { ulong h = 14695981039346656037; foreach (char c in s) { h ^= c; h *= 1099511628211; } return h; }

    public static string Group(string folder) {
        var p = folder.Replace('/', '\\').Split(new[] { '\\' }, StringSplitOptions.RemoveEmptyEntries);
        return p.Length == 0 ? "Unknown" : string.Join("\\", p.Take(3));
    }

    // Counts an answer once. A repeat only counts with what is larger than before. false = nothing new.
    bool Add(Row r) {
        DateTime at;
        if (!DateTime.TryParse(r.At, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out at)) return false;
        ulong id = Hash(r.Id); Seen o; DayTotal t;
        if (seen.TryGetValue(id, out o)) {
            t = totals[o.Total];
            if (r.In <= o.In && r.Cache <= o.Cache && r.Write <= o.Write && r.WriteLong <= o.WriteLong && r.Out <= o.Out) return false;
            t.Tokens -= (long)o.In + o.Cache + o.Write + o.Out; t.Cost -= Price.Of(t.Model, o.In, o.Cache, o.Write, o.WriteLong, o.Out);
            r.Grow(o.In, o.Cache, o.Write, o.WriteLong, o.Out);
        } else {
            string day = at.ToString("yyyy-MM-dd"), group = Group(r.Folder), key = day + "|" + r.Model + "|" + group;
            if (!index.TryGetValue(key, out o.Total)) { index[key] = o.Total = totals.Count; totals.Add(new DayTotal { Day = day, Model = r.Model, Group = group }); }
            t = totals[o.Total]; t.Answers++;
        }
        seen[id] = new Seen { In = Int(r.In), Cache = Int(r.Cache), Write = Int(r.Write), WriteLong = Int(r.WriteLong), Out = Int(r.Out), Total = o.Total };
        t.Tokens += r.In + r.Cache + r.Write + r.Out; t.Cost += Price.Of(t.Model, r.In, r.Cache, r.Write, r.WriteLong, r.Out);
        return true;
    }
    static int Int(long n) { return (int)Math.Min(n, int.MaxValue); }

    void Load() {
        seen.Clear(); totals.Clear(); index.Clear(); Unreadable = 0;
        Directory.CreateDirectory(home);
        using (var f = new FileStream(log, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read)) {
            if (f.Length == 0) { var b = Encoding.UTF8.GetBytes(Text.Join("log started", DateTime.UtcNow.ToString("o")) + "\n"); f.Write(b, 0, b.Length); }
            else { f.Seek(-1, SeekOrigin.End); if (f.ReadByte() != 10) f.WriteByte(10); }   // the last write was cut off: close that line
            f.Flush(true);
        }
        string since = "";                                                          // ponytail: whole log at every start, 0.9 s in the background for 115,000 answers; split by year if that ever hurts
        foreach (var line in File.ReadLines(log)) {
            var c = Text.Cut(line); long[] n;
            if (c != null && c.Length == 2 && since == "") since = c[1];
            else if (c != null && c.Length == 10 && (n = Numbers(c, 5)) != null) Add(new Row { Id = c[0], At = c[1], Model = c[2], Folder = c[3], Session = c[4], In = n[0], Cache = n[1], Write = n[2], WriteLong = n[3], Out = n[4] });
            else if (line != "") Unreadable++;
        }
        Since = since;
        ReadState();
        if (stateLog > new FileInfo(log).Length) { files.Clear(); imported = 0; }    // the log is not the one these positions belong to: read all again
    }
    static long[] Numbers(string[] c, int from) {
        var n = new long[c.Length - from];
        for (int i = 0; i < n.Length; i++) if (!long.TryParse(c[from + i], NumberStyles.None, CultureInfo.InvariantCulture, out n[i])) return null;
        return n;
    }

    // Order matters: log on disk first, then the positions. A crash in between only means reading some bytes twice.
    void Commit(Dictionary<string, Row> found, Dictionary<string, FilePos> ahead) {
        var b = new StringBuilder();
        foreach (var r in found.Values) if (Add(r)) b.Append(r.Line()).Append('\n');
        if (b.Length > 0) using (var f = new FileStream(log, FileMode.Append, FileAccess.Write, FileShare.Read)) {
            var bytes = Encoding.UTF8.GetBytes(b.ToString()); f.Write(bytes, 0, bytes.Length); f.Flush(true);
        }
        foreach (var p in ahead) files[p.Key] = p.Value;
        found.Clear(); ahead.Clear();
        SaveState();
    }

    // ---- state.json: an array with one row per line ----

    long stateLog;
    void SaveState() {
        var lines = new List<string> { Text.Join("state", stateLog = new FileInfo(log).Length, imported) };
        lines.AddRange(totals.Select(t => Text.Join("day", t.Day, t.Model, t.Group, t.Tokens, t.Answers, Math.Round(t.Cost, 6))));
        lines.AddRange(files.Select(f => Text.Join("file", f.Key, f.Value.Pos, f.Value.Session, f.Value.Folder, f.Value.Model)));
        using (var f = new FileStream(state + ".tmp", FileMode.Create)) { var b = Encoding.UTF8.GetBytes("[\n" + string.Join(",\n", lines) + "\n]\n"); f.Write(b, 0, b.Length); f.Flush(true); }
        if (File.Exists(state)) File.Replace(state + ".tmp", state, null); else File.Move(state + ".tmp", state);
    }
    DayTotal[] ReadState() {
        var days = new List<DayTotal>(); files = new Dictionary<string, FilePos>(StringComparer.OrdinalIgnoreCase); stateLog = imported = 0;
        if (!File.Exists(state)) return new DayTotal[0];
        foreach (var line in File.ReadLines(state)) {
            var c = Text.Cut(line); long a, b; double usd;
            if (c == null || c.Length < 3) continue;
            if (c[0] == "state" && long.TryParse(c[1], out a) && long.TryParse(c[2], out b)) { stateLog = a; imported = b; }
            else if (c[0] == "file" && c.Length == 6 && long.TryParse(c[2], out a)) files[c[1]] = new FilePos { Pos = a, Session = c[3], Folder = c[4], Model = c[5] };
            else if (c[0] == "day" && c.Length == 7 && long.TryParse(c[4], out a) && long.TryParse(c[5], out b) && double.TryParse(c[6], NumberStyles.Float, CultureInfo.InvariantCulture, out usd))
                days.Add(new DayTotal { Day = c[1], Model = c[2], Group = c[3], Tokens = a, Answers = b, Cost = usd });
        }
        return days.ToArray();
    }

    // ---- reading ----

    static bool Packed(string path) { return path.EndsWith(".jsonl.zst", StringComparison.OrdinalIgnoreCase); }
    static bool Session(string path) { return path.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase) || Packed(path); }
    // Asks the file itself: the size in the folder listing stays old while a program keeps the file open.
    bool Grown(string path) { FilePos p; try { return !files.TryGetValue(path, out p) || new FileInfo(Long(path)).Length != p.Pos; } catch (IOException) { return false; } catch (UnauthorizedAccessException) { return false; } }
    static string Long(string path) { return @"\\?\" + path; }                       // 129 transcripts have paths of 260 characters and more
    static object Get(object o, string key) { var d = o as Json; object v; return d != null && d.TryGetValue(key, out v) ? v : null; }
    static string Str(object o, string key) { return Get(o, key) as string ?? ""; }
    static string First(params string[] s) { return s.FirstOrDefault(x => x != "") ?? ""; }
    static long Num(object o, params string[] keys) {
        foreach (var k in keys) { var v = Get(o, k); if (v is int || v is long || v is decimal || v is double) try { return Math.Max(0, Convert.ToInt64(v)); } catch (OverflowException) { } }
        return 0;
    }
    static readonly byte[][] ClaudeKeys = Keys("\"assistant\"", "\"usage\""), CodexKeys = Keys("\"token_usage_record\"", "\"session_meta\"", "\"turn_context\"");
    static byte[][] Keys(params string[] k) { return k.Select(Encoding.ASCII.GetBytes).ToArray(); }
    static bool Has(byte[] b, byte[] key, int from, int to) {
        while ((from = Array.IndexOf(b, key[0], from, to - from)) >= 0 && from + key.Length <= to) {
            int j = 1; while (j < key.Length && b[from + j] == key[j]) j++;
            if (j == key.Length) return true;
            from++;
        }
        return false;
    }

    Row Parse(string line, bool codex, FilePos p, string path) {
        object d; try { d = json.DeserializeObject(line); } catch (Exception e) { if (e is ArgumentException || e is InvalidOperationException) { Unreadable++; return null; } throw; }
        if (!codex) {
            var m = Get(d, "message"); var u = Get(m, "usage") as Json; string model = Str(m, "model");
            if (Str(d, "type") != "assistant" || u == null || model == "<synthetic>") return null;
            return new Row { Id = "claude:" + First(Str(m, "id"), Str(d, "uuid")), At = Str(d, "timestamp"), Model = First(model, "Unknown"),
                Folder = First(Str(d, "cwd"), Path.GetFileName(Path.GetDirectoryName(path))), Session = First(Str(d, "sessionId"), Path.GetFileName(path)),
                In = Num(u, "input_tokens"), Cache = Num(u, "cache_read_input_tokens"), Write = Num(u, "cache_creation_input_tokens"),
                WriteLong = Num(Get(u, "cache_creation"), "ephemeral_1h_input_tokens"), Out = Num(u, "output_tokens") };
        }
        var c = Get(d, "payload"); string type = Str(d, "type");
        if (type == "session_meta") { p.Session = Str(c, "id"); p.Folder = Str(c, "cwd"); }
        if (type == "turn_context") { p.Model = First(Str(c, "model"), p.Model); p.Folder = First(Str(c, "cwd"), p.Folder); }
        var g = Get(c, "usage") as Json; if (type != "token_usage_record" || g == null) return null;
        long cache = Num(g, "cached_input_tokens", "cache_read_input_tokens"), write = Num(g, "cache_write_input_tokens", "cache_creation_input_tokens");
        return new Row { Id = "codex:" + First(Str(c, "response_id"), Str(c, "session_id") + ":" + Get(d, "ordinal")), At = Str(d, "timestamp"), Model = First(p.Model, "Unknown"),
            Folder = First(p.Folder, "Unassigned"), Session = First(Str(c, "session_id"), p.Session, Path.GetFileName(path)),
            In = Math.Max(0, Num(g, "input_tokens") - cache - write), Cache = cache, Write = write, Out = Num(g, "output_tokens") };
    }

    static void Put(Dictionary<string, Row> found, Row r) {
        if (r == null || r.In + r.Cache + r.Write + r.Out == 0) return;
        Row o; if (found.TryGetValue(r.Id, out o)) o.Grow(r.In, r.Cache, r.Write, r.WriteLong, r.Out); else found[r.Id] = r;
    }

    // From the saved position to the last full line; a packed session always as a whole, its ids are known already. null = nothing new or the file is gone.
    // ponytail: a transcript that is rewritten and longer than before is only read from the old position on.
    FilePos ReadFile(string path, Dictionary<string, Row> found) {
        FilePos p; bool known = files.TryGetValue(path, out p), packed = Packed(path); if (!known) p = new FilePos();
        bool codex = path.StartsWith(Path.Combine(user, ".codex"), StringComparison.OrdinalIgnoreCase);
        try {
            using (var f = new FileStream(Long(path), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1)) {
                long size = f.Length; if (size == p.Pos) return known ? null : p;
                p = packed || size < p.Pos ? new FilePos() : new FilePos { Pos = p.Pos, Session = p.Session, Folder = p.Folder, Model = p.Model };
                f.Position = p.Pos;
                var buf = new byte[1 << 20]; int have = 0, n;
                using (var u = packed ? new Unpack(Long(path)) : null) while ((n = packed ? u.Read(buf, have, buf.Length - have) : f.Read(buf, have, buf.Length - have)) > 0) {
                    bytesRead += n; int start = 0, end = have, stop = have + n;
                    while ((end = Array.IndexOf(buf, (byte)10, end, stop - end)) >= 0) {
                        if (codex ? CodexKeys.Any(k => Has(buf, k, start, end)) : ClaudeKeys.All(k => Has(buf, k, start, end)))
                            Put(found, Parse(Encoding.UTF8.GetString(buf, start, end - start), codex, p, path));
                        start = ++end;
                    }
                    p.Pos += start; have = stop - start;
                    Buffer.BlockCopy(buf, start, buf, 0, have);
                    if (have == buf.Length) Array.Resize(ref buf, buf.Length * 2);
                }
                if (packed) { p.Pos = size; failed.Remove(path); }
            }
            return p;
        } catch (InvalidDataException) { failed.Add(path); return null; } catch (TypeLoadException) { failed.Add(path); return null; }    // damaged, or this Windows cannot unpack it: said on the screen, tried again hourly
        catch (IOException) { return null; } catch (UnauthorizedAccessException) { return null; }    // gone or locked: tried again at the next change or check
    }

    void Read(ICollection<string> paths) {
        var found = new Dictionary<string, Row>(); var ahead = new Dictionary<string, FilePos>(StringComparer.OrdinalIgnoreCase);
        var saved = DateTime.UtcNow; int done = 0; bytesRead = 0;
        foreach (var path in paths) {
            var p = ReadFile(path, found); if (p != null) ahead[path] = p;
            done++;
            if (found.Count > 5000 || DateTime.UtcNow - saved > TimeSpan.FromSeconds(5)) {     // long first read: save and show in steps
                Commit(found, ahead); saved = DateTime.UtcNow; Progress = "Reading history, " + done + " of " + paths.Count + " files"; Publish();
            }
        }
        if (found.Count + ahead.Count > 0) Commit(found, ahead);
        Failed = failed.Count; Progress = ""; Publish();
        if (bytesRead > 100 << 20) GC.Collect();
    }

    string[] Roots { get { return new[] { @".claude\projects", @".codex\sessions", @".codex\archived_sessions" }.Select(r => Path.Combine(user, r)).ToArray(); } }

    static void Walk(string dir, List<string> found) {
        try {
            found.AddRange(Directory.GetFiles(Long(dir), "*.jsonl*").Where(Session).Select(f => f.Substring(4)));
            foreach (var d in Directory.GetDirectories(Long(dir))) Walk(d.Substring(4), found);
        } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    void CheckAll() {
        var there = new List<string>(); foreach (var r in Roots) Walk(r, there);
        var gone = new HashSet<string>(files.Keys, StringComparer.OrdinalIgnoreCase); gone.ExceptWith(there); failed.IntersectWith(there);
        foreach (var g in gone) files.Remove(g);                                     // only the position goes, the usage stays in the log
        Read(there.Where(Grown).ToList());
    }

    // What old Tally kept in its cache; much of it exists nowhere else. Its estimated Codex rows ("fallback") are doubles.
    void Import() {
        if (!Directory.Exists(oldCache)) return;
        var found = new Dictionary<string, Row>(); long newest = imported;
        foreach (var f in new DirectoryInfo(oldCache).GetFiles("*.json").Where(f => f.LastWriteTimeUtc.Ticks > imported)) {
            newest = Math.Max(newest, f.LastWriteTimeUtc.Ticks);
            object[] records; try { records = Get(json.DeserializeObject(File.ReadAllText(f.FullName)), "records") as object[]; } catch (ArgumentException) { Unreadable++; continue; }
            foreach (var r in records ?? new object[0]) if (!(Get(r, "fallback") is bool))
                Put(found, new Row { Id = Str(r, "id"), At = Str(r, "at"), Model = Str(r, "model"), Folder = Str(r, "project"), Session = Str(r, "session"),
                    In = Num(r, "input"), Cache = Num(r, "cache"), Write = Num(r, "cacheWrite"), WriteLong = Num(r, "cacheWriteLong"), Out = Num(r, "output") });
        }
        if (newest == imported) return;
        Commit(found, new Dictionary<string, FilePos>());
        imported = newest; SaveState(); Publish();
    }

    void Publish() {
        Shown = totals.Select(t => new DayTotal { Day = t.Day, Model = t.Model, Group = t.Group, Tokens = t.Tokens, Answers = t.Answers, Cost = t.Cost }).ToArray();
        if (!starting) Complete = Shown;
        Updated = DateTime.Now; Changed();
    }

    // One full pass: used at start, by --once and by the self-test.
    public void Once() { starting = true; Load(); Import(); CheckAll(); starting = false; Complete = Shown; }

    // ---- staying up to date ----

    void Watch() {
        foreach (var root in Roots.Where(Directory.Exists)) {
            var w = new FileSystemWatcher(root, "*.jsonl*") { IncludeSubdirectories = true, InternalBufferSize = 65536, NotifyFilter = NotifyFilters.FileName | NotifyFilters.Size | NotifyFilters.LastWrite };
            w.Created += (s, e) => Mark(e.FullPath); w.Changed += (s, e) => Mark(e.FullPath); w.Renamed += (s, e) => Mark(e.FullPath);
            w.Error += (s, e) => { checkAll = true; wake.Set(); };                   // events were lost
            w.EnableRaisingEvents = true; watchers.Add(w);
        }
    }
    void Mark(string path) { if (!Session(path)) return; lock (marked) marked.Add(path); wake.Set(); }

    public void Run() {
        while (true) {
            try {
                Watch(); Once(); Problem = ""; Changed();                           // watch first, so nothing falls between
                DateTime full = DateTime.UtcNow, read = full;
                while (true) {
                    int why = WaitHandle.WaitAny(new WaitHandle[] { Quit, wake }, Poll);
                    if (why == 0) return;
                    if (why == 1 && Quit.WaitOne((int)Math.Min(Gap, Math.Max(Settle, Gap - (DateTime.UtcNow - read).TotalMilliseconds)))) return;
                    List<string> now; lock (marked) { now = marked.ToList(); marked.Clear(); }
                    read = DateTime.UtcNow;
                    if (checkAll || Math.Abs((read - full).TotalMilliseconds) >= Full) { checkAll = false; full = read; CheckAll(); continue; }
                    // Codex keeps its file open while it writes, and Windows reports no change until it is closed: look at the known files too.
                    now = now.Union(files.Keys.Where(f => !Packed(f) && Grown(f)), StringComparer.OrdinalIgnoreCase).ToList();
                    if (now.Count > 0) Read(now); else Updated = DateTime.Now;
                }
            } catch (Exception e) {                                                 // disk full, log locked: start over from what is on disk
                if (!(e is IOException || e is UnauthorizedAccessException)) Problem = "Something went wrong: " + e.Message;
                else Problem = "The log could not be saved: " + e.Message;
                Progress = ""; Changed();
                if (Quit.WaitOne(60000)) return;
            } finally { foreach (var w in watchers) w.Dispose(); watchers.Clear(); }
        }
    }
}
