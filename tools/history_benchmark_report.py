"""Summarize raw measurements without treating errors or empty rankings as fast results."""

import collections
import json
from pathlib import Path
import statistics
import subprocess
import sys

root = Path(__file__).resolve().parents[1]
source = root / (sys.argv[1] if len(sys.argv) > 1 else "artifacts/history-2026-11-12/results.json")
data = json.loads(source.read_text())
output = root / "docs/archive/2026-11-12-history-benchmark.md"
records = data["results"]
cases = ["ranking-2026", "ranking-all", "rider-2026", "rider-all"]


def commit_date(commit):
    return subprocess.check_output(["git", "show", "-s", "--format=%ad", "--date=short", commit], cwd=root, text=True).strip()


lines = [
    "# Historical ranking and rider HTTP benchmark — 2026-11-12",
    "",
    f"Status: {sum(bool(r.get('complete')) for r in records)} completed revisions; {len(records)} started. Raw results: `{source.relative_to(root).as_posix()}` (local ignored artifacts).",
    "",
    "## Method and limits",
    "",
    "The available history contains 74 API commits (71 first-parent) and 73 frontend commits. Selection follows changes to ranking/profile reads, calculators, response construction, caching, client queries and route loading. Documentation, Fantasy/live/round-only features, assets and purely cosmetic changes are excluded. This is a historical performance investigation, not an exhaustive benchmark of every intermediate cosmetic commit. The earliest available API source is 2026-08-13; earlier uncommitted chat work cannot be recovered from Git.",
    "",
    "Release builds of archived commits, sequentially on the same Windows machine. No source patches to historical applications. The currently checked-out application and database schema are not reverted. All revisions read the same current Supabase database using the anonymous read credential, through a local read-only proxy. The proxy blocks writes; scheduled Fantasy synchronization, point seeding and distributed coordination are disabled. No production cache is cleared or rebuilt.",
    "Environment recorded for this run: Windows, Intel Core i5-12400F, .NET SDK 10.0.401, Node 24.19.0, Python 3.10.11. Each API build retains its archived target framework and project dependencies; the installed SDK is not a claim that historical projects targeted .NET 10.",
    "",
    "Each case restarts the application process for each trial. `cold-process` includes first-request JIT, empty application memory/output caches, connection setup, database/PostgREST/network wait and serialization. It does NOT mean a cold PostgreSQL buffer cache or missing database preaggregation. Warm samples immediately repeat the identical URL in the same process. A warm response is not assumed to be a cache hit: upstream calls are counted. Application startup before accepting HTTP is excluded.",
    "",
    "Measured times are local HTTP response-body completion, not Cloudflare/Railway latency or browser render time. Read milliseconds measure the Supabase HTTP round trip and download, not isolated PostgreSQL execution. Summed read durations can overlap when requests run concurrently and must not be subtracted from total time to infer CPU time. The proxy preserves gzip compression and Content-Encoding for the original .NET handler. Upstream bytes count compressed transport; endpoint response bytes count decoded response data. Only same-method results should be compared, not older production measurements.",
    "An initial identity-encoding diagnostic series was stopped after detecting its transfer distortion. It remains in `results.identity.json` for traceability and is NOT combined with the gzip primary series or used to claim application regression.",
    "",
    "Three cold samples and six immediate warm samples per case. Tables show medians; ranges are retained below. A 200 with no ranking rows is not accepted as a valid ranking. All 72 saved main-series profile responses were additionally checked for Loic Bruni and a non-null rating. Failures are not assigned zero latency. Historical schemas, feature sets, calculators and database RPC implementations differ: these numbers compare historical CODE on TODAY'S database, not the actual historical production service. Differences in returned metrics are expected where algorithms changed; timing alone is not evidence of an equivalent workload or an optimization regression.",
    "",
    "Queries: `GET /api/v1/ranking?season=2026&category=elite_men&pageSize=20&sortBy=rating`, the same without `season`, `GET /api/v1/riders/18/overview?season=2026&category=elite_men`, and the same without `season`. Rider 18 is Loic Bruni. Small response page size does not restrict the ranking calculation field.",
    "",
    "**Observed current source path:** the latest ranking requests receive an empty list (2-byte body) from `get_ranking_input_packages`, then call `get_ranking_data`. Their cold timings therefore measure the raw fallback, NOT a populated preaggregation-package hit. The rider route uses `get_rider_input_data`; points-summary fallback is also visible. No historical-package rebuild was authorized or performed. Comparing commits does not recreate the package availability, SQL functions, indexes or network conditions of their original dates.",
    "",
    "## Main findings",
    "",
    "- The clearest reuse milestone is `a08e3ee` → `2e51e20`: all-season rider cold median 15,232 → 6,640 ms (56% lower), immediate warm 5,832 → 165 ms (35× faster). All-season cold upstream calls fell 12 → 9 and warm calls 6 → 3. The response size remained 157,130 bytes in both snapshots. This is evidence of reuse, not a claim that every metric stayed identical across the entire history.",
    "- Earliest → latest ranking cold medians: 2026 1,690 → 1,407 ms; all seasons 6,377 → 2,853 ms. Earliest/latest profiles are NOT equivalent: the old all-season response was 39,256 bytes, latest 153,912 bytes. Do not select the oldest tiny profile as the best implementation of today's complete overview.",
    "- Current immediate warm ranking median is about 4 ms with zero upstream reads. Current warm rider medians are 187 ms (2026) and 301 ms (all), with two presentation reads. A warm request is not necessarily a pure HTTP output-cache hit.",
    "- The separate UI-comparison workload is materially larger: latest cold ranking 2,059 ms (2026), 5,271 ms (all). Its earliest measured comparison implementation (`04fe9e6`) was 2,140 / 5,322 ms. This series does not establish a large sustained reduction in that workload, despite clear gains in some standalone reads; differences this small can be network/database noise.",
    "- Current all-season profile cold median is 10,646 ms. Its longest individual upstream request is `get_rider_input_data`; that source wait dominates. This is a priority for a separate database/read-path investigation, not evidence that C# alone spends ten seconds calculating ratings.",
    "- The read-sharing change `d23a5fc` → `cb3923c` improves fresh 2026 details 1,458 → 918 ms, but regresses warm details 106 → 201 ms (2026), 214 → 287 ms (all). The trade-off and code ordering are described below. Tiny shifts between adjacent commits remain inconclusive with live network/database variance and three cold trials.",
    "",
    "## Evolution of the work being measured",
    "",
    "1. **August: preaggregation and smaller packages** (`df1e64c`, `33ea28b`). These revisions try to move reusable session preparation into database packages and reduce transfer. Their historical benefit cannot be reconstructed simply by running old C# against today's SQL and package state. This run must not be described as a complete preaggregation-on/off experiment.",
    "2. **August: category isolation, confidence and consistency revisions** (`e689177`–`0d5054f`). These change metric preparation and/or algorithms. Returning different ratings is expected across those versions, not evidence of a benchmark failure. Category remains Elite Men in every test.",
    "3. **August: complete rider overview** (`196fb40`, `158473c`). Overview grows to include results, tracks, historical team data and charts. More work and duplicate reads are visible. Comparing its latency with the smaller initial profile without acknowledging the extra data would be misleading.",
    "4. **August–September: ranking movement** (`04fe9e6`–`747be66`). Comparing positions requires a baseline ranking context. The supplementary series explicitly enables it; the basic series alone does not represent that whole UI request.",
    "5. **September: snapshot reuse and lighter inputs** (`2e51e20`, `c6bce53`). Expensive rider/session work is shared, and points-position reads no longer need the same heavy detail payload. This is the clearest observed removal of duplicate work.",
    "6. **October: prepared/typed paths, parser and calculator changes** (`2efd84a`–`a74d740`). They target repeated preparation, JSON allocations, sorting and incident analysis. Calculator-independent input packages retain dynamic calculations in the API (`a3e913f`). A reduction in allocations or coupling is not itself proof of lower HTTP latency when source reads dominate.",
    "7. **October: structural cleanup and JSON contracts** (`895bfbf`, `f9b044f`). Responsibilities and serialization are reorganized. Keep these separate from a claim that a faster historical response necessarily contains the same features or contract.",
    "8. **Late October: improved dynamic incidents and cumulative rating** (`66e062b`, `d23a5fc`). The rating chart now reflects the aggregate after each round, adding actual computation. This is a feature cost, not just a slower version of an unchanged per-round chart.",
    "9. **Late October–November: shared reads and client bundles** (`cb3923c`, frontend `7135641`). They reduce duplicate requests and group filter reads. Shared calls can still form a longer sequential dependency; warm profiles demonstrate that trade-off. Frontend cache/navigation is measured independently below.",
    "10. **November: eager routes and removal of entrance delay** (frontend `9ca766c`, `3d62345`, `630b25c`). These target perceived navigation and immediate filter feedback rather than database calculations. The local browser experiment is not a measurement of production chunk downloads or cold page startup.",
    "",
    "## Cold-process medians (milliseconds)",
    "",
    "| Commit | Date | Change | Ranking 2026 | Ranking all | Rider 2026 | Rider all |",
    "|---|---|---|---:|---:|---:|---:|",
]

# A tests-only commit was measured as a negative control, not a performance milestone.
records = [r for r in records if r["commit"] != "f2d47f8"]


def samples(record, case, mode):
    return [s for s in record["samples"] if s.get("case") == case and s.get("mode") == mode and s.get("status") == 200 and (not case.startswith("ranking") or s.get("items", 0) > 0)]


def median(record, case, mode):
    values = samples(record, case, mode)
    return f"{statistics.median(s['ms'] for s in values):.1f}" if values else "unavailable"


for record in records:
    lines.append("| `" + record["commit"] + "` | " + commit_date(record["commit"]) + " | " + record["subject"].replace("|", "/") + " | " + " | ".join(median(record, c, "cold-process") for c in cases) + " |")

lines += ["", "## Warm medians (milliseconds)", "", "| Commit | Ranking 2026 | Ranking all | Rider 2026 | Rider all |", "|---|---:|---:|---:|---:|"]
for record in records:
    lines.append("| `" + record["commit"] + "` | " + " | ".join(median(record, c, "warm") for c in cases) + " |")
lines += ["", "## Ranges, upstream reads and response sizes", "", "| Commit | Case | Cold min–max ms | Warm min–max ms | Median cold / warm upstream calls | Median cold upstream bytes (wire) | Decoded response bytes |", "|---|---|---:|---:|---:|---:|---:|"]
for record in records:
    for case in cases:
        cold, warm = samples(record, case, "cold-process"), samples(record, case, "warm")
        def span(ss):
            return f"{min(s['ms'] for s in ss):.1f}–{max(s['ms'] for s in ss):.1f}" if ss else "unavailable"
        def calls(ss):
            return str(statistics.median(len(s["reads"]) for s in ss)) if ss else "—"
        upstream_bytes = statistics.median(sum(q.get("bytes", 0) for q in s["reads"]) for s in cold) if cold else "—"
        lines.append(f"| `{record['commit']}` | {case} | {span(cold)} | {span(warm)} | {calls(cold)} / {calls(warm)} | {upstream_bytes} | {cold[0]['bytes'] if cold else '—'} |")
lines += ["", "## Longest upstream response (cold process)", "", "These are individual HTTP read durations, not isolated SQL execution or sums of overlapping reads.", "", "| Commit | Case | Median total ms | Longest read path | Median duration of the longest read ms |", "|---|---|---:|---|---:|"]
for record in records:
    if record["commit"] not in ("a74d740", "d23a5fc", "cb3923c", "ed0d524"):
        continue
    for case in cases:
        ss = samples(record, case, "cold-process")
        top = [max((q for q in s["reads"] if "ms" in q), key=lambda q: q["ms"], default={}) for s in ss]
        top = [q for q in top if q]
        if top:
            lines.append(f"| `{record['commit']}` | {case} | {median(record, case, 'cold-process')} | `{collections.Counter(q['path'] for q in top).most_common(1)[0][0]}` | {statistics.median(q['ms'] for q in top):.1f} |")
lines += ["", "## Errors and safety checks", ""]
for record in records:
    issues = collections.Counter((s.get("case"), s.get("status", s.get("error"))) for s in record["samples"] if s.get("status") != 200)
    blocked = sum(bool(read.get("blocked")) for s in record["samples"] for read in s.get("reads", []))
    if record.get("error") or issues or blocked:
        lines.append(f"- `{record['commit']}`: {record.get('error', '')}; failures={dict(issues)}; blocked write attempts={blocked}.")
if lines[-1] == "":
    lines.append("No startup/build/HTTP failures or blocked database-write attempts in the recorded samples.")
lines += [
    "", "## Interpretation boundaries and verified code changes", "",
    "- `5ca1e6f` adds current rider presentation reads (`GetCurrentPresentationAsync`). Warm profiles now still query `riders` and `rider_team_history` even when the expensive ranking snapshot is reused. The observed two warm upstream calls are therefore not evidence that snapshot caching failed.",
    "- `d23a5fc` adds cumulative rating after each round; this is additional historical computation, not merely a replacement serializer or an equivalent smaller response.",
    "- `2e51e20` targets rider/session reuse; `c6bce53` separates ranking input from detail/points data; `2efd84a`, `f741e2b` and `6b3fb26` change prepared/typed read paths. Whether those paths are actually usable depends on today's RPC/package versions. Do not attribute all observed time differences to C# alone.",
    "- `a3e913f` moves to calculator-independent input packages; calculator changes no longer need a rebuilt package of calculated scores. This benchmark does not rebuild historical packages or restore the historical database functions.",
    "- `68395f0` and `a74d740` optimize calculators; `66e062b` changes incident detection. Calculator revisions can change returned numbers, so response-size equality is not numerical parity.",
    "- `cb3923c` shares rider reads and removes repeated ranking work for points position. `ed0d524` mostly formats/simplifies code: its timing difference must not automatically be called an improvement.",
    "- A warm-profile trade-off is visible after `cb3923c`: `GetOverviewAsync` awaits the shared team-history task before calling statistics, which starts the rider-presentation read. Previously these presentation reads could overlap. Fewer duplicate reads need not mean shorter latency; the measured warm regression is reported rather than hidden. No application fix was made during this investigation.",
    "- The tests-only commit `f2d47f8` was measured as a negative control and is excluded from the milestone tables. Runtime-identical controls can still differ due to live database/network variance; this is why small differences are not ranked as reliable improvements.",
]


def load_series(folder):
    path = root / "artifacts" / folder / "results.json"
    return json.loads(path.read_text())["results"] if path.exists() else []


comparisons = load_series("history-comparison-2026-11-12")
lines += ["", "## Ranking with previous-round position comparison", "", "Independent supplementary series, reusing the exact main-series published binaries: `comparison=previousRound`, three cold and six warm samples per case. This matches the additional ranking comparison workload used by the UI. Its measurements were taken later; do not subtract a main-series median from this series to infer the exact cost of comparison.", "", "| Commit | Change | 2026 cold ms | All cold ms | 2026 warm ms | All warm ms | All cold / warm upstream calls |", "|---|---|---:|---:|---:|---:|---:|"]
for record in comparisons:
    cold, warm = samples(record, "ranking-ui-all", "cold-process"), samples(record, "ranking-ui-all", "warm")
    reads = lambda ss: statistics.median(len(s["reads"]) for s in ss) if ss else "—"
    lines.append(f"| `{record['commit']}` | {record['subject'].replace('|', '/')} | {median(record, 'ranking-ui-2026', 'cold-process')} | {median(record, 'ranking-ui-all', 'cold-process')} | {median(record, 'ranking-ui-2026', 'warm')} | {median(record, 'ranking-ui-all', 'warm')} | {reads(cold)} / {reads(warm)} |")

expiry = load_series("history-expiry-2026-11-12")
lines += ["", "## After 35 seconds idle — current API", "", "Exploratory single-trial check per case, not a statistically robust latency estimate. Same process: first request, two immediate repeats, then 35 seconds idle and another request. Current ranking output cache, calculation snapshots and process input packages have 30-second lifetimes; these are separate layers, and expiry can resume upstream reads without a process restart. Actual call counts identify that work. Cache-coherence polling is disabled for every historical run.", "", "| Case | Cold ms | Immediate warm median ms | After idle ms | Cold / warm / idle upstream calls |", "|---|---:|---:|---:|---:|"]
for record in expiry:
    for case in cases:
        groups = [samples(record, case, m) for m in ("cold-process", "warm", "cache-expiry")]
        reads = [statistics.median(len(s["reads"]) for s in ss) if ss else "—" for ss in groups]
        lines.append(f"| {case} | {median(record, case, 'cold-process')} | {median(record, case, 'warm')} | {median(record, case, 'cache-expiry')} | {' / '.join(map(str, reads))} |")

browser = load_series("history-browser-2026-11-12")
lines += ["", "## Frontend findings", "", "- `beea417` retains fresh filter dictionaries across quick returns: cached ranking/profile navigation went from four dictionary requests to zero in this experiment. First navigation still used five requests because the independent dictionaries were all initially needed.", "- `7135641` bundles the filter dictionaries: first navigation uses two requests instead of five, for both pages (page data plus filter options). The requests were parallel previously, so this is not a proportional five-to-two latency reduction.", "- `9ca766c` → `3d62345`: first rider SPA navigation median 910 → 333 ms in this setup, after eager route loading replaces lazy modules. Loading work can move into the initial application bundle; that initial website cost is excluded here. This does not demonstrate a threefold production end-to-end improvement.", "- Latest tested source (`4593e58`): first ranking about 288 ms / cached 77 ms; first rider about 334 ms / cached 82 ms, with the same fixed 120 ms API delay. The later Home-only and background-speed commits are excluded from these target-page milestones. Local module evaluation, React/chart work and readiness polling are included; do not add these numbers mechanically to the separately measured API medians."]
lines += ["", "## Historical frontend navigation — isolated browser experiment", "", "Three trials per page and mode, headless Chromium at 1280×900, reduced-motion preference enabled, current installed dependency versions for every archived frontend source. API responses are real current responses replayed locally with a fixed 120 ms delay. This is NOT a historical locked-dependency build, a real backend benchmark, or production Cloudflare/Railway latency. It measures first SPA navigation from About and a return with the same browser query cache; it does not measure a cold initial website URL load or the end of all animations. Browser work runs after the API series to avoid CPU contention.", "", "Readiness requires loaded ranking rows or the real rider heading and statistics section. Samples with missing fixtures, fixture priming, build failure or no confirmed loaded data are excluded, never reported as fast. Request counts cover navigation through readiness plus 500 ms, including background refresh started in that window, not every possible future request. Cached data can be visible before that refresh finishes.", "", "| Commit | Change | Ranking first / cached ms | Rider first / cached ms | Ranking first / cached API calls | Rider first / cached API calls |", "|---|---|---:|---:|---:|---:|"]
browser_issues = []
for record in browser:
    def browser_samples(kind, mode):
        return [s for s in record["samples"] if s["kind"] == kind and s["mode"] == mode and not s.get("error") and not s.get("missing") and not s.get("fixturePriming")]
    def browser_pair(kind, key):
        values = []
        for mode in ("first-navigation", "cached-navigation"):
            ss = browser_samples(kind, mode)
            values.append(f"{statistics.median(s[key] if key == 'visibleMs' else len(s[key]) for s in ss):.1f}" if ss else "unavailable")
        return " / ".join(values)
    lines.append(f"| `{record['commit']}` | {record['subject'].replace('|', '/')} | {browser_pair('ranking', 'visibleMs')} | {browser_pair('rider', 'visibleMs')} | {browser_pair('ranking', 'apiCalls')} | {browser_pair('rider', 'apiCalls')} |")
    bad = [s for s in record["samples"] if s.get("error") or s.get("missing") or s.get("fixturePriming")]
    if record.get("error") or bad:
        browser_issues.append(f"- `{record['commit']}`: build/runtime={record.get('error', 'none')}; {len(bad)} excluded samples. Reasons: " + "; ".join(sorted({s.get("error", "fixture priming or missing fixture") for s in bad})))
lines += ["", "### Browser exclusions", ""] + (browser_issues or ["None."])
all_api_records = data["results"] + comparisons + expiry
all_api_samples = [s for r in all_api_records for s in r["samples"]]
all_browser_samples = [s for r in browser for s in r["samples"]]
unstable = []
for record in all_api_records:
    for case in {s.get("case") for s in record["samples"]}:
        hashes = {s.get("sha256") for s in record["samples"] if s.get("case") == case and s.get("status") == 200}
        if len(hashes) > 1:
            unstable.append(f"{record['commit']}:{case}")
lines += ["", "## Coverage and response stability", "", f"Main API series: {len(data['results'])} revisions including one test-only noise control. Comparison supplement: {len(comparisons)} revisions. Expiry supplement: {len(expiry)} revision. Recorded API requests: {len(all_api_samples)}; non-200/error samples: {sum(s.get('status') != 200 for s in all_api_samples)}. Browser: {len(browser)} revisions, {len(all_browser_samples)} attempted navigation samples, {sum(not s.get('error') and not s.get('missing') and not s.get('fixturePriming') for s in all_browser_samples)} usable timing samples.", "", "Within each revision, identical case responses are checked by SHA-256 across cold/warm/expiry requests. " + ("Observed differences: " + ", ".join(unstable) if unstable else "No differences observed.") + " This is an input/output stability check for the benchmark, not a requirement that changed historical algorithms produce the same scores across different commits."]

lines += ["", "## Reproduction", "", "```powershell", "python tools/history_http_benchmark.py --rounds 3 --warm 2 --output artifacts/history-2026-11-12", "# Supplement: select the supported comparison revisions listed in the table", "python tools/history_http_benchmark.py --commits ed0d524 --cases ranking-ui-2026 ranking-ui-all --rounds 3 --warm 2 --reuse-builds-from artifacts/history-2026-11-12 --output artifacts/history-comparison-2026-11-12", "python tools/history_http_benchmark.py --commits ed0d524 --rounds 1 --warm 2 --expiry 35 --reuse-builds-from artifacts/history-2026-11-12 --output artifacts/history-expiry-2026-11-12", "# Set PLAYWRIGHT_MODULE to an installed Playwright directory before browser runs", "node tools/history_browser_benchmark.mjs", "python tools/history_benchmark_report.py", "```", "", "Local Supabase read configuration is loaded from development settings/user secrets and never saved in results. Logs, archived sources, response fixtures and raw timing JSON remain in ignored artifacts, not Git."]
output.write_text("\n".join(lines) + "\n", encoding="utf-8")
print(output)
