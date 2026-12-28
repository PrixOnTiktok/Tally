# Tally

Shows how many AI tokens Claude Code and Codex used on this PC, which models and project folders they went to, and about what
they are worth in API credits. It keeps its own log, so deleted sessions stay counted.
One small Windows program, no installation. Nothing goes online and no sign-in is read.

**Download.** Get [Tally.exe](../../releases/latest/download/Tally.exe) and open it (Windows 10 or 11, 64-bit). The program is not signed, so Windows
may warn about it the first time.

**Starts empty.** The download contains no usage. The first time you open it, Tally makes a new log on that PC, reads the Claude Code and Codex
sessions still on it, and logs new usage from then on. A PC that never used either one shows 0. Each PC keeps its own log; they are not combined.

**Use.** Start `Tally.exe`. Closing the window keeps it running next to the clock, where it logs new usage; "Quit" is in the menu of the icon there.
"Start with Windows" is off by default. As long as it is off, new sessions deleted while Tally is not running are missed.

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

**Build and test.** `build.cmd` uses the C# compiler inside Windows and writes `app\Tally.exe`. `Tally.exe --check | more` runs the self-test on made-up files,
`Tally.exe --once | more` reads once without a window (if Tally is already running, it only prints the saved numbers). `--tray` starts without a window. `TALLY_HOME` sets another log folder for tests,
`TALLY_THEME=light` or `dark` overrides the theme.

Files: `Log.cs` log and reader, `Tally.cs` tray and window, `Tally.xaml` page, `Check.cs` self-test.
