// Tally.exe --check: the self-test. Works on made-up transcripts in a temp folder, never on real data.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32;

static class Check {
    static int failed;
    static void Is(string what, object got, object want) {
        bool ok = got.ToString() == want.ToString(); if (!ok) failed++;
        Console.WriteLine((ok ? "ok    " : "FAIL  ") + what + (ok ? "" : ": got " + got + ", wanted " + want));
    }
    static string Claude(string id, int output, string day = "2026-12-01") {
        return "{\"type\":\"assistant\",\"timestamp\":\"" + day + "T15:00:00.000Z\",\"cwd\":\"C:\\\\Work\\\\App\\\\sub\",\"sessionId\":\"s1\",\"message\":{\"id\":\"" + id
            + "\",\"model\":\"claude-opus-5-6\",\"content\":\"secret text\",\"usage\":{\"input_tokens\":10,\"cache_read_input_tokens\":100,\"cache_creation_input_tokens\":20,\"cache_creation\":{\"ephemeral_1h_input_tokens\":20},\"output_tokens\":" + output + "}}}\n";
    }
    static string Codex(string id) { return "{\"type\":\"token_usage_record\",\"timestamp\":\"2026-12-02T15:00:00Z\",\"payload\":{\"response_id\":\"" + id + "\",\"usage\":{\"input_tokens\":100,\"cached_input_tokens\":60,\"output_tokens\":10}}}\n"; }
    // a packed Codex session: folder D:\Code, model gpt-6-sol, answers r1 and z1
    const string Packed = "KLUv/WDJAJ0FACILIhlwrQ5AAKOhVmSYmELdDFLeHNM7ch7q6wILbaru019MgJMTGeUXY+3dwvtU2hzIlna17BiMPaEVjgWuBYJj7u+1iddyo9yvT6clO5CRaB9IeWmmbSAEtyJ/Z3h2cyO+tCWkznOBqjrPHo7jEZD8upN/n8qp9xmbkWL9erzcQNqKtWz/zlW6pwIPAAooKstMDCp565EVRfnfn02hDQCYZdeRQb6gA+Ct5AUyCUHTbZUy";
    static string L(string p) { return @"\\?\" + p; }
    static string Sum(Engine e) { return e.Shown.Sum(d => d.Answers) + " answers, " + e.Shown.Sum(d => d.Tokens) + " tokens"; }
    static Engine Read(string home, string user, string cache) { var e = new Engine(home, user, cache); e.Once(); return e; }

    // ---- sync, against a made-up Google: no network ----

    class Cloud {
        public readonly List<string[]> Files = new List<string[]>();                // id, name, modified, content
        public int Writes, Requests; public bool Offline, Expired; public string Uploaded = "", Photo = "https://lh3.googleusercontent.com/a/x=s64"; int clock;
        public void Put(string name, string content) { Files.Add(new[] { "f" + clock, name, (++clock).ToString("000000"), content }); }
        static Reply R(string body, int status = 200) { return new Reply { Status = status, Body = body }; }
        public Reply Send(string method, string url, string token, string type, byte[] body) {
            Requests++; if (Offline) throw new WebException("offline");
            var text = body == null ? "" : Encoding.UTF8.GetString(body);
            if (url.EndsWith("/token")) return Expired ? R("{\"error\":\"invalid_grant\"}", 400) : R("{\"access_token\":\"made-up-access\",\"expires_in\":3600,\"refresh_token\":\"made-up-refresh-token\",\"scope\":\"https://www.googleapis.com/auth/drive.appdata\"}");
            if (url.StartsWith("https://lh3.googleusercontent.com/")) return new Reply { Status = token == null ? 200 : 400, Bytes = new byte[] { 1, 2, 3 } };
            if (token != "made-up-access") return R("", 401);
            if (url.Contains("/about?")) return R("{\"user\":{\"displayName\":\"Sam Sample\",\"emailAddress\":\"sam@example.com\",\"photoLink\":\"" + Photo + "\"}}");
            if (method == "POST") { Writes++; Uploaded = text; int a = text.IndexOf("{\"version\""); Put(Regex.Match(text, "tally-[0-9a-f]+\\.json").Value, text.Substring(a, text.LastIndexOf("\r\n--") - a)); return R("{}"); }
            var id = Regex.Match(url, @"/files/(\w+)").Groups[1].Value; var f = Files.FirstOrDefault(x => x[0] == id);
            if (method == "PATCH") { Writes++; Uploaded = text; f[2] = (++clock).ToString("000000"); f[3] = text; return R("{}"); }
            if (f != null) return R(f[3]);
            var at = Regex.Match(url, @"pageToken=(\d+)"); int i = at.Success ? int.Parse(at.Groups[1].Value) : 0;       // one file per page
            return R("{\"files\":[" + (i < Files.Count ? "{\"id\":\"" + Files[i][0] + "\",\"name\":\"" + Files[i][1] + "\",\"modifiedTime\":\"" + Files[i][2] + "\"}" : "") + "]"
                + (i + 1 < Files.Count ? ",\"nextPageToken\":\"" + (i + 1) + "\"" : "") + "}");
        }
    }
    // the browser: comes back to Tally's local address, with the state it was given or a wrong one
    static Action<string> Browser(bool right) {
        return url => new Thread(() => {
            var back = new Uri(Uri.UnescapeDataString(Regex.Match(url, "redirect_uri=([^&]+)").Groups[1].Value));
            using (var c = new TcpClient()) {
                c.Connect(back.Host, back.Port);
                var b = Encoding.ASCII.GetBytes("GET /?state=" + (right ? Regex.Match(url, "&state=([^&]+)").Groups[1].Value : "wrong") + "&code=abc HTTP/1.1\r\n\r\n");
                c.GetStream().Write(b, 0, b.Length); new StreamReader(c.GetStream()).ReadToEnd();
            }
        }).Start();
    }
    static DayTotal Day(string group, long tokens) { return new DayTotal { Day = "2026-12-01", Model = "claude-opus-5-6", Group = group, Tokens = tokens, Answers = 1, Cost = 1 }; }
    static long Total(Sync s, DayTotal[] mine, string pick = "all") { return s.Days(mine, pick).Sum(d => d.Tokens); }

    static void Syncing() {
        string root = Path.Combine(Path.GetTempPath(), "tally-check-" + Guid.NewGuid().ToString("N"));
        var cloud = new Cloud();
        DayTotal[] one = { Day(@"C:\Users\zed-person", 100), Day(@"C--Users-zed-person-x", 1) }, two = { Day(@"D:\Code", 20) }, ready = null;
        Func<string, string, Func<DayTotal[]>, Sync> make = (folder, pc, local) => new Sync(Path.Combine(root, folder), @"C:\Users\zed-person", "id", "secret", pc, cloud.Send, local, Browser(true));
        try {
            var a = make("a", "PC-A", () => ready);
            a.Cycle(); Is("signed out: no request at all", cloud.Requests, 0);
            var wrong = new Sync(Path.Combine(root, "w"), @"C:\Users\zed-person", "id", "secret", "PC-W", cloud.Send, () => one, Browser(false)) { Patience = TimeSpan.FromSeconds(1) };
            wrong.SignIn(); Is("a wrong state is rejected", wrong.State + " " + cloud.Requests, "out 0");
            a.SignIn(); Is("sign in", a.State + a.Note, "in");
            var token = File.ReadAllBytes(Path.Combine(root, @"a\google-token.bin"));
            Is("the token file does not hold the plain token", Encoding.UTF8.GetString(token).Contains("made-up-refresh"), false);
            a.Cycle(); Is("nothing is uploaded before the first read is complete", cloud.Writes, 0);
            ready = one; a.Cycle(); a.Cycle();
            Is("uploaded once, unchanged totals not again", cloud.Writes, 1);
            Is("account name, address and picture", a.Who.Name + " " + a.Who.Email + " " + a.Who.Photo.Length, "Sam Sample sam@example.com 3");
            Is("no user name in the upload", cloud.Uploaded.Contains("zed-person"), false);
            cloud.Photo = "https://example.com/x"; var b = make("b", "PC-B", () => two); b.SignIn(); b.Cycle(); a.Cycle();
            Is("a picture from elsewhere is not fetched", b.Who.Name + " " + (b.Who.Photo == null), "Sam Sample True");
            Is("two PCs add up, own file not twice", Total(a, one) + " " + Total(b, two) + " " + a.Others.Length, "121 121 1");
            Is("this PC or the other one alone", Total(a, one, "this") + " " + Total(a, one, a.Others[0].Id), "101 20");
            one = new[] { Day(@"C:\Users\zed-person", 200) }; ready = one; a.Cycle();
            Is("changed totals replace the own file", cloud.Writes + " " + cloud.Files.Count, "3 2");

            var own = cloud.Files.First(f => f[3].Contains("PC-A"));
            cloud.Put(own[1], own[3]); a.Cycle(); b.Cycle();
            Is("a doubled file of one PC counts once and no third is made", cloud.Files.Count + " " + Total(b, two), "3 220");
            cloud.Put("tally-bad.json", "{not json");
            cloud.Put("tally-neg.json", cloud.Files[1][3].Replace("\"2026-12-01\"", "\"yesterday\""));
            cloud.Put("tally-new.json", "{\"version\":2}");
            a.Cycle();
            Is("damaged and newer files are skipped", Total(a, one) + " " + a.Note.Contains("newer"), "220 True");

            cloud.Offline = true; var again = make("a", "PC-A", () => one); again.Cycle();
            Is("offline uses the cache", again.State + " " + again.Who.Name + " " + Total(again, one) + " " + again.Note.StartsWith("Offline"), "in Sam Sample 220 True");
            cloud.Offline = false; cloud.Expired = true; var old = make("a", "PC-A", () => one); old.Cycle();
            Is("invalid_grant: sign in again, only this PC shown", old.State + " " + Total(old, one) + " " + File.Exists(Path.Combine(root, @"a\google-token.bin")), "again 200 False");
            Is("and that is remembered", make("a", "PC-A", () => one).State, "again");
            Is("no token in the error text", old.Note.Contains("made-up"), false);
            cloud.Expired = false; int asked = cloud.Requests; b.SignOut();
            Is("sign out removes token and other PCs here and asks Google nothing", b.State + " " + (cloud.Requests - asked) + " " + Total(b, two) + " " + Directory.GetFiles(Path.Combine(root, "b")).Length, "out 0 20 1");
            var id = File.ReadAllLines(Path.Combine(root, @"b\device.txt"))[1]; var moved = make("b", "PC-C", () => two); moved.SignIn(); moved.Cycle();
            Is("a folder copied to another PC gets its own id", File.ReadAllLines(Path.Combine(root, @"b\device.txt"))[1] != id, true);

            var engine = new Engine(Path.Combine(root, "e"), Path.Combine(root, "nobody"), Path.Combine(root, "none"));
            var before = engine.Complete; engine.Once();
            Is("totals are offered for sync only after the first read", (before == null) + " " + (engine.Complete != null), "True True");
        } finally { try { Directory.Delete(root, true); } catch (IOException) { } }
    }

    // ---- the installer, into a temp folder and a registry key of its own ----

    static void Installing() {
        string root = Path.Combine(Path.GetTempPath(), "tally-check-" + Guid.NewGuid().ToString("N")), key = @"Software\TallyTest\check-" + Guid.NewGuid().ToString("N");
        var p = new Setup.Places { Dir = root + @"\Programs\Tally", StartMenu = root + @"\StartMenu", Desktop = root + @"\Desktop", Home = root + @"\home", Entry = key + @"\entry", RunKey = key };
        string self = root + @"\download\TallySetup.exe", portable = p.Desktop + @"\Tally.exe", link = p.Desktop + @"\Tally.lnk";
        Func<string, Stream> payload = s => new MemoryStream(Encoding.ASCII.GetBytes(s));
        try {
            foreach (var d in new[] { p.Home, p.Desktop, root + @"\download" }) Directory.CreateDirectory(d);
            File.WriteAllText(self, "setup"); File.WriteAllText(p.Home + @"\usage.jsonl", "log"); File.WriteAllText(portable, "my own");
            Setup.Shortcut(link, portable);                                           // a shortcut the user made himself
            Setup.Install(p, payload("one"), self);
            Is("install: program and Start menu shortcut", File.ReadAllText(p.Exe) + " " + Setup.Target(p.Shortcuts[0]).Equals(p.Exe, StringComparison.OrdinalIgnoreCase), "one True");
            Is("someone else's desktop program and shortcut stay", File.ReadAllText(portable) + " " + Setup.Target(link).Equals(portable, StringComparison.OrdinalIgnoreCase), "my own True");
            File.Delete(link); Setup.Install(p, payload("two"), self);
            Is("a newer setup updates in place", File.ReadAllText(p.Exe) + " " + Setup.Target(link).Equals(p.Exe, StringComparison.OrdinalIgnoreCase), "two True");
            using (var k = Registry.CurrentUser.OpenSubKey(p.Entry)) Is("listed in installed apps", k.GetValue("UninstallString"), "\"" + p.Uninstaller + "\" /uninstall");

            using (var k = Registry.CurrentUser.CreateSubKey(key)) k.SetValue("Tally", "\"" + portable + "\" --tray");
            Setup.Uninstall(p, self);
            using (var k = Registry.CurrentUser.OpenSubKey(key)) Is("uninstall keeps another copy's start entry", k.GetValue("Tally") != null, true);
            Is("uninstall removes program, shortcuts and entry", Directory.Exists(p.Dir) + " " + File.Exists(p.Shortcuts[0]) + File.Exists(link) + " " + (Registry.CurrentUser.OpenSubKey(p.Entry) != null), "False FalseFalse False");
            Is("and keeps the log and the desktop program", File.ReadAllText(p.Home + @"\usage.jsonl") + " " + File.ReadAllText(portable), "log my own");
            Setup.Install(p, payload("three"), self);
            using (var k = Registry.CurrentUser.CreateSubKey(key)) k.SetValue("Tally", "\"" + p.Exe + "\" --tray");
            Setup.Uninstall(p, self);
            using (var k = Registry.CurrentUser.OpenSubKey(key)) Is("uninstall removes its own start entry", k.GetValue("Tally") == null, true);

            using (new Mutex(false, Setup.Name(p.Home))) Is("a running Tally without the quit signal is not replaced", Setup.Stop(p.Home, 200), false);
            var running = new Mutex(false, Setup.Name(p.Home));
            using (var quit = new EventWaitHandle(false, EventResetMode.AutoReset, Setup.Name(p.Home) + "-quit")) {
                var tally = new Thread(() => { quit.WaitOne(5000); running.Dispose(); }); tally.Start();
                Is("a running Tally is asked to quit", Setup.Stop(p.Home, 5000), true); tally.Join();
            }
        } finally {
            Registry.CurrentUser.DeleteSubKeyTree(key, false);
            try { Directory.Delete(root, true); } catch (IOException) { }
        }
    }

    public static int Run() {
        string root = Path.Combine(Path.GetTempPath(), "tally-check-" + Guid.NewGuid().ToString("N")), home = root + @"\home", user = root + @"\user", cache = root + @"\cache";
        string log = home + @"\usage.jsonl", state = home + @"\state.json", dir = user + @"\.claude\projects\p", a = dir + @"\a.jsonl", codex = user + @"\.codex\sessions\2026";
        try {
            foreach (var d in new[] { dir, codex, cache }) Directory.CreateDirectory(d);
            File.WriteAllText(cache + @"\x.json", "{\"version\":2,\"state\":{\"rich\":true},\"records\":[{\"id\":\"claude:old\",\"at\":\"2026-10-01T15:00:00Z\",\"model\":\"claude-opus-5-5\",\"project\":\"C:\\\\Work\\\\App\",\"session\":\"s0\",\"input\":1,\"cache\":2,\"cacheWrite\":3,\"cacheWriteLong\":0,\"output\":4},"
                + "{\"id\":\"codex-fallback:1\",\"fallback\":true,\"at\":\"2026-10-01T15:00:00Z\",\"model\":\"gpt-6-sol\",\"project\":\"x\",\"session\":\"s\",\"input\":999,\"cache\":0,\"cacheWrite\":0,\"output\":0}]}");
            File.WriteAllText(a, "{\"type\":\"user\",\"message\":\"\\\"assistant\\\" \\\"usage\\\"\"}\n" + Claude("m1", 5) + Claude("m1", 5) + Claude("m2", 7));
            Is("import of the old cache and first read, repeated id counts once", Sum(Read(home, user, cache)), "3 answers, 282 tokens");
            var logBefore = File.ReadAllText(log);
            Is("importing and reading twice changes nothing", Sum(Read(home, user, cache)) + (File.ReadAllText(log) == logBefore), "3 answers, 282 tokensTrue");
            Is("no answer text in the log", logBefore.Contains("secret"), false);
            Is("model names", Screen.ModelName("claude-haiku-4-5-20251001") + ", " + Screen.ModelName("gpt-6.2-sol"), "Claude Haiku 4.5, ChatGPT 6.2 Sol");
            Is("first two folder levels", Engine.Group("C:\\Work\\App\\sub\\deeper") + Engine.Group("/home/me/x/y"), "C:\\Work\\Apphome\\me\\x");

            File.AppendAllText(a, Claude("m2", 9));
            Is("a larger repeat raises the count by the difference", Sum(Read(home, user, cache)), "3 answers, 284 tokens");
            File.AppendAllText(a, Claude("m2", 3));
            Is("a smaller repeat changes nothing", Sum(Read(home, user, cache)), "3 answers, 284 tokens");

            var half = Claude("m3", 1);
            File.AppendAllText(a, half.Substring(0, 60)); Is("a half-written transcript line waits", Sum(Read(home, user, cache)), "3 answers, 284 tokens");
            File.AppendAllText(a, half.Substring(60)); Is("and counts once it is complete", Sum(Read(home, user, cache)), "4 answers, 415 tokens");

            // crash in the middle of a log line: the fragment stays, state.json is still the old one
            var oldState = File.ReadAllBytes(state); var whole = new FileInfo(log).Length;
            File.AppendAllText(a, Claude("m4", 1) + Claude("m5", 1)); Read(home, user, cache);
            using (var f = new FileStream(log, FileMode.Open)) f.SetLength(whole + 150);
            File.WriteAllBytes(state, oldState);
            var e = Read(home, user, cache);
            Is("crash in the middle of a log line: nothing lost, nothing twice", Sum(e), "6 answers, 677 tokens");
            Is("the cut-off line is skipped", e.Unreadable, 1);
            Is("and stays harmless later", Sum(Read(home, user, cache)), "6 answers, 677 tokens");

            File.Delete(state); Is("state.json lost: rebuilt from the log", Sum(Read(home, user, cache)), "6 answers, 677 tokens");
            Is("saved totals equal the log", Sum(new Engine(home, user, cache)), "6 answers, 677 tokens");
            File.Delete(log); Is("log lost: read again from what is there", Sum(Read(home, user, cache)), "6 answers, 677 tokens");

            File.WriteAllText(a, Claude("m1", 5) + Claude("m6", 1)); Is("shortened file is read from the start", Sum(Read(home, user, cache)), "7 answers, 808 tokens");
            File.Delete(a); File.Delete(cache + @"\x.json"); Is("deleted sessions stay counted", Sum(Read(home, user, cache)), "7 answers, 808 tokens");

            string deep = dir; while (deep.Length < 300) deep += @"\subagents-with-a-long-name";
            Directory.CreateDirectory(L(deep)); File.WriteAllText(L(deep + @"\agent.jsonl"), Claude("m7", 1));
            Is("path of " + (deep + @"\agent.jsonl").Length + " characters is read", Sum(Read(home, user, cache)), "8 answers, 939 tokens");

            File.WriteAllText(codex + @"\c.jsonl", "{\"type\":\"session_meta\",\"payload\":{\"id\":\"c1\",\"cwd\":\"D:\\\\Code\"}}\n{\"type\":\"turn_context\",\"payload\":{\"model\":\"gpt-6-sol\"}}\n");
            Read(home, user, cache);
            File.AppendAllText(codex + @"\c.jsonl", Codex("r1"));
            e = Read(home, user, cache); var c = e.Shown.Last();
            Is("Codex answer, model and folder known from an earlier read", c.Model + c.Group + c.Tokens + " " + c.Cost.ToString("0.000000", System.Globalization.CultureInfo.InvariantCulture), "gpt-6-solD:\\Code110 0.000192");

            // Codex packs a session it has read before: r1 is known, z1 is new
            File.Delete(codex + @"\c.jsonl"); File.WriteAllBytes(codex + @"\c.jsonl.zst", Convert.FromBase64String(Packed));
            e = Read(home, user, cache); c = e.Shown.Last();
            Is("packed Codex session is read, known answers count once", Sum(e) + ", " + c.Model + c.Group + c.Tokens, "10 answers, 1159 tokens, gpt-6-solD:\\Code220");
            File.WriteAllBytes(codex + @"\d.jsonl.zst", Convert.FromBase64String(Packed).Take(60).ToArray()); e = Read(home, user, cache);
            Is("a damaged packed session is reported, not skipped silently", e.Failed + " " + Sum(e), "1 10 answers, 1159 tokens");
            File.Delete(codex + @"\d.jsonl.zst");

            // live: written, then the session is deleted while Tally runs
            var live = new Engine(home, user, cache) { Settle = 200, Gap = 300, Poll = 300 }; new Thread(live.Run) { IsBackground = true }.Start();
            Action<string> wait = want => { for (int i = 0; i < 100 && Sum(live) != want; i++) Thread.Sleep(50); };
            wait("10 answers, 1159 tokens"); Thread.Sleep(300);
            File.WriteAllText(L(deep + @"\live.jsonl"), Claude("m8", 1)); wait("11 answers, 1290 tokens");
            Is("a change is noticed and logged, long path too", Sum(live), "11 answers, 1290 tokens");
            Directory.Delete(L(dir), true); File.WriteAllText(user + @"\.claude\projects\b.jsonl", Claude("m9", 1)); wait("12 answers, 1421 tokens");
            Is("session deleted while running stays counted", Sum(live), "12 answers, 1421 tokens");
            using (var open = new FileStream(codex + @"\open.jsonl", FileMode.Create, FileAccess.Write, FileShare.ReadWrite)) {
                Action<string> write = t => { var b = System.Text.Encoding.UTF8.GetBytes(t); open.Write(b, 0, b.Length); open.Flush(); };
                write(Codex("o1")); wait("13 answers, 1531 tokens"); Thread.Sleep(1500); write(Codex("o2")); wait("14 answers, 1641 tokens");
                Is("Codex keeps its file open: logged all the same", Sum(live), "14 answers, 1641 tokens");
            }
            // a folder the watch does not know, while another session writes all the time: only the full check finds it
            live.Full = 1000; bool busy = true; var noise = new Thread(() => { while (busy) { File.AppendAllText(user + @"\.claude\projects\busy.jsonl", "{}\n"); Thread.Sleep(20); } }); noise.Start();
            Directory.CreateDirectory(user + @"\.codex\archived_sessions"); File.WriteAllText(user + @"\.codex\archived_sessions\a.jsonl", Codex("a1")); wait("15 answers, 1751 tokens"); busy = false; noise.Join();
            Is("the full check also runs while something keeps writing", Sum(live), "15 answers, 1751 tokens");
            using (new FileStream(log, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) {
                File.AppendAllText(user + @"\.claude\projects\b.jsonl", Claude("m10", 1)); for (int i = 0; i < 100 && live.Problem == ""; i++) Thread.Sleep(50);
            }
            Is("a log that cannot be written is reported", live.Problem != "", true);
            live.Quit.Set(); Thread.Sleep(200);
            Is("and nothing is lost by it", Sum(Read(home, user, cache)), "16 answers, 1882 tokens");
        } catch (Exception x) { failed++; Console.WriteLine("FAIL  " + x); }
        finally { try { Directory.Delete(L(root), true); } catch (IOException) { } }
        try { Syncing(); } catch (Exception x) { failed++; Console.WriteLine("FAIL  " + x); }
        try { Installing(); } catch (Exception x) { failed++; Console.WriteLine("FAIL  " + x); }
        Console.WriteLine(failed == 0 ? "All good." : failed + " failed."); return failed == 0 ? 0 : 1;
    }
}
