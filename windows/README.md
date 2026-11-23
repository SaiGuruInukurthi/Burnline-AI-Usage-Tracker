# Burnline for Windows

A native Windows build of Burnline, against the same contracts and the same
shared schema as the macOS app. C# / .NET 10, WinUI 3 when there is
something to show; until then, everything here is buildable and testable
from the command line, with no Visual Studio required.

The rules this port follows are in [the root AGENTS.md](../AGENTS.md), the
binding interface in [the contracts](../docs/contracts.md), and every tricky
case in [the edge-case register](../docs/edge-cases.md). Where a page of the
root docs disagrees with the code, the docs win.

## Layout

| Path | Holds |
|---|---|
| `Burnline.slnx` | The solution: every library, test project and tool below |
| `Packages/Sources/BurnlineCore` | Money (integer nanodollars), time (local calendar days), usage models, pricing vocabulary â€” imports nothing of Burnline |
| `Packages/Sources/BurnlineStore` | The schema runner, connection, repositories, ingestion writer, pricing, compaction â€” SQLite lives only here |
| `Packages/Sources/BurnlineProviders` | The Claude Code and Codex adapters, line and zstd reading, project identity |
| `Packages/Sources/BurnlineServices` | Services that drive the store: the pricing updater, the sync engine (actor, reconciler, watcher, maintenance), the quota actor and notifications |
| `Packages/Tests/` | One test project per library, xUnit v3, every guard proven to bite |
| `smoke/` | The WinUI 3 smoke window that proved the UI toolchain |
| `tools/CorpusGen` | Regenerates the shared conformance corpus's database |
| `scripts/` | The AGPL header check and the packaging scripts (dev certificate, MSIX, Velopack) |
| `.agent/` | Local-only working context (plan, ledger, notes) â€” untracked on purpose |

The dependency rule matches the Mac: Core imports nothing; Store imports
Core; Providers import Core and Store; Services import all three; UI (to
come) imports Core and Services, never Store.

## Building and testing

The only machine-wide requirement is the .NET 10 SDK. If the SDK is
installed per-user, invoke it by its full path
(`%LOCALAPPDATA%\Microsoft\dotnet\dotnet.exe`); a machine-wide install makes
bare `dotnet` work.

```sh
dotnet test --solution Burnline.slnx          # from this directory; all 781 tests
powershell -ExecutionPolicy Bypass -File scripts\check-headers.ps1
dotnet run --project tools\CorpusGen          # regenerate shared/conformance/corpus.sqlite
dotnet build BurnlineApp -p:Platform=x64      # the app itself (outside the solution)
```

`global.json` selects Microsoft.Testing.Platform as the test runner: plain
`dotnet test` uses it through `--solution`. When a `--filter` matches no
tests in one assembly, that assembly reports zero tests run â€” read each
assembly's line, not just the exit code.

Tests that read this machine's real provider history are opt-in and skipped
unless their variable is set; see the root AGENTS.md for the same rule on
the Mac side:

```sh
$env:BURNLINE_REAL_HISTORY = "1"; dotnet test --solution Burnline.slnx --filter "FullyQualifiedName~RealHistory"
```

## What exists, and what does not

Built and proven against the edge-case register: the schema runner and its
backups (EC-D3/D6/D9), the money and pricing math with integer round-half-even
(EC-R-series), the local calendar that never divides an epoch (EC-T-series),
the conformance corpus both platforms' suites read, both provider adapters
(Codex validated against real zstd rollouts, Claude against invented
fixtures â€” there is no login on this machine), the ingestion writer with
more-complete-wins dedup (EC-U3, EC-I-series), the pricing updater whose
files can never move a recorded price (EC-R4/R9), compaction that keeps
every figure (EC-D7/D8/D10/D11), the quota system with banked resets the
provider's own tools report (EC-Q-series), WSL discovery that never boots
a stopped distro, notifications that announce each limit, reset and
milestone exactly once, the sync engine that drives all of it â€”
watching native directories, sweeping every five minutes, compacting a
day at a time â€” and, feeding the coming interface, the aggregation,
status and catalog reads the dashboard and tray will bind to: ranges
resolved on the calendar with edges exact to the second, live activity,
the heat scale, project rename/merge, and a change feed no view polls. The phase-2 budgets are measured on a release build: an
idle sync 2 ms, 24,017 events/s sustained insert rate, 112 bytes stored
per event.

The app itself now exists as a skeleton (`windows/BurnlineApp/`, built
with `dotnet build windows\BurnlineApp -p:Platform=x64`): a dark-only
WinUI window with the day's figures, an H.NotifyIcon tray with open and
quit, Windows toasts behind the notification seam, the composition root
that opens the store off the UI thread and starts every loop, and the
store's failure surface with its ways out. On its first scratch launch
it imported the entire real Codex history unprompted â€” every figure
matching the test suite. The interface's data layer lives in
`BurnlineUI`: the figures `Format` writes (the same words the tray and
dashboard show), a `StatusModel` that follows pushed changes instead of
polling and starts the day over at midnight, and a plain
`DashboardModel` â€” tabs, ranges, filters, breakdown and chart series.

The dashboard's views are the window itself now: the toolbar (metric
and range), the four headline figures, a Win2D bar chart over the
range's buckets, the models breakdown with shares, and the limits
panel. The tray's left click opens a flyout â€” the Mac popover's plain
analog, borderless and always-on-top near the cursor, gone when it
loses focus â€” with today's figures, one card per quota window, the
live minute, and the way into the full dashboard. Every figure on
screen is pushed by the change feed; none is polled.

Phase 3 closed inside its gate, measured on a release build: idle CPU
0.104% of one core over 45 s tray-only (the Mac reports 0.0%), tray
memory 189.5 MB working set / 138.8 MB private (the Mac's footprint is
115 MB â€” the delta is the self-contained runtime), and every dashboard
range warm in at most 7.2 ms against the 100 ms budget, measured over a
copy of the real store and repeatable via an opt-in performance test.

Both distribution channels are proven. The MSIX channel packs the
published app with `makeappx` and signs it (`scripts\make-msix.ps1`,
after `scripts\make-cert.ps1` makes the dev certificate); its manifest
disables AppData write virtualization, so the packaged app writes the
same `%APPDATA%\Burnline` store a plain run does â€” one database across
channels â€” and uninstalling the package leaves the store alone. The
direct channel is Velopack: `scripts\pack-velopack.ps1` packs a
Setup.exe, a portable zip and the stable feed; the Setup installs
silently, and the app updates itself from the feed â€” check, download,
apply, restart. Both channels were proven on this machine: the packaged
app ran with identity, the installed app self-updated 0.4.5 â†’ 0.4.6 in
about nine seconds, and after either uninstall the store remained
byte-identical. Signing is deliberately unsigned for now on a
self-signed test certificate; the owner swaps in real signing before
release.

Not built yet: the visual layer (medals,
fire, achievements). Nothing here ships; figures for the performance
budgets are measured at each phase gate before a phase is called done.

## Debug runs

A debug build never opens the real database: unreleased migrations would
move it. Run against a scratch store, as the root AGENTS.md describes for
the Mac, keeping `BURNLINE_STORE_DIR`-style separation until the Windows
app grows its own launch flags.

## Licence

AGPL-3.0 with the attribution term of Section 7(b); see the root `LICENSE`
and `NOTICE`. Every `.cs` file carries the header, and `scripts\check-headers.ps1`
enforces it.
