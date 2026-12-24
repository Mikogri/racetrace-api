# Historical ranking and rider HTTP benchmark — 2026-11-12

Status: 36 completed revisions; 36 started. Raw results: `artifacts/history-2026-11-12/results.json` (local ignored artifacts).

## Method and limits

The available history contains 74 API commits (71 first-parent) and 73 frontend commits. Selection follows changes to ranking/profile reads, calculators, response construction, caching, client queries and route loading. Documentation, Fantasy/live/round-only features, assets and purely cosmetic changes are excluded. This is a historical performance investigation, not an exhaustive benchmark of every intermediate cosmetic commit. The earliest available API source is 2026-08-13; earlier uncommitted chat work cannot be recovered from Git.

Release builds of archived commits, sequentially on the same Windows machine. No source patches to historical applications. The currently checked-out application and database schema are not reverted. All revisions read the same current Supabase database using the anonymous read credential, through a local read-only proxy. The proxy blocks writes; scheduled Fantasy synchronization, point seeding and distributed coordination are disabled. No production cache is cleared or rebuilt.
Environment recorded for this run: Windows, Intel Core i5-12400F, .NET SDK 10.0.401, Node 24.19.0, Python 3.10.11. Each API build retains its archived target framework and project dependencies; the installed SDK is not a claim that historical projects targeted .NET 10.

Each case restarts the application process for each trial. `cold-process` includes first-request JIT, empty application memory/output caches, connection setup, database/PostgREST/network wait and serialization. It does NOT mean a cold PostgreSQL buffer cache or missing database preaggregation. Warm samples immediately repeat the identical URL in the same process. A warm response is not assumed to be a cache hit: upstream calls are counted. Application startup before accepting HTTP is excluded.

Measured times are local HTTP response-body completion, not Cloudflare/Railway latency or browser render time. Read milliseconds measure the Supabase HTTP round trip and download, not isolated PostgreSQL execution. Summed read durations can overlap when requests run concurrently and must not be subtracted from total time to infer CPU time. The proxy preserves gzip compression and Content-Encoding for the original .NET handler. Upstream bytes count compressed transport; endpoint response bytes count decoded response data. Only same-method results should be compared, not older production measurements.
An initial identity-encoding diagnostic series was stopped after detecting its transfer distortion. It remains in `results.identity.json` for traceability and is NOT combined with the gzip primary series or used to claim application regression.

Three cold samples and six immediate warm samples per case. Tables show medians; ranges are retained below. A 200 with no ranking rows is not accepted as a valid ranking. All 72 saved main-series profile responses were additionally checked for Loic Bruni and a non-null rating. Failures are not assigned zero latency. Historical schemas, feature sets, calculators and database RPC implementations differ: these numbers compare historical CODE on TODAY'S database, not the actual historical production service. Differences in returned metrics are expected where algorithms changed; timing alone is not evidence of an equivalent workload or an optimization regression.

Queries: `GET /api/v1/ranking?season=2026&category=elite_men&pageSize=20&sortBy=rating`, the same without `season`, `GET /api/v1/riders/18/overview?season=2026&category=elite_men`, and the same without `season`. Rider 18 is Loic Bruni. Small response page size does not restrict the ranking calculation field.

**Observed current source path:** the latest ranking requests receive an empty list (2-byte body) from `get_ranking_input_packages`, then call `get_ranking_data`. Their cold timings therefore measure the raw fallback, NOT a populated preaggregation-package hit. The rider route uses `get_rider_input_data`; points-summary fallback is also visible. No historical-package rebuild was authorized or performed. Comparing commits does not recreate the package availability, SQL functions, indexes or network conditions of their original dates.

## Main findings

- The clearest reuse milestone is `a08e3ee` → `2e51e20`: all-season rider cold median 15,232 → 6,640 ms (56% lower), immediate warm 5,832 → 165 ms (35× faster). All-season cold upstream calls fell 12 → 9 and warm calls 6 → 3. The response size remained 157,130 bytes in both snapshots. This is evidence of reuse, not a claim that every metric stayed identical across the entire history.
- Earliest → latest ranking cold medians: 2026 1,690 → 1,407 ms; all seasons 6,377 → 2,853 ms. Earliest/latest profiles are NOT equivalent: the old all-season response was 39,256 bytes, latest 153,912 bytes. Do not select the oldest tiny profile as the best implementation of today's complete overview.
- Current immediate warm ranking median is about 4 ms with zero upstream reads. Current warm rider medians are 187 ms (2026) and 301 ms (all), with two presentation reads. A warm request is not necessarily a pure HTTP output-cache hit.
- The separate UI-comparison workload is materially larger: latest cold ranking 2,059 ms (2026), 5,271 ms (all). Its earliest measured comparison implementation (`04fe9e6`) was 2,140 / 5,322 ms. This series does not establish a large sustained reduction in that workload, despite clear gains in some standalone reads; differences this small can be network/database noise.
- Current all-season profile cold median is 10,646 ms. Its longest individual upstream request is `get_rider_input_data`; that source wait dominates. This is a priority for a separate database/read-path investigation, not evidence that C# alone spends ten seconds calculating ratings.
- The read-sharing change `d23a5fc` → `cb3923c` improves fresh 2026 details 1,458 → 918 ms, but regresses warm details 106 → 201 ms (2026), 214 → 287 ms (all). The trade-off and code ordering are described below. Tiny shifts between adjacent commits remain inconclusive with live network/database variance and three cold trials.

## Evolution of the work being measured

1. **August: preaggregation and smaller packages** (`df1e64c`, `33ea28b`). These revisions try to move reusable session preparation into database packages and reduce transfer. Their historical benefit cannot be reconstructed simply by running old C# against today's SQL and package state. This run must not be described as a complete preaggregation-on/off experiment.
2. **August: category isolation, confidence and consistency revisions** (`e689177`–`0d5054f`). These change metric preparation and/or algorithms. Returning different ratings is expected across those versions, not evidence of a benchmark failure. Category remains Elite Men in every test.
3. **August: complete rider overview** (`196fb40`, `158473c`). Overview grows to include results, tracks, historical team data and charts. More work and duplicate reads are visible. Comparing its latency with the smaller initial profile without acknowledging the extra data would be misleading.
4. **August–September: ranking movement** (`04fe9e6`–`747be66`). Comparing positions requires a baseline ranking context. The supplementary series explicitly enables it; the basic series alone does not represent that whole UI request.
5. **September: snapshot reuse and lighter inputs** (`2e51e20`, `c6bce53`). Expensive rider/session work is shared, and points-position reads no longer need the same heavy detail payload. This is the clearest observed removal of duplicate work.
6. **October: prepared/typed paths, parser and calculator changes** (`2efd84a`–`a74d740`). They target repeated preparation, JSON allocations, sorting and incident analysis. Calculator-independent input packages retain dynamic calculations in the API (`a3e913f`). A reduction in allocations or coupling is not itself proof of lower HTTP latency when source reads dominate.
7. **October: structural cleanup and JSON contracts** (`895bfbf`, `f9b044f`). Responsibilities and serialization are reorganized. Keep these separate from a claim that a faster historical response necessarily contains the same features or contract.
8. **Late October: improved dynamic incidents and cumulative rating** (`66e062b`, `d23a5fc`). The rating chart now reflects the aggregate after each round, adding actual computation. This is a feature cost, not just a slower version of an unchanged per-round chart.
9. **Late October–November: shared reads and client bundles** (`cb3923c`, frontend `7135641`). They reduce duplicate requests and group filter reads. Shared calls can still form a longer sequential dependency; warm profiles demonstrate that trade-off. Frontend cache/navigation is measured independently below.
10. **November: eager routes and removal of entrance delay** (frontend `9ca766c`, `3d62345`, `630b25c`). These target perceived navigation and immediate filter feedback rather than database calculations. The local browser experiment is not a measurement of production chunk downloads or cold page startup.

## Cold-process medians (milliseconds)

| Commit | Date | Change | Ranking 2026 | Ranking all | Rider 2026 | Rider all |
|---|---|---|---:|---:|---:|---:|
| `c70aaa2` | 2026-08-13 | Initial stable API snapshot | 1690.4 | 6377.2 | 1761.0 | 7356.1 |
| `df1e64c` | 2026-08-13 | Optimize ranking data with session preaggregation | 2598.5 | 8107.1 | 1613.0 | 6796.6 |
| `295fd16` | 2026-08-16 | Save current API and ranking baseline | 2331.9 | 3683.1 | 3181.1 | 12639.2 |
| `33ea28b` | 2026-08-16 | Reduce ranking preaggregate transfer | 1694.3 | 5177.2 | 2867.4 | 10325.4 |
| `e689177` | 2026-08-17 | Enforce category isolation in rider metrics | 1569.4 | 6996.6 | 3384.6 | 9484.6 |
| `1f91c12` | 2026-08-17 | Decouple confidence from performance ratings | 1721.5 | 5406.8 | 3111.1 | 9987.1 |
| `5ca1e6f` | 2026-08-24 | Save analytics and consistency baseline | 1924.5 | 4365.1 | 2724.9 | 10796.0 |
| `0d5054f` | 2026-08-24 | Calibrate consistency against incident frequency | 1336.8 | 2758.1 | 1943.6 | 5245.2 |
| `196fb40` | 2026-08-28 | Include rider detail data in overview response | 2682.2 | 5829.1 | 4138.4 | 15906.1 |
| `158473c` | 2026-08-28 | Fix rider team history overview contract | 3886.5 | 8390.3 | 6321.8 | 20174.8 |
| `04fe9e6` | 2026-08-30 | Add ranking position change comparison | 2099.1 | 4913.4 | 4042.2 | 11409.0 |
| `ec9edf8` | 2026-08-31 | Compare filtered rankings with default context | 4381.0 | 7993.5 | 4715.0 | 15631.5 |
| `747be66` | 2026-08-31 | Handle ranking comparison edge cases | 2760.5 | 6333.1 | 4443.0 | 16493.8 |
| `b0bda98` | 2026-09-14 | Refactor API structure and consolidate chart statistics with regression coverage | 2216.3 | 5225.8 | 4126.0 | 14678.2 |
| `6182678` | 2026-09-22 | Refactor database-backed display metadata and include prediction experiments | 2189.8 | 7118.9 | 4403.3 | 14322.1 |
| `a08e3ee` | 2026-09-29 | Add round analytics and combined results; fix ranking comparisons and timing | 2054.8 | 5126.6 | 4351.2 | 15232.1 |
| `2e51e20` | 2026-09-30 | Reuse rider snapshots and session packages; preserve ranking parity and tied cutoffs | 2029.1 | 4874.4 | 2386.1 | 6639.5 |
| `c6bce53` | 2026-09-30 | Separate ranking read packages and lightweight points summaries | 1680.9 | 4104.9 | 2585.0 | 6238.7 |
| `f0e1e8f` | 2026-10-01 | Promote conservative sector incident detection and audit ranking impact | 1673.8 | 5131.6 | 2917.7 | 7435.8 |
| `b935d76` | 2026-10-03 | chore: preserve current read optimizations as parity baseline | 1958.1 | 5411.7 | 2283.7 | 9124.7 |
| `2efd84a` | 2026-10-04 | Optimize prepared rider detail and shared ranking reads | 2066.5 | 4952.7 | 2503.3 | 8445.1 |
| `f741e2b` | 2026-10-04 | Guard prepared reads against incomplete finish envelopes | 2255.9 | 7049.6 | 3175.3 | 6160.8 |
| `6b3fb26` | 2026-10-04 | Optimize ranking database reads and compact package parsing | 3134.6 | 6918.5 | 2344.0 | 10213.1 |
| `3bad323` | 2026-10-11 | Add calculation coherence, shared Fantasy jobs, contracts and architecture audit | 1960.7 | 3988.9 | 2368.6 | 7027.6 |
| `a3e913f` | 2026-10-11 | Use calculator-independent input packages and fix read-path parity | 1955.1 | 4259.1 | 1867.7 | 13795.5 |
| `68395f0` | 2026-10-13 | Refactor DTOs and optimize pace, consistency and result score calculators | 2041.3 | 3878.0 | 1615.6 | 13314.4 |
| `a74d740` | 2026-10-13 | Optimize pace calculation and add ranking cache refresh | 1520.0 | 3903.6 | 2006.3 | 13387.7 |
| `895bfbf` | 2026-10-17 | refactor: simplify API services and remove rider similarity | 1559.8 | 3721.9 | 2102.3 | 13598.2 |
| `f9b044f` | 2026-10-17 | refactor: separate service responsibilities and standardize camelCase API | 1814.9 | 3192.2 | 1574.4 | 11181.9 |
| `8d2ae58` | 2026-10-17 | fix: exclude DNS from final starts without changing qualification | 1377.1 | 2848.4 | 1440.2 | 10809.0 |
| `f210085` | 2026-10-19 | Prepare Railway deployment and harden API request boundaries | 1433.2 | 2998.1 | 1485.9 | 11895.8 |
| `66e062b` | 2026-10-27 | Improve dynamic incident detection and preserve offline research benchmarks | 1427.6 | 3022.1 | 1645.1 | 11588.2 |
| `d23a5fc` | 2026-10-27 | Add cumulative rider rating history and read-path benchmark timings | 1383.9 | 2819.0 | 1457.9 | 11151.6 |
| `cb3923c` | 2026-10-29 | Optimize shared read paths and bundle filters, Home and Compare inputs | 1350.5 | 2908.1 | 917.5 | 11155.7 |
| `ed0d524` | 2026-11-10 | Standardize C# formatting and simplify data projections | 1407.3 | 2853.1 | 963.6 | 10645.9 |

## Warm medians (milliseconds)

| Commit | Ranking 2026 | Ranking all | Rider 2026 | Rider all |
|---|---:|---:|---:|---:|
| `c70aaa2` | 5.3 | 3.8 | 9.2 | 37.8 |
| `df1e64c` | 3.8 | 4.0 | 11.1 | 38.1 |
| `295fd16` | 3.4 | 4.0 | 8.1 | 25.8 |
| `33ea28b` | 6.3 | 3.5 | 8.9 | 27.4 |
| `e689177` | 3.8 | 3.9 | 8.9 | 29.3 |
| `1f91c12` | 3.4 | 5.1 | 8.8 | 26.4 |
| `5ca1e6f` | 7.2 | 4.1 | 137.2 | 202.4 |
| `0d5054f` | 3.4 | 3.7 | 103.9 | 108.2 |
| `196fb40` | 5.1 | 7.3 | 644.2 | 4219.6 |
| `158473c` | 10.4 | 7.4 | 599.4 | 6131.7 |
| `04fe9e6` | 5.1 | 6.2 | 509.7 | 5721.3 |
| `ec9edf8` | 10.9 | 8.0 | 557.9 | 5710.6 |
| `747be66` | 9.9 | 3.9 | 643.8 | 7039.8 |
| `b0bda98` | 3.9 | 4.4 | 760.3 | 6851.6 |
| `6182678` | 3.8 | 3.5 | 629.8 | 7088.9 |
| `a08e3ee` | 3.5 | 4.0 | 585.6 | 5832.2 |
| `2e51e20` | 3.7 | 4.4 | 133.9 | 165.4 |
| `c6bce53` | 5.2 | 3.7 | 110.1 | 138.0 |
| `f0e1e8f` | 3.8 | 9.5 | 117.4 | 199.5 |
| `b935d76` | 5.6 | 7.3 | 122.5 | 134.9 |
| `2efd84a` | 3.9 | 5.4 | 107.5 | 142.5 |
| `f741e2b` | 7.0 | 6.9 | 112.0 | 171.3 |
| `6b3fb26` | 14.0 | 5.0 | 134.7 | 149.4 |
| `3bad323` | 4.2 | 3.7 | 113.3 | 118.9 |
| `a3e913f` | 3.7 | 3.8 | 122.5 | 151.8 |
| `68395f0` | 3.8 | 4.4 | 108.3 | 137.2 |
| `a74d740` | 3.6 | 4.1 | 156.4 | 137.3 |
| `895bfbf` | 3.6 | 3.5 | 123.6 | 120.9 |
| `f9b044f` | 5.3 | 3.5 | 116.9 | 120.9 |
| `8d2ae58` | 3.5 | 6.4 | 96.9 | 123.2 |
| `f210085` | 3.6 | 6.0 | 96.5 | 122.6 |
| `66e062b` | 3.9 | 4.2 | 113.1 | 135.7 |
| `d23a5fc` | 3.8 | 3.8 | 106.4 | 214.4 |
| `cb3923c` | 3.5 | 6.1 | 200.6 | 286.7 |
| `ed0d524` | 3.8 | 3.8 | 186.5 | 301.0 |

## Ranges, upstream reads and response sizes

| Commit | Case | Cold min–max ms | Warm min–max ms | Median cold / warm upstream calls | Median cold upstream bytes (wire) | Decoded response bytes |
|---|---|---:|---:|---:|---:|---:|
| `c70aaa2` | ranking-2026 | 1325.6–1932.8 | 1.4–22.3 | 1 / 0.0 | 88943 | 6950 |
| `c70aaa2` | ranking-all | 5743.4–7525.6 | 1.2–7.0 | 1 / 0.0 | 469419 | 6998 |
| `c70aaa2` | rider-2026 | 1656.9–1982.5 | 7.1–11.8 | 2 / 0.0 | 16830 | 5066 |
| `c70aaa2` | rider-all | 5256.4–7984.3 | 26.5–65.3 | 2 / 0.0 | 313287 | 39256 |
| `df1e64c` | ranking-2026 | 2396.4–2695.5 | 1.5–6.2 | 5 / 0.0 | 90112 | 6950 |
| `df1e64c` | ranking-all | 5892.0–9315.7 | 1.4–28.9 | 5 / 0.0 | 482469 | 6998 |
| `df1e64c` | rider-2026 | 1387.4–1739.6 | 8.2–14.0 | 2 / 0.0 | 16830 | 5066 |
| `df1e64c` | rider-all | 3693.6–8059.0 | 25.7–47.3 | 2 / 0.0 | 313273 | 39256 |
| `295fd16` | ranking-2026 | 1873.3–4124.3 | 1.3–6.3 | 5 / 0.0 | 90112 | 6949 |
| `295fd16` | ranking-all | 3493.3–5917.4 | 1.6–7.6 | 5 / 0.0 | 482469 | 6991 |
| `295fd16` | rider-2026 | 3176.8–4505.1 | 6.9–31.8 | 7 / 0.0 | 106942 | 5120 |
| `295fd16` | rider-all | 11760.5–12874.9 | 22.5–36.2 | 7 / 0.0 | 795844 | 39311 |
| `33ea28b` | ranking-2026 | 1681.5–2124.9 | 1.4–22.4 | 5 / 0.0 | 90112 | 6949 |
| `33ea28b` | ranking-all | 5132.2–5459.3 | 1.4–6.9 | 4 / 0.0 | 482454 | 6991 |
| `33ea28b` | rider-2026 | 2534.7–2936.4 | 6.3–12.8 | 7 / 0.0 | 106942 | 5120 |
| `33ea28b` | rider-all | 10198.1–14866.2 | 23.3–34.6 | 6 / 0.0 | 795712 | 39311 |
| `e689177` | ranking-2026 | 1524.1–1631.7 | 1.3–7.4 | 5 / 0.0 | 90029 | 6949 |
| `e689177` | ranking-all | 4569.9–7274.2 | 1.6–7.9 | 4 / 0.0 | 482516 | 6991 |
| `e689177` | rider-2026 | 3116.2–3700.9 | 6.5–10.0 | 7 / 0.0 | 106942 | 5120 |
| `e689177` | rider-all | 9009.4–9520.3 | 25.5–46.6 | 6 / 0.0 | 795820 | 39311 |
| `1f91c12` | ranking-2026 | 1631.4–1766.8 | 1.3–6.1 | 5 / 0.0 | 90089 | 6928 |
| `1f91c12` | ranking-all | 5393.3–6968.0 | 1.3–7.2 | 4 / 0.0 | 482467 | 6971 |
| `1f91c12` | rider-2026 | 2651.2–3233.1 | 6.5–33.1 | 7 / 0.0 | 106859 | 5120 |
| `1f91c12` | rider-all | 9821.8–12008.1 | 23.9–31.0 | 6 / 0.0 | 795779 | 39311 |
| `5ca1e6f` | ranking-2026 | 1853.9–3063.0 | 1.4–17.4 | 5 / 0.0 | 90112 | 7537 |
| `5ca1e6f` | ranking-all | 2939.2–5476.9 | 1.3–9.3 | 4 / 0.0 | 482454 | 7534 |
| `5ca1e6f` | rider-2026 | 2679.3–3480.4 | 95.4–190.0 | 9 / 2.0 | 107408 | 5120 |
| `5ca1e6f` | rider-all | 9348.5–22304.5 | 134.7–796.6 | 8 / 2.0 | 796326 | 39313 |
| `0d5054f` | ranking-2026 | 1276.9–1764.7 | 1.4–6.1 | 5 / 0.0 | 90029 | 7538 |
| `0d5054f` | ranking-all | 2596.6–2958.0 | 1.4–7.1 | 4 / 0.0 | 482491 | 7546 |
| `0d5054f` | rider-2026 | 1878.9–2017.2 | 98.4–112.6 | 9 / 2.0 | 107325 | 5123 |
| `0d5054f` | rider-all | 5214.5–6109.4 | 101.4–113.9 | 8 / 2.0 | 796290 | 39321 |
| `196fb40` | ranking-2026 | 1407.3–3138.8 | 1.4–25.8 | 5 / 0.0 | 90112 | 7538 |
| `196fb40` | ranking-all | 3282.5–6332.4 | 1.5–21.1 | 4 / 0.0 | 482447 | 7546 |
| `196fb40` | rider-2026 | 3556.3–4653.2 | 563.8–1080.6 | 14 / 7.0 | 127385 | 10924 |
| `196fb40` | rider-all | 9101.8–20878.3 | 3499.4–6480.6 | 12 / 6.0 | 1122757 | 156175 |
| `158473c` | ranking-2026 | 3011.5–3892.0 | 1.5–56.9 | 5 / 0.0 | 90029 | 7538 |
| `158473c` | ranking-all | 7383.2–8989.6 | 2.0–47.7 | 4 / 0.0 | 482511 | 7546 |
| `158473c` | rider-2026 | 5572.8–7942.3 | 517.4–872.5 | 14 / 7.0 | 127373 | 10936 |
| `158473c` | rider-all | 17808.3–23563.5 | 2705.2–6706.9 | 12 / 6.0 | 1122844 | 156187 |
| `04fe9e6` | ranking-2026 | 1976.7–4680.0 | 1.7–19.1 | 5 / 0.0 | 90112 | 8001 |
| `04fe9e6` | ranking-all | 3156.8–11997.5 | 1.6–35.4 | 4 / 0.0 | 482516 | 8009 |
| `04fe9e6` | rider-2026 | 3025.5–4516.3 | 485.3–890.4 | 14 / 7.0 | 127290 | 10936 |
| `04fe9e6` | rider-all | 9046.5–13502.8 | 3356.9–9765.4 | 12 / 6.0 | 1122826 | 156187 |
| `ec9edf8` | ranking-2026 | 2983.4–4634.9 | 1.9–29.6 | 5 / 0.0 | 90169 | 8001 |
| `ec9edf8` | ranking-all | 7130.9–10002.2 | 2.2–13.5 | 4 / 0.0 | 482467 | 8009 |
| `ec9edf8` | rider-2026 | 4397.0–5591.4 | 465.6–1021.0 | 14 / 7.0 | 127373 | 10936 |
| `ec9edf8` | rider-all | 12231.1–16872.3 | 4440.9–7277.7 | 12 / 6.0 | 1122708 | 156187 |
| `747be66` | ranking-2026 | 2460.9–3507.7 | 1.9–23.7 | 5 / 0.0 | 90029 | 8001 |
| `747be66` | ranking-all | 5043.2–10525.7 | 1.5–15.5 | 4 / 0.0 | 482467 | 8009 |
| `747be66` | rider-2026 | 4382.5–5019.4 | 507.8–1095.8 | 14 / 7.0 | 127373 | 10936 |
| `747be66` | rider-all | 11912.4–18346.0 | 6713.5–7713.2 | 12 / 6.0 | 1122781 | 156187 |
| `b0bda98` | ranking-2026 | 2070.7–2240.0 | 2.1–8.0 | 5 / 0.0 | 90089 | 8001 |
| `b0bda98` | ranking-all | 5011.0–6557.5 | 1.6–7.5 | 4 / 0.0 | 482457 | 8009 |
| `b0bda98` | rider-2026 | 3857.7–4379.7 | 567.7–1045.7 | 14 / 7.0 | 127373 | 11122 |
| `b0bda98` | rider-all | 11609.1–16320.6 | 5789.1–7514.9 | 12 / 6.0 | 1122828 | 157130 |
| `6182678` | ranking-2026 | 1838.5–2585.4 | 1.4–6.4 | 5 / 0.0 | 90089 | 8001 |
| `6182678` | ranking-all | 3711.1–8392.8 | 1.4–7.3 | 4 / 0.0 | 482516 | 8009 |
| `6182678` | rider-2026 | 3935.0–14283.7 | 488.5–2406.1 | 14 / 7.0 | 127373 | 11122 |
| `6182678` | rider-all | 14097.3–14705.7 | 3286.6–10576.4 | 12 / 6.0 | 1122709 | 157130 |
| `a08e3ee` | ranking-2026 | 1969.6–2355.0 | 1.6–9.6 | 5 / 0.0 | 90029 | 8001 |
| `a08e3ee` | ranking-all | 4564.1–5886.3 | 1.5–8.1 | 4 / 0.0 | 482585 | 8009 |
| `a08e3ee` | rider-2026 | 4087.3–4428.7 | 495.0–1155.1 | 14 / 7.0 | 127373 | 11122 |
| `a08e3ee` | rider-all | 13976.9–16127.2 | 2952.1–8858.0 | 12 / 6.0 | 1122846 | 157130 |
| `2e51e20` | ranking-2026 | 1623.4–3339.5 | 1.4–22.5 | 5 / 0.0 | 90029 | 8001 |
| `2e51e20` | ranking-all | 4165.5–5003.3 | 1.5–9.9 | 4 / 0.0 | 482524 | 8009 |
| `2e51e20` | rider-2026 | 2208.4–3152.7 | 101.2–191.7 | 10 / 3.0 | 107622 | 11122 |
| `2e51e20` | rider-all | 5770.0–7222.5 | 139.9–286.5 | 9 / 3.0 | 796494 | 157130 |
| `c6bce53` | ranking-2026 | 1577.5–1727.6 | 1.5–22.4 | 5 / 0.0 | 90112 | 8001 |
| `c6bce53` | ranking-all | 3449.4–7288.3 | 1.4–18.0 | 4 / 0.0 | 482498 | 8009 |
| `c6bce53` | rider-2026 | 1905.5–3492.1 | 97.0–268.9 | 10 / 3.0 | 107651 | 11122 |
| `c6bce53` | rider-all | 5473.2–6283.8 | 113.9–169.6 | 9 / 3.0 | 796496 | 157130 |
| `f0e1e8f` | ranking-2026 | 1456.0–1869.4 | 1.4–32.3 | 5 / 0.0 | 90112 | 8001 |
| `f0e1e8f` | ranking-all | 3708.8–6840.1 | 1.6–25.3 | 4 / 0.0 | 482467 | 8022 |
| `f0e1e8f` | rider-2026 | 1933.5–3483.0 | 102.9–163.2 | 10 / 3.0 | 107683 | 11122 |
| `f0e1e8f` | rider-all | 5266.9–9752.2 | 136.6–312.5 | 9 / 3.0 | 796460 | 157131 |
| `b935d76` | ranking-2026 | 1699.6–2541.9 | 1.6–11.6 | 5 / 0.0 | 90029 | 8001 |
| `b935d76` | ranking-all | 5031.6–9613.5 | 2.3–21.0 | 4 / 0.0 | 482511 | 8022 |
| `b935d76` | rider-2026 | 2141.3–3576.8 | 106.7–192.5 | 9 / 2.0 | 24504 | 11122 |
| `b935d76` | rider-all | 7220.2–12315.4 | 122.2–209.4 | 8 / 2.0 | 338585 | 157131 |
| `2efd84a` | ranking-2026 | 1971.7–2523.5 | 1.7–20.0 | 5 / 0.0 | 90112 | 8001 |
| `2efd84a` | ranking-all | 4363.3–7215.6 | 1.9–22.2 | 4 / 0.0 | 482511 | 8022 |
| `2efd84a` | rider-2026 | 2130.2–3796.2 | 98.9–138.2 | 10 / 2.0 | 24523 | 11122 |
| `2efd84a` | rider-all | 6839.4–13682.6 | 112.9–170.7 | 9 / 2.0 | 338645 | 157131 |
| `f741e2b` | ranking-2026 | 1712.0–2817.0 | 2.0–16.3 | 5 / 0.0 | 90029 | 8001 |
| `f741e2b` | ranking-all | 6222.2–7603.9 | 2.3–15.4 | 4 / 0.0 | 482467 | 8022 |
| `f741e2b` | rider-2026 | 2601.5–3270.9 | 90.0–173.5 | 10 / 2.0 | 24523 | 11122 |
| `f741e2b` | rider-all | 6158.1–7521.5 | 123.8–281.8 | 9 / 2.0 | 338601 | 157131 |
| `6b3fb26` | ranking-2026 | 2668.2–3155.8 | 1.6–28.9 | 5 / 0.0 | 90112 | 8001 |
| `6b3fb26` | ranking-all | 4404.4–7797.4 | 1.7–12.5 | 4 / 0.0 | 482447 | 8022 |
| `6b3fb26` | rider-2026 | 1987.8–2500.0 | 100.4–165.9 | 9 / 2.0 | 24504 | 11122 |
| `6b3fb26` | rider-all | 8884.1–16085.3 | 134.0–188.5 | 8 / 2.0 | 338584 | 157131 |
| `3bad323` | ranking-2026 | 1736.5–2187.3 | 1.5–6.5 | 5 / 0.0 | 90029 | 8001 |
| `3bad323` | ranking-all | 3823.6–6144.9 | 1.6–6.2 | 4 / 0.0 | 482467 | 8022 |
| `3bad323` | rider-2026 | 2368.1–2563.2 | 99.7–190.9 | 10 / 2.0 | 24523 | 11122 |
| `3bad323` | rider-all | 6730.0–9276.8 | 106.3–250.5 | 9 / 2.0 | 338614 | 157131 |
| `a3e913f` | ranking-2026 | 1525.8–2141.8 | 1.5–29.0 | 5 / 0.0 | 90089 | 8001 |
| `a3e913f` | ranking-all | 3842.4–4904.8 | 1.6–22.7 | 4 / 0.0 | 482523 | 8022 |
| `a3e913f` | rider-2026 | 1684.3–2132.0 | 105.8–178.9 | 9 / 2.0 | 22745 | 11187 |
| `a3e913f` | rider-all | 13512.9–16888.0 | 110.7–160.3 | 8 / 2.0 | 307144 | 158475 |
| `68395f0` | ranking-2026 | 1481.0–2090.1 | 1.8–24.1 | 5 / 0.0 | 90112 | 8001 |
| `68395f0` | ranking-all | 3385.9–3940.6 | 1.8–6.5 | 4 / 0.0 | 482401 | 8022 |
| `68395f0` | rider-2026 | 1589.1–1733.5 | 97.6–123.1 | 9 / 2.0 | 22745 | 11187 |
| `68395f0` | rider-all | 13139.9–14806.9 | 115.6–198.0 | 8 / 2.0 | 307114 | 158475 |
| `a74d740` | ranking-2026 | 1514.6–1733.4 | 1.5–7.2 | 5 / 0.0 | 90112 | 8001 |
| `a74d740` | ranking-all | 3298.0–7274.0 | 1.5–21.2 | 4 / 0.0 | 482534 | 8022 |
| `a74d740` | rider-2026 | 1514.7–2436.7 | 105.8–219.9 | 9 / 2.0 | 22745 | 11187 |
| `a74d740` | rider-all | 13374.6–13453.7 | 126.0–268.7 | 8 / 2.0 | 307046 | 158475 |
| `895bfbf` | ranking-2026 | 1552.1–2156.1 | 1.6–25.3 | 5 / 0.0 | 90112 | 8001 |
| `895bfbf` | ranking-all | 3701.4–5990.4 | 1.4–6.7 | 4 / 0.0 | 482467 | 8022 |
| `895bfbf` | rider-2026 | 1934.5–2642.2 | 113.5–147.8 | 9 / 2.0 | 22745 | 11187 |
| `895bfbf` | rider-all | 11512.7–13650.6 | 107.6–136.9 | 8 / 2.0 | 307152 | 158475 |
| `f9b044f` | ranking-2026 | 1573.9–1957.7 | 1.5–11.8 | 5 / 0.0 | 90029 | 8001 |
| `f9b044f` | ranking-all | 2875.3–3339.2 | 1.5–7.4 | 4 / 0.0 | 482467 | 8022 |
| `f9b044f` | rider-2026 | 1528.3–1597.6 | 91.5–143.6 | 9 / 2.0 | 22745 | 11027 |
| `f9b044f` | rider-all | 11003.9–16548.7 | 103.6–142.6 | 8 / 2.0 | 307142 | 155211 |
| `8d2ae58` | ranking-2026 | 1332.2–1389.4 | 1.6–6.6 | 5 / 0.0 | 90029 | 8000 |
| `8d2ae58` | ranking-all | 2791.4–2969.3 | 1.5–21.0 | 4 / 0.0 | 482540 | 8022 |
| `8d2ae58` | rider-2026 | 1417.4–1479.2 | 88.2–102.0 | 9 / 2.0 | 22745 | 11027 |
| `8d2ae58` | rider-all | 10786.6–11111.9 | 112.0–143.6 | 8 / 2.0 | 307083 | 155211 |
| `f210085` | ranking-2026 | 1413.4–1436.5 | 1.6–5.6 | 5 / 0.0 | 90029 | 8000 |
| `f210085` | ranking-all | 2779.0–3030.5 | 1.6–12.8 | 4 / 0.0 | 482469 | 8022 |
| `f210085` | rider-2026 | 1436.6–1515.3 | 89.1–113.7 | 9 / 2.0 | 22745 | 11027 |
| `f210085` | rider-all | 11088.1–11928.6 | 116.5–128.7 | 8 / 2.0 | 307152 | 155211 |
| `66e062b` | ranking-2026 | 1388.5–1472.8 | 1.5–16.5 | 5 / 0.0 | 90029 | 8000 |
| `66e062b` | ranking-all | 2943.9–3333.5 | 1.6–13.8 | 4 / 0.0 | 482511 | 8022 |
| `66e062b` | rider-2026 | 1517.7–1692.6 | 95.7–128.8 | 9 / 2.0 | 22735 | 10937 |
| `66e062b` | rider-all | 11270.5–11782.7 | 121.0–155.9 | 8 / 2.0 | 307132 | 153375 |
| `d23a5fc` | ranking-2026 | 1277.4–1442.5 | 1.5–6.2 | 5 / 0.0 | 90029 | 8000 |
| `d23a5fc` | ranking-all | 2766.8–2863.3 | 1.5–32.2 | 4 / 0.0 | 482511 | 8022 |
| `d23a5fc` | rider-2026 | 1417.3–1491.0 | 101.4–123.6 | 9 / 2.0 | 22735 | 11009 |
| `d23a5fc` | rider-all | 10972.2–11436.3 | 197.1–235.8 | 8 / 2.0 | 307146 | 153912 |
| `cb3923c` | ranking-2026 | 1337.8–1412.9 | 1.5–28.4 | 5 / 0.0 | 90029 | 8000 |
| `cb3923c` | ranking-all | 2741.3–2967.3 | 1.6–14.1 | 4 / 0.0 | 482511 | 8022 |
| `cb3923c` | rider-2026 | 873.0–1129.2 | 167.2–244.4 | 9 / 2.0 | 22735 | 11009 |
| `cb3923c` | rider-all | 10654.0–11313.6 | 267.8–303.4 | 8 / 2.0 | 307171 | 153912 |
| `ed0d524` | ranking-2026 | 1341.7–1410.0 | 1.6–7.4 | 5 / 0.0 | 90029 | 8000 |
| `ed0d524` | ranking-all | 2832.8–3288.3 | 1.5–15.2 | 4 / 0.0 | 482469 | 8022 |
| `ed0d524` | rider-2026 | 851.3–1204.7 | 168.5–227.7 | 9 / 2.0 | 22735 | 11009 |
| `ed0d524` | rider-all | 10608.3–11471.5 | 249.8–334.2 | 8 / 2.0 | 307067 | 153912 |

## Longest upstream response (cold process)

These are individual HTTP read durations, not isolated SQL execution or sums of overlapping reads.

| Commit | Case | Median total ms | Longest read path | Median duration of the longest read ms |
|---|---|---:|---|---:|
| `a74d740` | ranking-2026 | 1520.0 | `/rest/v1/rpc/get_ranking_data` | 410.3 |
| `a74d740` | ranking-all | 3903.6 | `/rest/v1/rpc/get_ranking_data` | 1766.0 |
| `a74d740` | rider-2026 | 2006.3 | `/rest/v1/rpc/get_rider_input_data` | 377.0 |
| `a74d740` | rider-all | 13387.7 | `/rest/v1/rpc/get_rider_input_data` | 11136.7 |
| `d23a5fc` | ranking-2026 | 1383.9 | `/rest/v1/rpc/get_ranking_data` | 312.3 |
| `d23a5fc` | ranking-all | 2819.0 | `/rest/v1/rpc/get_ranking_data` | 957.5 |
| `d23a5fc` | rider-2026 | 1457.9 | `/rest/v1/rpc/get_rider_input_data` | 240.3 |
| `d23a5fc` | rider-all | 11151.6 | `/rest/v1/rpc/get_rider_input_data` | 8996.3 |
| `cb3923c` | ranking-2026 | 1350.5 | `/rest/v1/rpc/get_ranking_data` | 318.8 |
| `cb3923c` | ranking-all | 2908.1 | `/rest/v1/rpc/get_ranking_data` | 958.0 |
| `cb3923c` | rider-2026 | 917.5 | `/rest/v1/rpc/get_rider_input_data` | 324.9 |
| `cb3923c` | rider-all | 11155.7 | `/rest/v1/rpc/get_rider_input_data` | 9632.6 |
| `ed0d524` | ranking-2026 | 1407.3 | `/rest/v1/rpc/get_ranking_data` | 330.5 |
| `ed0d524` | ranking-all | 2853.1 | `/rest/v1/rpc/get_ranking_data` | 966.1 |
| `ed0d524` | rider-2026 | 963.6 | `/rest/v1/rpc/get_rider_input_data` | 327.1 |
| `ed0d524` | rider-all | 10645.9 | `/rest/v1/rpc/get_rider_input_data` | 9158.9 |

## Errors and safety checks

No startup/build/HTTP failures or blocked database-write attempts in the recorded samples.

## Interpretation boundaries and verified code changes

- `5ca1e6f` adds current rider presentation reads (`GetCurrentPresentationAsync`). Warm profiles now still query `riders` and `rider_team_history` even when the expensive ranking snapshot is reused. The observed two warm upstream calls are therefore not evidence that snapshot caching failed.
- `d23a5fc` adds cumulative rating after each round; this is additional historical computation, not merely a replacement serializer or an equivalent smaller response.
- `2e51e20` targets rider/session reuse; `c6bce53` separates ranking input from detail/points data; `2efd84a`, `f741e2b` and `6b3fb26` change prepared/typed read paths. Whether those paths are actually usable depends on today's RPC/package versions. Do not attribute all observed time differences to C# alone.
- `a3e913f` moves to calculator-independent input packages; calculator changes no longer need a rebuilt package of calculated scores. This benchmark does not rebuild historical packages or restore the historical database functions.
- `68395f0` and `a74d740` optimize calculators; `66e062b` changes incident detection. Calculator revisions can change returned numbers, so response-size equality is not numerical parity.
- `cb3923c` shares rider reads and removes repeated ranking work for points position. `ed0d524` mostly formats/simplifies code: its timing difference must not automatically be called an improvement.
- A warm-profile trade-off is visible after `cb3923c`: `GetOverviewAsync` awaits the shared team-history task before calling statistics, which starts the rider-presentation read. Previously these presentation reads could overlap. Fewer duplicate reads need not mean shorter latency; the measured warm regression is reported rather than hidden. No application fix was made during this investigation.
- The tests-only commit `f2d47f8` was measured as a negative control and is excluded from the milestone tables. Runtime-identical controls can still differ due to live database/network variance; this is why small differences are not ranked as reliable improvements.

## Ranking with previous-round position comparison

Independent supplementary series, reusing the exact main-series published binaries: `comparison=previousRound`, three cold and six warm samples per case. This matches the additional ranking comparison workload used by the UI. Its measurements were taken later; do not subtract a main-series median from this series to infer the exact cost of comparison.

| Commit | Change | 2026 cold ms | All cold ms | 2026 warm ms | All warm ms | All cold / warm upstream calls |
|---|---|---:|---:|---:|---:|---:|
| `04fe9e6` | Add ranking position change comparison | 2140.2 | 5322.2 | 3.2 | 3.3 | 6 / 0.0 |
| `ec9edf8` | Compare filtered rankings with default context | 1917.8 | 5390.3 | 5.4 | 5.4 | 6 / 0.0 |
| `747be66` | Handle ranking comparison edge cases | 1982.8 | 5051.3 | 5.7 | 3.9 | 6 / 0.0 |
| `b0bda98` | Refactor API structure and consolidate chart statistics with regression coverage | 2048.0 | 5351.1 | 3.6 | 3.9 | 6 / 0.0 |
| `6182678` | Refactor database-backed display metadata and include prediction experiments | 2564.6 | 5706.6 | 3.7 | 10.5 | 6 / 0.0 |
| `a08e3ee` | Add round analytics and combined results; fix ranking comparisons and timing | 4114.6 | 8015.4 | 5.9 | 4.0 | 6 / 0.0 |
| `2e51e20` | Reuse rider snapshots and session packages; preserve ranking parity and tied cutoffs | 2188.4 | 5274.3 | 5.8 | 3.8 | 6 / 0.0 |
| `c6bce53` | Separate ranking read packages and lightweight points summaries | 2098.3 | 5218.0 | 3.4 | 4.4 | 6 / 0.0 |
| `f0e1e8f` | Promote conservative sector incident detection and audit ranking impact | 2182.4 | 5480.1 | 3.9 | 4.2 | 6 / 0.0 |
| `b935d76` | chore: preserve current read optimizations as parity baseline | 1996.1 | 5206.6 | 3.4 | 3.9 | 6 / 0.0 |
| `2efd84a` | Optimize prepared rider detail and shared ranking reads | 2533.6 | 5802.5 | 6.1 | 5.5 | 6 / 0.0 |
| `f741e2b` | Guard prepared reads against incomplete finish envelopes | 2248.1 | 5670.9 | 6.7 | 5.7 | 6 / 0.0 |
| `6b3fb26` | Optimize ranking database reads and compact package parsing | 2183.7 | 5571.7 | 5.5 | 4.4 | 6 / 0.0 |
| `3bad323` | Add calculation coherence, shared Fantasy jobs, contracts and architecture audit | 2288.7 | 5598.0 | 3.5 | 4.4 | 6 / 0.0 |
| `a3e913f` | Use calculator-independent input packages and fix read-path parity | 2300.3 | 5995.5 | 3.4 | 4.1 | 6 / 0.0 |
| `68395f0` | Refactor DTOs and optimize pace, consistency and result score calculators | 2093.8 | 5318.2 | 3.8 | 6.1 | 6 / 0.0 |
| `a74d740` | Optimize pace calculation and add ranking cache refresh | 2185.4 | 5423.1 | 5.5 | 3.9 | 6 / 0.0 |
| `895bfbf` | refactor: simplify API services and remove rider similarity | 2280.9 | 5644.7 | 3.5 | 12.1 | 6 / 0.0 |
| `f9b044f` | refactor: separate service responsibilities and standardize camelCase API | 2198.0 | 5381.3 | 5.8 | 3.9 | 6 / 0.0 |
| `8d2ae58` | fix: exclude DNS from final starts without changing qualification | 2204.2 | 5310.4 | 3.9 | 3.3 | 6 / 0.0 |
| `f210085` | Prepare Railway deployment and harden API request boundaries | 2097.7 | 5080.5 | 5.5 | 3.7 | 6 / 0.0 |
| `66e062b` | Improve dynamic incident detection and preserve offline research benchmarks | 2140.2 | 5694.7 | 3.5 | 3.9 | 6 / 0.0 |
| `d23a5fc` | Add cumulative rider rating history and read-path benchmark timings | 2052.6 | 5403.8 | 3.5 | 3.8 | 6 / 0.0 |
| `cb3923c` | Optimize shared read paths and bundle filters, Home and Compare inputs | 2059.4 | 5418.8 | 3.7 | 4.0 | 6 / 0.0 |
| `ed0d524` | Standardize C# formatting and simplify data projections | 2059.2 | 5271.2 | 3.6 | 3.8 | 6 / 0.0 |

## After 35 seconds idle — current API

Exploratory single-trial check per case, not a statistically robust latency estimate. Same process: first request, two immediate repeats, then 35 seconds idle and another request. Current ranking output cache, calculation snapshots and process input packages have 30-second lifetimes; these are separate layers, and expiry can resume upstream reads without a process restart. Actual call counts identify that work. Cache-coherence polling is disabled for every historical run.

| Case | Cold ms | Immediate warm median ms | After idle ms | Cold / warm / idle upstream calls |
|---|---:|---:|---:|---:|
| ranking-2026 | 1403.2 | 3.4 | 1739.8 | 5 / 0.0 / 5 |
| ranking-all | 2998.0 | 3.9 | 2208.5 | 4 / 0.0 / 4 |
| rider-2026 | 1047.7 | 176.7 | 707.7 | 9 / 2.0 / 9 |
| rider-all | 10833.4 | 312.2 | 10032.0 | 8 / 2.0 / 8 |

## Frontend findings

- `beea417` retains fresh filter dictionaries across quick returns: cached ranking/profile navigation went from four dictionary requests to zero in this experiment. First navigation still used five requests because the independent dictionaries were all initially needed.
- `7135641` bundles the filter dictionaries: first navigation uses two requests instead of five, for both pages (page data plus filter options). The requests were parallel previously, so this is not a proportional five-to-two latency reduction.
- `9ca766c` → `3d62345`: first rider SPA navigation median 910 → 333 ms in this setup, after eager route loading replaces lazy modules. Loading work can move into the initial application bundle; that initial website cost is excluded here. This does not demonstrate a threefold production end-to-end improvement.
- Latest tested source (`4593e58`): first ranking about 288 ms / cached 77 ms; first rider about 334 ms / cached 82 ms, with the same fixed 120 ms API delay. The later Home-only and background-speed commits are excluded from these target-page milestones. Local module evaluation, React/chart work and readiness polling are included; do not add these numbers mechanically to the separately measured API medians.

## Historical frontend navigation — isolated browser experiment

Three trials per page and mode, headless Chromium at 1280×900, reduced-motion preference enabled, current installed dependency versions for every archived frontend source. API responses are real current responses replayed locally with a fixed 120 ms delay. This is NOT a historical locked-dependency build, a real backend benchmark, or production Cloudflare/Railway latency. It measures first SPA navigation from About and a return with the same browser query cache; it does not measure a cold initial website URL load or the end of all animations. Browser work runs after the API series to avoid CPU contention.

Readiness requires loaded ranking rows or the real rider heading and statistics section. Samples with missing fixtures, fixture priming, build failure or no confirmed loaded data are excluded, never reported as fast. Request counts cover navigation through readiness plus 500 ms, including background refresh started in that window, not every possible future request. Cached data can be visible before that refresh finishes.

| Commit | Change | Ranking first / cached ms | Rider first / cached ms | Ranking first / cached API calls | Rider first / cached API calls |
|---|---|---:|---:|---:|---:|
| `ea28276` | Initial RaceTrace frontend | 236.1 / 41.7 | 864.1 / 61.3 | 5.0 / 4.0 | 5.0 / 4.0 |
| `00c518f` | Support stable rider overview API contract | 243.9 / 44.3 | 844.9 / 66.9 | 5.0 / 4.0 | 5.0 / 4.0 |
| `9fc1f45` | Fallback rider charts to legacy API endpoints | 244.6 / 36.9 | 868.6 / 62.5 | 5.0 / 4.0 | 7.0 / 4.0 |
| `fc26a48` | Revert "Fallback rider charts to legacy API endpoints" | 241.9 / 43.4 | 868.1 / 69.4 | 5.0 / 4.0 | 5.0 / 4.0 |
| `0482601` | Show rider position changes in ranking | 321.0 / 40.2 | 859.6 / 73.9 | 5.0 / 4.0 | 5.0 / 4.0 |
| `e282b5b` | Select ranking comparison baseline by filters | 269.5 / 48.6 | 853.9 / 71.2 | 5.0 / 4.0 | 5.0 / 4.0 |
| `7cdf3c9` | Keep ranking comparison tied to filter baseline | 250.9 / 43.4 | 860.6 / 72.5 | 5.0 / 4.0 | 5.0 / 4.0 |
| `4f4f9dc` | Refactor shared UI behavior and consume API chart statistics | 251.5 / 45.3 | 850.1 / 69.9 | 5.0 / 4.0 | 5.0 / 4.0 |
| `beea417` | Reduce redundant filter requests and retry transient API failures | 250.0 / 49.9 | 857.2 / 61.6 | 5.0 / 0.0 | 5.0 / 0.0 |
| `62b9522` | Use shared API metadata for domain labels and dynamic filters | 240.6 / 39.1 | 848.0 / 60.8 | 5.0 / 0.0 | 5.0 / 0.0 |
| `69bb841` | Validate generated API contracts and refresh stale query data | 251.0 / 36.3 | 851.5 / 65.6 | 5.0 / 0.0 | 5.0 / 0.0 |
| `0a249a1` | refactor: separate chart diagnostics and migrate API contracts to camelCase | 245.1 / 38.1 | 848.2 / 62.9 | 5.0 / 0.0 | 5.0 / 0.0 |
| `1e20aad` | Display cumulative rating after each round in rider details | 258.9 / 40.5 | 868.4 / 66.1 | 5.0 / 0.0 | 5.0 / 0.0 |
| `7135641` | Use bundled reads, direct round images and faster card animations | 249.6 / 47.9 | 858.0 / 68.1 | 2.0 / 0.0 | 2.0 / 0.0 |
| `9ca766c` | Show pages instantly without the staggered entrance | 380.8 / 67.6 | 910.2 / 95.1 | 2.0 / 0.0 | 2.0 / 0.0 |
| `3d62345` | Remove lazy loading from page routes | 290.7 / 67.1 | 333.3 / 94.1 | 2.0 / 0.0 | 2.0 / 0.0 |
| `630b25c` | Make filter controls respond instantly and refine filter styling | 272.0 / 79.2 | 333.1 / 93.5 | 2.0 / 0.0 | 2.0 / 0.0 |
| `4593e58` | Standardize frontend formatting and simplify Home components | 288.4 / 76.5 | 333.9 / 81.9 | 2.0 / 0.0 | 2.0 / 0.0 |

### Browser exclusions

- `ea28276`: build/runtime=none; 1 excluded samples. Reasons: fixture priming or missing fixture
- `9fc1f45`: build/runtime=none; 1 excluded samples. Reasons: fixture priming or missing fixture

## Coverage and response stability

Main API series: 36 revisions including one test-only noise control. Comparison supplement: 25 revisions. Expiry supplement: 1 revision. Recorded API requests: 1762; non-200/error samples: 0. Browser: 18 revisions, 216 attempted navigation samples, 214 usable timing samples.

Within each revision, identical case responses are checked by SHA-256 across cold/warm/expiry requests. No differences observed. This is an input/output stability check for the benchmark, not a requirement that changed historical algorithms produce the same scores across different commits.

## Reproduction

```powershell
python tools/history_http_benchmark.py --rounds 3 --warm 2 --output artifacts/history-2026-11-12
# Supplement: select the supported comparison revisions listed in the table
python tools/history_http_benchmark.py --commits ed0d524 --cases ranking-ui-2026 ranking-ui-all --rounds 3 --warm 2 --reuse-builds-from artifacts/history-2026-11-12 --output artifacts/history-comparison-2026-11-12
python tools/history_http_benchmark.py --commits ed0d524 --rounds 1 --warm 2 --expiry 35 --reuse-builds-from artifacts/history-2026-11-12 --output artifacts/history-expiry-2026-11-12
# Set PLAYWRIGHT_MODULE to an installed Playwright directory before browser runs
node tools/history_browser_benchmark.mjs
python tools/history_benchmark_report.py
```

Local Supabase read configuration is loaded from development settings/user secrets and never saved in results. Logs, archived sources, response fixtures and raw timing JSON remain in ignored artifacts, not Git.
