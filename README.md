# Tally

Shows how many AI tokens Claude Code and Codex used on this PC, which models and project folders they went to, and about what
they are worth in API credits. It keeps its own log, so deleted sessions stay counted.
One small Windows program. Nothing goes online unless you choose "Sign in with Google" (see below), and the sign-ins of Claude Code and Codex are never read.

**Install.** Get [TallySetup.exe](../../releases/latest/download/TallySetup.exe) and double-click it (Windows 10 or 11, 64-bit). It installs for your
user without admin rights into `%LOCALAPPDATA%\Programs\Tally`, adds Start menu and desktop shortcuts and opens Tally. A newer setup updates it in
place. Remove it in Windows Settings > Apps > Installed apps; your usage log stays. It does not turn on "Start with Windows".

**Portable.** Or get just [Tally.exe](../../releases/latest/download/Tally.exe) and open it from any folder. Neither file is signed, so Windows may
warn about it the first time.

**Starts empty.** The download contains no usage. The first time you open it, Tally makes a new log on that PC, reads the Claude Code and Codex
sessions still on it, and logs new usage from then on. A PC that never used either one shows 0. Each PC keeps its own log.

**Use.** Start `Tally.exe`. Closing the window keeps it running next to the clock, where it logs new usage; "Quit" is in the menu of the icon there.
"Start with Windows" is off by default. As long as it is off, new sessions deleted while Tally is not running are missed.

**All your PCs (optional).** Click "Sign in" at the top right on each PC and the page adds them up; a picker shows all PCs, this PC or one of the others.
Your name and picture then open the account menu: your PCs, "Sync now" and "Sign out".
The button is only there in a program built with a Google client id (see Build).

- *What is uploaded:* one file per PC with a random device id, the PC's name, the time, and per day, model and project folder the tokens,
  answers and estimated cost. Folder names are the first three levels of the path, with your home folder written as `~`; folder names
  themselves are uploaded as they are. Never prompts, answers, session ids or log lines.
- *Where:* the hidden app data folder of your own Google Drive. Tally asks only for that folder and cannot see your files.
  From Google it also reads your name, email address and picture, to show them in the account menu. They stay on your PC.
- *When:* after the first read is complete, then every 5 minutes while Tally runs, only if the totals changed. Signed out, Tally makes no network request.
- *Sign out:* "Sign out" deletes the saved sign-in and the other PCs' numbers from this PC only; your other PCs stay signed in. This PC's file stays in
  your Drive. To cancel Tally's access everywhere, remove it at myaccount.google.com/connections.
- *Delete the synced data:* sign out on every PC, then on drive.google.com open Settings > Manage apps, and on Tally's line pick
  Options > "Delete hidden app data". A PC that is still signed in would upload its file again.
- *Counted twice:* each PC must have its own log. If you copy the `.tally` folder to another PC, that history counts on both. The same happens
  if you rename a PC or start over with an empty `.tally`, because the old file stays in Drive; delete the synced data to clean it up.

The sign-in is kept in `.tally\google-token.bin`, encrypted for your Windows user. `sync.json` there holds the other PCs' numbers for offline use.

**The log.** `%USERPROFILE%\.tally\usage.jsonl`, one line per answer, append only:
`[id, time, model, folder, session, input, cache read, cache write, of that 1-hour, output]`. Numbers only, never prompts or answers.
This is the file to back up. `state.json` beside it holds read positions and day totals; it can be deleted and is rebuilt.
If Tally 1 was used on the PC, what it saved in `%APPDATA%\Tally\usage-cache` is imported too.

**How it reads.** Windows reports changed transcripts in `.claude\projects`, `.codex\sessions` and `.codex\archived_sessions`. Tally reads only
their new bytes 5 seconds later, at most every 30 seconds. Once a minute it asks the known files for their size, because Codex keeps its file open
and Windows then reports nothing. All folders are checked at start and once an hour. Sessions that Codex has packed (`.jsonl.zst`) are read with the
unpacker inside Windows (`archiveint.dll`); if one cannot be read, the window says so. Tally never changes any of these files.

**The page.** Tokens and "worth about $X in API credits" for today, this week, this month and all time. Below, models and project folders
(share, tokens, worth) for whichever of those four you pick, then tokens by day. Dollar amounts are estimates from public API prices
(table in `Log.cs`, December 23, 2026).

**Build and test.** `build.cmd` uses the C# compiler inside Windows and writes `app\Tally.exe` and `app\TallySetup.exe`.
Sync is built in only if the file `google-client.txt` (not in this repository) lies beside it: line 1 the client id, line 2 the client secret of
a Google Cloud "Desktop app" OAuth client with the Drive API enabled. `Tally.exe --check | more` runs the self-test on made-up files,
`Tally.exe --once | more` reads once without a window (if Tally is already running, it only prints the saved numbers). `--tray` starts without a window. `TALLY_HOME` sets another log folder for tests,
`TALLY_THEME=light` or `dark` overrides the theme.

Files: `Log.cs` log and reader, `Sync.cs` Google sync, `Tally.cs` tray and window, `Tally.xaml` page, `Setup.cs` installer, `Check.cs` self-test.
`TALLY_SETUP_ROOT` makes the setup install into that folder and a test registry key instead, without asking.
