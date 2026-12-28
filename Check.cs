// Tally.exe --check: the self-test. Works on made-up transcripts in a temp folder, never on real data.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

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
        Console.WriteLine(failed == 0 ? "All good." : failed + " failed."); return failed == 0 ? 0 : 1;
    }
}
