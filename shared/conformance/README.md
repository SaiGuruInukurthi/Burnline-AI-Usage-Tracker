# Conformance corpus

A small database of invented usage plus the figures both platforms must
read from it, so the macOS and Windows implementations are held to the
same behaviour instead of merely the same words.

- `corpus.sqlite` — invented data written at an **older schema version
  (6)**, so every implementation must open it, migrate it through the
  table rebuilds and rollup backfills, and agree afterwards. Nothing in
  it is real usage; every timestamp, token count and cost is made up and
  anonymised.
- `expected.json` — the figures, **hand-computed beside the facts rather
  than derived from them**, which is the only way the pair can disagree.
  Costs are stored facts pinned at authoring time; the pricing rules that
  produced them are in the database itself (`pricing_versions`), and one
  event is a deliberate half-even rounding tie.

## Reading it

Copy `corpus.sqlite` somewhere writable first; never open it in place.
The database starts at schema version 6 and migrates to the version the
shipped `../schema/` reaches. Group the events by the time zone named in
`expected.json` (`America/New_York`, whose clocks fell back on
1 November 2026, so one local day there is exactly 25 hours).

## Provenance, and what is owed

The Mac suite authors the real corpus; this one is the **interim**,
authored by the Windows port from the same shipped schema on
21 November 2026. When the Mac-authored database arrives it supersedes
this file, and the expected figures then come from the Mac suite — both
sides keep reading whatever database and expectations sit here.
