// Browser-only source comparison: fixed current dependencies and 120 ms fixture latency.
import { execFileSync } from "node:child_process";
import { createServer } from "node:http";
import { createRequire } from "node:module";
import { mkdir, readFile, symlink, writeFile } from "node:fs/promises";
import { resolve, extname } from "node:path";
import { performance } from "node:perf_hooks";
import { pathToFileURL } from "node:url";

const root = resolve(import.meta.dirname, "..");
const web = resolve(root, "../racetrace-web-app");
const output = resolve(root, "artifacts/history-browser-2026-11-12");
const runtime = process.env.PLAYWRIGHT_MODULE;
if (!runtime)
  throw new Error(
    "Set PLAYWRIGHT_MODULE to the installed Playwright directory",
  );
const require = createRequire(import.meta.url);
const { chromium } = require(runtime);
const { build } = await import(
  pathToFileURL(resolve(web, "node_modules/vite/dist/node/index.js"))
);
const { default: react } = await import(
  pathToFileURL(resolve(web, "node_modules/@vitejs/plugin-react/dist/index.js"))
);
const commits = [
  "ea28276",
  "00c518f",
  "9fc1f45",
  "fc26a48",
  "0482601",
  "e282b5b",
  "7cdf3c9",
  "4f4f9dc",
  "beea417",
  "62b9522",
  "69bb841",
  "0a249a1",
  "1e20aad",
  "7135641",
  "9ca766c",
  "3d62345",
  "630b25c",
  "4593e58",
];
await mkdir(output, { recursive: true });
// Do not run CPU/browser work concurrently with server latency measurements.
while (true) {
  try {
    const status = JSON.parse(
      await readFile(
        resolve(root, "artifacts/history-2026-11-12/results.json"),
        "utf8",
      ),
    );
    const comparisons = JSON.parse(
      await readFile(
        resolve(root, "artifacts/history-comparison-2026-11-12/results.json"),
        "utf8",
      ),
    );
    const expiry = JSON.parse(
      await readFile(
        resolve(root, "artifacts/history-expiry-2026-11-12/results.json"),
        "utf8",
      ),
    );
    if (
      status.results.filter((r) => r.complete).length >= 36 &&
      comparisons.results.filter((r) => r.complete).length >= 25 &&
      expiry.results.some((r) => r.complete)
    )
      break;
  } catch (error) {
    if (!(error instanceof SyntaxError) && error.code !== "ENOENT") throw error;
  }
  await new Promise((r) => setTimeout(r, 10000));
}
const fixtures = new Map();
const browser = await chromium.launch({ headless: true });
const capture = await browser.newPage();
capture.on("response", async (response) => {
  const url = new URL(response.url());
  if (url.pathname.startsWith("/api/") && response.ok()) {
    try {
      fixtures.set(url.pathname, await response.body());
    } catch {}
  }
});
for (const path of [
  "/ranking?season=2026&category=elite_men",
  "/riders/18?season=2026&category=elite_men",
]) {
  await capture.goto("https://racetracemtb.com" + path, {
    waitUntil: "domcontentloaded",
  });
  await capture.waitForTimeout(8000);
}
await capture.close();
for (const path of [
  "/api/v1/seasons",
  "/api/v1/tracks",
  "/api/v1/conditions",
  "/api/v1/competition-classes",
  "/api/v1/competition-levels",
  "/api/v1/categories",
  "/api/v1/riders/18/metrics",
  "/api/v1/riders/18/pressure-performance",
  "/api/v1/riders/18/team-history",
]) {
  if (fixtures.has(path)) continue;
  try {
    const response = await browser.newContext();
    try {
      const data = await response.request.get(
        "https://racetracemtb.com" + path + "?season=2026&category=elite_men",
      );
      if (data.ok()) fixtures.set(path, await data.body());
    } finally {
      await response.close();
    }
  } catch {}
}
const results = [];
for (const commit of commits) {
  const folder = resolve(output, "sources", commit);
  await mkdir(folder, { recursive: true });
  const zip = execFileSync(
    "git",
    ["-C", web, "archive", "--format=zip", commit],
    { maxBuffer: 100 * 1024 * 1024 },
  );
  // zip extraction is delegated to the platform stdlib; no historical code is patched.
  execFileSync(
    "python",
    [
      "-c",
      "import io,sys,zipfile;zipfile.ZipFile(io.BytesIO(sys.stdin.buffer.read())).extractall(sys.argv[1])",
      folder,
    ],
    { input: zip },
  );
  try {
    await symlink(
      resolve(web, "node_modules"),
      resolve(folder, "node_modules"),
      "junction",
    );
  } catch (e) {
    if (e.code !== "EEXIST") throw e;
  }
  const dist = resolve(output, "builds", commit);
  const record = {
    commit,
    subject: execFileSync(
      "git",
      ["-C", web, "show", "-s", "--format=%s", commit],
      { encoding: "utf8" },
    ).trim(),
    samples: [],
  };
  results.push(record);
  try {
    await build({
      root: folder,
      configFile: false,
      plugins: [react()],
      logLevel: "error",
      build: { outDir: dist, emptyOutDir: true },
    });
    const server = createServer(async (request, response) => {
      const path = decodeURIComponent(
        new URL(request.url, "http://localhost").pathname,
      );
      let file = resolve(dist, "." + path);
      if (!file.startsWith(dist)) {
        response.writeHead(403).end();
        return;
      }
      try {
        if (!extname(path)) file = resolve(dist, "index.html");
        const data = await readFile(file);
        response.setHeader(
          "Content-Type",
          {
            ".html": "text/html",
            ".js": "application/javascript",
            ".css": "text/css",
            ".json": "application/json",
          }[extname(file)] ?? "application/octet-stream",
        );
        response.end(data);
      } catch {
        response.writeHead(404).end();
      }
    });
    await new Promise((r) => server.listen(0, "127.0.0.1", r));
    try {
      for (const kind of ["ranking", "rider"]) {
        for (let trial = 0; trial < 3; trial++) {
          const context = await browser.newContext({
            viewport: { width: 1280, height: 900 },
            reducedMotion: "reduce",
          });
          const page = await context.newPage();
          const missing = [];
          const errors = [];
          page.on("pageerror", (error) =>
            errors.push(error.message.slice(0, 500)),
          );
          let unavailable = false;
          let calls = [];
          let priming = false;
          await page.route("**/api/**", async (route) => {
            const url = new URL(route.request().url());
            calls.push(url.pathname);
            if (!fixtures.has(url.pathname)) {
              priming = true;
              try {
                const response = await context.request.get(
                  "https://racetracemtb.com" + url.pathname + url.search,
                );
                if (response.ok())
                  fixtures.set(url.pathname, await response.body());
              } catch {}
            }
            if (!fixtures.has(url.pathname)) missing.push(url.pathname);
            await new Promise((r) => setTimeout(r, 120));
            await route.fulfill({
              status: fixtures.has(url.pathname) ? 200 : 501,
              contentType: "application/json",
              body: fixtures.get(url.pathname) ?? "{}",
            });
          });
          const base = "http://127.0.0.1:" + server.address().port;
          await page.goto(base + "/about", { waitUntil: "networkidle" });
          const target =
            kind === "ranking"
              ? "/ranking?season=2026&category=elite_men"
              : "/riders/18?season=2026&category=elite_men";
          for (const mode of ["first-navigation", "cached-navigation"]) {
            calls = [];
            priming = false;
            const started = performance.now();
            await page.evaluate((path) => {
              history.pushState(null, "", path);
              dispatchEvent(new PopStateEvent("popstate"));
            }, target);
            try {
              const ready =
                kind === "ranking"
                  ? page.locator("tbody tr[data-rider-id]").first()
                  : page.locator('section[aria-label="Rider statistics"]');
              await ready.waitFor({ state: "visible", timeout: 15000 });
              if (kind === "rider")
                await page
                  .getByRole("heading", { name: /Loic\s+Bruni/i })
                  .first()
                  .waitFor({ state: "visible", timeout: 15000 });
              await page.evaluate(
                () => new Promise((r) => requestAnimationFrame(r)),
              );
              const visibleMs = performance.now() - started;
              await page.waitForTimeout(500);
              record.samples.push({
                kind,
                trial,
                mode,
                visibleMs,
                apiCalls: [...calls],
                missing: [...missing],
                fixturePriming: priming,
              });
            } catch {
              record.samples.push({
                kind,
                trial,
                mode,
                error: "No confirmed loaded data within 15 seconds",
                pageErrors: [...errors],
                visibleText: (await page.locator("body").innerText()).slice(
                  0,
                  700,
                ),
                apiCalls: [...calls],
                missing: [...missing],
              });
              unavailable = true;
              break;
            }
            await page.evaluate(() => {
              history.pushState(null, "", "/about");
              dispatchEvent(new PopStateEvent("popstate"));
            });
            await page.waitForTimeout(100);
          }
          await context.close();
          if (unavailable) break;
        }
      }
    } finally {
      await new Promise((r) => server.close(r));
    }
  } catch (e) {
    record.error = String(e.message).slice(0, 400);
  }
  await writeFile(
    resolve(output, "results.json"),
    JSON.stringify(
      {
        method:
          "Frontend-only; same installed dependencies; archived application code; real response fixtures replayed at fixed 120ms; three trials; local static files; no backend time included; first and cached SPA navigation from About; schema incompatibilities excluded",
        results,
      },
      null,
      2,
    ),
  );
  console.log(
    commit,
    record.error ??
      record.samples
        .map((s) => (s.error ? "unavailable" : Math.round(s.visibleMs)))
        .join(","),
  );
}
await browser.close();
