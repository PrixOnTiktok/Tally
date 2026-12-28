// Optional "Sign in with Google": each PC keeps one file of day totals in the app's own hidden folder of the user's Google Drive
// and adds up the files of the others. Own thread; it only reads the totals of Log.cs. Signed out it makes no request at all.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using Json = System.Collections.Generic.Dictionary<string, object>;

class Reply { public int Status; public string Body; public byte[] Bytes; }
delegate Reply Send(string method, string url, string token, string type, byte[] body);

// What one PC uploaded. Text is the file as downloaded, kept for offline.
class Device { public string Id, Name, Modified, Text; public DateTime Updated; public DayTotal[] Days; }

// Whose Google account it is, for the account button. Photo is null when there is none.
class Account { public string Name, Email; public byte[] Photo; }

class Sync {
    const string Scope = "https://www.googleapis.com/auth/drive.appdata", Files = "https://www.googleapis.com/drive/v3/files",
        Uploads = "https://www.googleapis.com/upload/drive/v3/files", TokenUrl = "https://oauth2.googleapis.com/token", Folder = "appDataFolder";
    const int Format = 1, Most = 20 << 20;

    readonly string home, user, client, secret, pc, tokenFile, cacheFile;
    readonly Send send; readonly Func<DayTotal[]> local; readonly Action<string> open;
    readonly AutoResetEvent wake = new AutoResetEvent(false);
    string refresh, access, sent = ""; DateTime expires;
    public TimeSpan Patience = TimeSpan.FromMinutes(5);                             // how long the browser sign-in may take
    public volatile string State = "out";                                           // out, again, browser, in
    public volatile string Note = "";
    public volatile Device[] Others = new Device[0];
    public volatile Account Who;
    public volatile bool Busy;
    public DateTime Last; DateTime asked;
    volatile bool wantIn, wantOut, cancel;
    public bool Leaving { get { return wantOut; } }
    public event Action Changed = delegate { };

    class Fail : Exception { public Fail(string safe) : base(safe) { } }             // message is ours, never holds a token

    // local() = this PC's totals, null while history is still being read
    public Sync(string home, string user, string client, string secret, string pc, Send send, Func<DayTotal[]> local, Action<string> open) {
        this.home = home; this.user = user; this.client = client; this.secret = secret; this.pc = pc; this.send = send; this.local = local; this.open = open;
        tokenFile = Path.Combine(home, "google-token.bin"); cacheFile = Path.Combine(home, "sync.json");
        LoadCache();
        try { if (File.Exists(tokenFile)) refresh = Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(tokenFile), null, DataProtectionScope.CurrentUser)); }
        catch (CryptographicException) { } catch (IOException) { } catch (UnauthorizedAccessException) { }
        if (refresh != null) State = "in"; else Others = new Device[0];
    }

    // null when the build has no google-client.txt (line 1 client id, line 2 client secret)
    public static Sync Create(Stream config, string home, string user, Func<DayTotal[]> local) {
        if (config == null) return null;
        string[] l; using (var r = new StreamReader(config)) l = r.ReadToEnd().Split('\n').Select(x => x.Trim()).Where(x => x != "").ToArray();
        return l.Length < 2 ? null : new Sync(home, user, l[0], l[1], Environment.MachineName, Http, local, url => Process.Start(url));
    }

    // ---- asked by the window, done on the sync thread ----

    public void Start() { new Thread(Run) { IsBackground = true, Priority = ThreadPriority.BelowNormal }.Start(); }
    public void AskSignIn() { cancel = false; wantIn = true; wake.Set(); }
    public void AskSignOut() { wantOut = true; wake.Set(); Changed(); }
    public void Cancel() { cancel = true; }
    public void Now() { wake.Set(); }
    void Run() {
        while (true) {
            try {
                if (wantOut) SignOut(); else if (wantIn) { wantIn = false; SignIn(); }
                if (State == "in") { Busy = true; Changed(); try { Cycle(); } finally { Busy = false; Changed(); } }
            } catch (Exception e) { Note = "Sync did not work (" + e.GetType().Name + ")."; Changed(); }
            wake.WaitOne(State != "in" ? -1 : local() == null ? 1000 : 300000);
        }
    }

    // ---- sign in and out ----

    static string Url64(byte[] b) { return Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_'); }
    static byte[] Noise(int n) { var b = new byte[n]; using (var r = RandomNumberGenerator.Create()) r.GetBytes(b); return b; }
    static string Form(params string[] pairs) {
        return string.Join("&", Enumerable.Range(0, pairs.Length / 2).Select(i => pairs[2 * i] + "=" + Uri.EscapeDataString(pairs[2 * i + 1])));
    }

    public void SignIn() {
        State = "browser"; Note = ""; Changed();
        string result = "out";
        var listener = new TcpListener(IPAddress.Loopback, 0);
        try {
            listener.Start();
            string back = "http://127.0.0.1:" + ((IPEndPoint)listener.LocalEndpoint).Port, state = Url64(Noise(24)), verifier = Url64(Noise(32)), challenge;
            using (var sha = SHA256.Create()) challenge = Url64(sha.ComputeHash(Encoding.ASCII.GetBytes(verifier)));
            open("https://accounts.google.com/o/oauth2/v2/auth?" + Form("client_id", client, "redirect_uri", back, "response_type", "code", "scope", Scope,
                "code_challenge", challenge, "code_challenge_method", "S256", "state", state));
            var code = Wait(listener, state);
            var j = Parse(Post(TokenUrl, "code", code, "client_id", client, "client_secret", secret, "code_verifier", verifier, "grant_type", "authorization_code", "redirect_uri", back));
            string r = Str(j, "refresh_token");
            if (r == "") throw new Fail("Google did not complete the sign-in. Try again.");
            if (!Str(j, "scope").Split(' ').Contains(Scope)) throw new Fail("Tally was not allowed to keep its data in your Drive. Sign in again and allow it.");
            Directory.CreateDirectory(home);
            File.WriteAllBytes(tokenFile, ProtectedData.Protect(Encoding.UTF8.GetBytes(r), null, DataProtectionScope.CurrentUser));
            refresh = r; Keep(j); Who = null; asked = default(DateTime); Others = new Device[0]; sent = ""; Last = default(DateTime); SaveCache("in"); result = "in";
        }
        catch (Fail f) { Note = f.Message; }
        catch (WebException) { Note = "Could not reach Google. Check the connection and try again."; }
        catch (Exception e) { Note = "Sign-in did not work (" + e.GetType().Name + ")."; }
        finally { listener.Stop(); State = result; Changed(); }
    }

    // Waits for the browser to come back with a code and the state we sent. Anything else is ignored.
    string Wait(TcpListener listener, string state) {
        var until = DateTime.UtcNow + Patience;
        while (DateTime.UtcNow < until && !cancel) {
            if (!listener.Pending()) { Thread.Sleep(50); continue; }
            try {
                using (var c = listener.AcceptTcpClient()) {
                    c.ReceiveTimeout = c.SendTimeout = 3000;
                    var stream = c.GetStream(); var buffer = new byte[8192]; int have = 0, n;
                    while (have < buffer.Length && Array.IndexOf(buffer, (byte)10, 0, have) < 0 && (n = stream.Read(buffer, have, buffer.Length - have)) > 0) have += n;
                    var m = Regex.Match(Encoding.ASCII.GetString(buffer, 0, have), @"^GET /\?(\S*) HTTP/");
                    var q = new Dictionary<string, string>();
                    if (m.Success) foreach (var p in m.Groups[1].Value.Split('&').Select(x => x.Split(new[] { '=' }, 2))) if (p.Length == 2) q[p[0]] = Uri.UnescapeDataString(p[1]);
                    string s, code, error; q.TryGetValue("state", out s); q.TryGetValue("code", out code); q.TryGetValue("error", out error);
                    bool ours = s == state && (code != null || error != null);
                    var text = Encoding.ASCII.GetBytes("HTTP/1.1 " + (ours ? "200 OK" : "400 Bad Request") + "\r\nContent-Type: text/plain\r\nConnection: close\r\n\r\n"
                        + (ours ? "You can close this tab and go back to Tally." : "This is not the sign-in Tally is waiting for."));
                    stream.Write(text, 0, text.Length);
                    if (!ours) continue;
                    if (error != null) throw new Fail(error == "access_denied" ? "Sign-in was canceled." : "Google refused the sign-in.");
                    return code;
                }
            } catch (IOException) { }                                               // a browser connection that sends nothing
        }
        throw new Fail(cancel ? "Sign-in was canceled." : "Sign-in took too long. Try again.");
    }

    // Only this PC: revoking at Google can end the sign-in of the user's other PCs too.
    public void SignOut() { Forget(); State = "out"; Note = ""; wantOut = false; Changed(); }
    void Forget() {
        refresh = access = null; Who = null; sent = ""; Others = new Device[0]; Last = default(DateTime);
        File.Delete(tokenFile); File.Delete(cacheFile);
    }

    // ---- Google ----

    static Reply Http(string method, string url, string token, string type, byte[] body) {
        var r = (HttpWebRequest)WebRequest.Create(url); r.Method = method; r.Timeout = r.ReadWriteTimeout = 30000; r.UserAgent = "Tally";
        if (token != null) r.Headers["Authorization"] = "Bearer " + token;
        if (body != null) { r.ContentType = type; r.ContentLength = body.Length; using (var s = r.GetRequestStream()) s.Write(body, 0, body.Length); }
        HttpWebResponse res;
        try { res = (HttpWebResponse)r.GetResponse(); } catch (WebException e) { res = e.Response as HttpWebResponse; if (res == null) throw; }
        using (res) using (var s = res.GetResponseStream()) {
            var all = new MemoryStream(); var buffer = new byte[65536]; int n;
            while ((n = s.Read(buffer, 0, buffer.Length)) > 0) { all.Write(buffer, 0, n); if (all.Length > Most) throw new Fail("Google sent more than expected."); }
            return new Reply { Status = (int)res.StatusCode, Body = Encoding.UTF8.GetString(all.ToArray()), Bytes = all.ToArray() };
        }
    }
    Reply Post(string url, params string[] pairs) {
        var r = send("POST", url, null, "application/x-www-form-urlencoded", Encoding.ASCII.GetBytes(Form(pairs)));
        if (r.Status != 200 && Str(Parse(r), "error") != "invalid_grant") throw new Fail("Google said no to the sign-in (" + r.Status + ").");
        return r;
    }
    string Drive(string method, string url, string type = null, string body = null) {
        var r = send(method, url, access, type, body == null ? null : Encoding.UTF8.GetBytes(body));
        if (r.Status == 401) access = null;
        if (r.Status != 200) throw new Fail("Google Drive said no (" + r.Status + ").");
        return r.Body;
    }
    static Json Parse(Reply r) { return Parse(r.Body); }
    static Json Parse(string text) {
        try { return new JavaScriptSerializer { MaxJsonLength = Most, RecursionLimit = 20 }.DeserializeObject(text) as Json ?? new Json(); }
        catch (ArgumentException) { return new Json(); } catch (InvalidOperationException) { return new Json(); }
    }
    static object Get(Json j, string key) { object v; return j.TryGetValue(key, out v) ? v : null; }
    static string Str(Json j, string key) { return Get(j, key) as string ?? ""; }
    void Keep(Json j) {
        access = Str(j, "access_token"); int s = Get(j, "expires_in") is int ? (int)Get(j, "expires_in") : 3600;
        expires = DateTime.UtcNow.AddSeconds(s - 60);
    }

    // ---- one round: send this PC's totals if they changed, fetch the others ----

    public void Cycle() {
        var mine = local(); if (mine == null || refresh == null) return;              // never upload while history is still being read
        try {
            if (access == null || DateTime.UtcNow >= expires) {
                var r = Post(TokenUrl, "client_id", client, "client_secret", secret, "refresh_token", refresh, "grant_type", "refresh_token");
                if (r.Status != 200) {                                               // invalid_grant: access was withdrawn or ran out
                    Forget(); SaveCache("again"); State = "again"; Note = "Sign in again to keep adding up your PCs. This PC is still logging."; Changed(); return;
                }
                Keep(Parse(r));
            }
            var there = new List<Json>(); string page = "";
            for (int i = 0; i < 20; i++) {
                var j = Parse(Drive("GET", Files + "?spaces=" + Folder + "&pageSize=100&fields=nextPageToken%2Cfiles(id%2Cname%2CmodifiedTime%2Csize)" + page));
                there.AddRange((Get(j, "files") as object[] ?? new object[0]).OfType<Json>());
                if (Str(j, "nextPageToken") == "") break;
                page = "&pageToken=" + Uri.EscapeDataString(Str(j, "nextPageToken"));
            }
            if (wantOut) return;

            string id = DeviceId(), name = "tally-" + id + ".json";
            var days = new JavaScriptSerializer { MaxJsonLength = Most }.Serialize(Upload(mine));
            string hash; using (var sha = SHA256.Create()) hash = Url64(sha.ComputeHash(Encoding.UTF8.GetBytes(days)));
            var own = there.Where(f => Str(f, "name") == name).OrderByDescending(f => Str(f, "modifiedTime"), StringComparer.Ordinal).FirstOrDefault();
            if (own == null || hash != sent) {
                var file = "{\"version\":" + Format + ",\"device\":\"" + id + "\",\"name\":" + new JavaScriptSerializer().Serialize(pc) + ",\"updated\":\"" + DateTime.UtcNow.ToString("o") + "\",\"days\":" + days + "}";
                if (own != null) Drive("PATCH", Uploads + "/" + Uri.EscapeDataString(Str(own, "id")) + "?uploadType=media", "application/json", file);
                else {
                    string edge = "tally" + Guid.NewGuid().ToString("N"), part = "--" + edge + "\r\nContent-Type: application/json; charset=UTF-8\r\n\r\n";
                    Drive("POST", Uploads + "?uploadType=multipart", "multipart/related; boundary=" + edge,
                        part + "{\"name\":\"" + name + "\",\"parents\":[\"" + Folder + "\"]}\r\n" + part + file + "\r\n--" + edge + "--");
                }
                sent = hash;
            }

            var others = new Dictionary<string, Device>(); bool newer = false;
            foreach (var f in there.Where(f => Str(f, "name").StartsWith("tally-") && Str(f, "name") != name).OrderBy(f => Str(f, "modifiedTime"), StringComparer.Ordinal)) {
                long size; if (long.TryParse(Str(f, "size"), out size) && size > Most) continue;
                if (wantOut) return;
                string modified = Str(f, "modifiedTime"), fileId = Str(f, "id");
                var d = Others.FirstOrDefault(o => o.Modified == fileId + " " + modified);
                if (d == null) { bool n; d = Read(Drive("GET", Files + "/" + Uri.EscapeDataString(fileId) + "?alt=media"), out n); newer |= n; }
                if (d == null || d.Id == id) continue;
                d.Modified = fileId + " " + modified; others[d.Id] = d;                // the newest file of a PC wins
            }
            Others = others.Values.OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase).ToArray();
            if (DateTime.UtcNow - asked > TimeSpan.FromDays(1)) Ask();
            Last = DateTime.Now; SaveCache("in");
            Note = newer ? "A PC runs a newer Tally. Update this one to include it." : "";
        }
        catch (Fail f) { Note = f.Message; }
        catch (WebException) { Note = "Offline. Other PCs are shown as last fetched."; }
        catch (IOException) { Note = "Offline. Other PCs are shown as last fetched."; }
        Changed();
    }

    // Name, address and picture of the signed-in account. The Drive permission Tally has already covers this. Without an answer sync goes on.
    void Ask() {
        try {
            var u = Get(Parse(Drive("GET", "https://www.googleapis.com/drive/v3/about?fields=user(displayName%2CemailAddress%2CphotoLink)")), "user") as Json; if (u == null) return;
            var who = new Account { Name = Clean(Str(u, "displayName"), 60), Email = Clean(Str(u, "emailAddress"), 100) };
            Uri photo;                                                               // fetched without the sign-in, and only from Google
            if (Uri.TryCreate(Regex.Replace(Str(u, "photoLink"), @"=s\d+$", "=s128"), UriKind.Absolute, out photo) && photo.Scheme == "https" && photo.Host.EndsWith(".googleusercontent.com")) {
                var r = send("GET", photo.AbsoluteUri, null, null, null); if (r.Status == 200 && r.Bytes != null && r.Bytes.Length < 1 << 20) who.Photo = r.Bytes;
            }
            Who = who; asked = DateTime.UtcNow;
        } catch (Fail) { } catch (WebException) { } catch (IOException) { }
    }

    // Kept with the PC's name: a copied folder gets its own id.
    string DeviceId() {
        var path = Path.Combine(home, "device.txt");
        if (File.Exists(path)) { var l = File.ReadAllLines(path); if (l.Length > 1 && l[0] == pc && Regex.IsMatch(l[1], "^[0-9a-f]{32}$")) return l[1]; }
        var id = Guid.NewGuid().ToString("N"); Directory.CreateDirectory(home); File.WriteAllLines(path, new[] { pc, id }); return id;
    }

    // ---- what goes up and what comes down ----

    // The user's name must not leave the PC: the home folder becomes "~", which also merges the home folders of several PCs.
    public static string Anon(string group, string user) {
        string top = Engine.Group(user), name = user.TrimEnd('\\').Split('\\').Last();
        if (group.Equals(top, StringComparison.OrdinalIgnoreCase) || group.StartsWith(top + "\\", StringComparison.OrdinalIgnoreCase)) group = "~" + group.Substring(top.Length);
        else if (group.StartsWith(Regex.Replace(user, "[^A-Za-z0-9]", "-"), StringComparison.OrdinalIgnoreCase)) group = "~";   // Claude's folder name for a session without one
        return string.Join("\\", group.Split('\\').Select(s => s.Equals(name, StringComparison.OrdinalIgnoreCase) ? "~" : s));
    }
    DayTotal[] Anonymous(DayTotal[] mine) {
        return mine.Select(d => new DayTotal { Day = d.Day, Model = d.Model, Group = Anon(d.Group, user), Tokens = d.Tokens, Answers = d.Answers, Cost = d.Cost }).ToArray();
    }
    object[][] Upload(DayTotal[] mine) {
        return Anonymous(mine).GroupBy(d => d.Day + "\n" + d.Model + "\n" + d.Group).OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => new object[] { g.First().Day, g.First().Model, g.First().Group, g.Sum(d => d.Tokens), g.Sum(d => d.Answers), Math.Round(g.Sum(d => d.Cost), 4) }).ToArray();
    }
    // what the window shows: pick is "all", "this" or the id of another PC
    public DayTotal[] Days(DayTotal[] mine, string pick) {
        if (State != "in" || pick == "this") return mine;
        var others = Others;
        if (pick == "all") return Anonymous(mine).Concat(others.SelectMany(d => d.Days)).ToArray();
        var one = others.FirstOrDefault(d => d.Id == pick); return one == null ? new DayTotal[0] : one.Days;
    }

    // Downloaded data is not trusted: one wrong value and the whole file is left out.
    static Device Read(string text, out bool newer) {
        var j = Parse(text); newer = Get(j, "version") is int && (int)Get(j, "version") > Format;
        DateTime updated; var rows = Get(j, "days") as object[];
        if (!(Get(j, "version") is int) || (int)Get(j, "version") != Format || rows == null || rows.Length > 100000 || !Regex.IsMatch(Str(j, "device"), "^[0-9a-f]{32}$")
            || !DateTime.TryParse(Str(j, "updated"), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out updated)) return null;
        var days = new DayTotal[rows.Length];
        for (int i = 0; i < rows.Length; i++) {
            var r = rows[i] as object[]; DateTime day; decimal tokens, answers, cost;
            if (r == null || r.Length != 6 || !(r[0] is string && r[1] is string && r[2] is string)
                || !DateTime.TryParseExact((string)r[0], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out day) || day.Year < 2020 || day > DateTime.UtcNow.AddDays(2)
                || !Number(r[3], out tokens) || !Number(r[4], out answers) || !Number(r[5], out cost)) return null;
            days[i] = new DayTotal { Day = (string)r[0], Model = Clean((string)r[1], 100), Group = Clean((string)r[2], 300), Tokens = (long)tokens, Answers = (long)answers, Cost = (double)cost };
        }
        return new Device { Id = Str(j, "device"), Name = Clean(Str(j, "name"), 40), Updated = updated.ToLocalTime(), Days = days, Text = text };
    }
    static bool Number(object v, out decimal n) {
        n = 0; if (!(v is int || v is long || v is decimal || v is double)) return false;
        double d = Convert.ToDouble(v); if (!(d >= 0 && d <= 1e13)) return false;       // small enough that 100,000 rows still add up
        n = (decimal)d; return true;
    }
    static string Clean(string s, int most) {
        var bad = Path.GetInvalidPathChars(); s = new string(s.Where(c => !char.IsControl(c) && Array.IndexOf(bad, c) < 0).Take(most).ToArray());
        return s == "" ? "Unknown" : s;
    }

    // ---- what is kept for offline ----

    void SaveCache(string state) {
        Directory.CreateDirectory(home);
        var text = new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Serialize(new { again = state == "again", sent, last = Last.ToString("o"), name = Who == null ? "" : Who.Name, email = Who == null ? "" : Who.Email, photo = Who == null || Who.Photo == null ? "" : Convert.ToBase64String(Who.Photo), devices = Others.Select(d => new[] { d.Modified, d.Text }).ToArray() });
        File.WriteAllText(cacheFile + ".tmp", text);
        if (File.Exists(cacheFile)) File.Replace(cacheFile + ".tmp", cacheFile, null); else File.Move(cacheFile + ".tmp", cacheFile);
    }
    void LoadCache() {
        try {
            if (!File.Exists(cacheFile)) return;
            var j = new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.DeserializeObject(File.ReadAllText(cacheFile)) as Json; if (j == null) return;
            if (Get(j, "again") as bool? == true) { State = "again"; Note = "Sign in again to keep adding up your PCs. This PC is still logging."; }
            sent = Str(j, "sent"); DateTime.TryParse(Str(j, "last"), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out Last);
            if (Str(j, "name") != "") Who = new Account { Name = Str(j, "name"), Email = Str(j, "email"), Photo = Str(j, "photo") == "" ? null : Convert.FromBase64String(Str(j, "photo")) };
            var all = new List<Device>();
            foreach (var e in (Get(j, "devices") as object[] ?? new object[0]).OfType<object[]>()) {
                bool n; var d = e.Length == 2 && e[1] is string ? Read((string)e[1], out n) : null;
                if (d != null) { d.Modified = e[0] as string; all.Add(d); }
            }
            Others = all.ToArray();
        } catch (ArgumentException) { } catch (FormatException) { } catch (InvalidOperationException) { } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
