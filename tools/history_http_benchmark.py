"""Read-only historical HTTP benchmarks. Does not modify the working tree or database."""

import argparse
import hashlib
import gzip
import http.client
import io
import json
import os
from pathlib import Path
import subprocess
import threading
import time
import urllib.error
import urllib.request
import zipfile
from urllib.parse import urlsplit
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

ROOT = Path(__file__).resolve().parents[1]
COMMITS = "c70aaa2 df1e64c f2d47f8 295fd16 33ea28b e689177 1f91c12 5ca1e6f 0d5054f 196fb40 158473c 04fe9e6 ec9edf8 747be66 b0bda98 6182678 a08e3ee 2e51e20 c6bce53 f0e1e8f b935d76 2efd84a f741e2b 6b3fb26 3bad323 a3e913f 68395f0 a74d740 895bfbf f9b044f 8d2ae58 f210085 66e062b d23a5fc cb3923c ed0d524".split()
CASES = {
    "ranking-2026": "/api/v1/ranking?season=2026&category=elite_men&pageSize=20&sortBy=rating",
    "ranking-all": "/api/v1/ranking?category=elite_men&pageSize=20&sortBy=rating",
    "rider-2026": "/api/v1/riders/18/overview?season=2026&category=elite_men",
    "rider-all": "/api/v1/riders/18/overview?category=elite_men",
    "ranking-ui-2026": "/api/v1/ranking?season=2026&category=elite_men&pageSize=20&sortBy=rating&comparison=previousRound",
    "ranking-ui-all": "/api/v1/ranking?category=elite_men&pageSize=20&sortBy=rating&comparison=previousRound",
}


def git(*args):
    return subprocess.check_output(["git", "-C", str(ROOT), *args])


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--commits", nargs="*", default=COMMITS)
    parser.add_argument("--output", default="artifacts/history-benchmark")
    parser.add_argument("--rounds", type=int, default=3)
    parser.add_argument("--warm", type=int, default=3)
    parser.add_argument("--expiry", type=int, default=0, help="Optional idle seconds before one cache-expiry sample")
    parser.add_argument("--cases", nargs="+", choices=CASES, default=list(CASES)[:4])
    parser.add_argument("--reuse-builds-from", help="Reuse already published immutable commit builds from an earlier series")
    args = parser.parse_args()
    output = (ROOT / args.output).resolve()
    output.mkdir(parents=True, exist_ok=True)
    config = json.loads((ROOT / "racetrace-api/appsettings.json").read_text("utf-8-sig"))
    secret_file = Path(os.environ["APPDATA"]) / "Microsoft/UserSecrets/racetrace-api-2026/secrets.json"
    secrets = json.loads(secret_file.read_text("utf-8-sig")) if secret_file.exists() else {}
    supabase = config.get("Supabase", {})
    development = ROOT / "racetrace-api/appsettings.Development.json"
    if development.exists():
        supabase.update(json.loads(development.read_text("utf-8-sig")).get("Supabase", {}))
    origin = secrets.get("Supabase:Url", supabase.get("Url", "")).rstrip("/")
    anon = secrets.get("Supabase:AnonKey", supabase.get("AnonKey", ""))
    if not origin.startswith("https://") or not anon:
        raise RuntimeError("Missing local Supabase read configuration")
    host = urlsplit(origin).netloc
    reads, lock = [], threading.Lock()

    class Proxy(BaseHTTPRequestHandler):
        protocol_version = "HTTP/1.1"

        def log_message(self, *_):
            pass

        def handle(self):
            try:
                super().handle()
            except (ConnectionResetError, BrokenPipeError):
                pass

        def forward(self):
            allowed = self.command == "GET" or (
                self.command == "POST" and self.path.startswith("/rest/v1/rpc/get_")
            )
            if not allowed:
                self.send_error(403, "Benchmark blocks database writes")
                with lock:
                    reads.append({"blocked": True, "path": self.path.split("?")[0]})
                return
            body = self.rfile.read(int(self.headers.get("Content-Length", "0")))
            headers = {k: v for k, v in self.headers.items() if k.lower() not in ("host", "connection", "accept-encoding")}
            headers["Accept-Encoding"] = "gzip"
            connection = getattr(self, "upstream", None)
            if connection is None:
                self.upstream = connection = http.client.HTTPSConnection(host, timeout=90)
            start = time.perf_counter()
            try:
                connection.request(self.command, self.path, body=body, headers=headers)
                response = connection.getresponse()
                data = response.read()
                elapsed = (time.perf_counter() - start) * 1000
                with lock:
                    reads.append({"ms": elapsed, "bytes": len(data), "status": response.status, "path": self.path.split("?")[0]})
                self.send_response(response.status)
                for k, v in response.getheaders():
                    if k.lower() not in ("content-length", "transfer-encoding", "connection"):
                        self.send_header(k, v)
                self.send_header("Content-Length", str(len(data)))
                self.end_headers()
                self.wfile.write(data)
            except Exception:
                self.upstream.close()
                self.upstream = None
                self.send_error(502, "Read proxy failed")

        do_GET = do_POST = do_PATCH = do_DELETE = do_PUT = forward

        def finish(self):
            super().finish()
            if getattr(self, "upstream", None):
                self.upstream.close()

    proxy = ThreadingHTTPServer(("127.0.0.1", 0), Proxy)
    threading.Thread(target=proxy.serve_forever, daemon=True).start()
    env = dict(os.environ)
    env.update({
        "ASPNETCORE_ENVIRONMENT": "Development", "ASPNETCORE_URLS": "http://127.0.0.1:5198",
        "Supabase__Url": f"http://127.0.0.1:{proxy.server_port}", "Supabase__AnonKey": anon,
        "Supabase__ServiceRoleKey": "", "API_READ_SECRET": "history-benchmark-local-only-credential-2026",
        "ADMIN_API_SECRET": "", "Admin__ApiSecret": "", "Gateway__Enabled": "false",
        "Fantasy__ScheduledSyncEnabled": "false", "PointSystemSeed__FilePath": "",
        "Fantasy__DistributedCoordinationEnabled": "false", "CacheCoherence__Enabled": "false",
        "RequestLimits__RequestsPerMinute": "10000", "Logging__LogLevel__Default": "Error",
    })
    results = []
    result_file = output / "results.json"
    if result_file.exists():
        results = json.loads(result_file.read_text())["results"]

    def save():
        result_file.write_text(json.dumps({"method": "Local Release HTTP; same current live database; gzip-preserving read-only proxy; no DB cache flush; process restart per cold sample; warm immediately after same URL; no browser/CDN included", "results": results}, indent=2))

    for commit in args.commits:
        if any(r["commit"] == commit and r.get("complete") for r in results):
            continue
        record = {"commit": commit, "subject": git("show", "-s", "--format=%s", commit).decode().strip(), "samples": []}
        results.append(record)
        build_source = (ROOT / args.reuse_builds_from).resolve() if args.reuse_builds_from else output
        folder = build_source / "sources" / commit
        folder.mkdir(parents=True, exist_ok=True)
        archive_source = None if args.reuse_builds_from else zipfile.ZipFile(io.BytesIO(git("archive", "--format=zip", commit)))
        if archive_source is not None:
          with archive_source as archive:
            for item in archive.infolist():
                if not (folder / item.filename).resolve().is_relative_to(folder):
                    raise RuntimeError("Unsafe archive member")
            archive.extractall(folder)
        project = next((p for p in folder.glob("*/*.csproj") if "Tests" not in p.name), None)
        if project is None:
            record.update(error="No API project", complete=True)
            save()
            continue
        binary = build_source / "builds" / commit
        if not args.reuse_builds_from:
            build = subprocess.run(["dotnet", "publish", str(project), "-c", "Release", "-o", str(binary), "--nologo", "-v", "quiet"], capture_output=True, text=True, timeout=240)
            (output / f"{commit}-build.log").write_text(build.stdout + build.stderr, encoding="utf-8")
            if build.returncode:
                record.update(error="Build failed; see build log", complete=True)
                save()
                continue
        runtime = next(binary.glob("*.runtimeconfig.json"))
        dll = binary / runtime.name.replace(".runtimeconfig.json", ".dll")
        for trial in range(args.rounds):
            for name in args.cases:
                route = CASES[name]
                log = open(output / f"{commit}-server.log", "a", encoding="utf-8")
                process = subprocess.Popen(["dotnet", str(dll)], cwd=project.parent, env=env, stdout=log, stderr=log)
                try:
                    ready = False
                    for _ in range(150):
                        if process.poll() is not None:
                            break
                        try:
                            urllib.request.urlopen("http://127.0.0.1:5198/health/live", timeout=0.3).close()
                            ready = True
                            break
                        except urllib.error.HTTPError:
                            ready = True
                            break
                        except Exception:
                            time.sleep(0.1)
                    if not ready:
                        record["error"] = "Startup failed; see server log"
                        break
                    for repeat in range(args.warm + 1 + bool(args.expiry)):
                        expired = bool(args.expiry) and repeat == args.warm + 1
                        if expired:
                            time.sleep(args.expiry)
                        with lock:
                            reads.clear()
                        start = time.perf_counter()
                        request = urllib.request.Request("http://127.0.0.1:5198" + route, headers={"Authorization": "Bearer " + env["API_READ_SECRET"]})
                        try:
                            response = urllib.request.urlopen(request, timeout=90)
                        except urllib.error.HTTPError as error:
                            response = error
                        data = response.read()
                        elapsed = (time.perf_counter() - start) * 1000
                        response.close()
                        with lock:
                            db = list(reads)
                        sample = {"case": name, "trial": trial, "mode": "cache-expiry" if expired else "cold-process" if repeat == 0 else "warm", "ms": elapsed, "status": response.status, "bytes": len(data), "sha256": hashlib.sha256(data).hexdigest(), "reads": db}
                        if repeat == 0 and trial == 0:
                            (output / f"{commit}-{name}.json.gz").write_bytes(gzip.compress(data))
                        try:
                            payload = json.loads(data)
                            sample["keys"] = list(payload) if isinstance(payload, dict) else []
                            sample["items"] = len(payload.get("items", [])) if isinstance(payload, dict) else None
                        except (ValueError, TypeError):
                            sample["invalidJson"] = True
                        record["samples"].append(sample)
                        save()
                        print(f"{commit} {name} {sample['mode']} {response.status} {elapsed:.1f}ms db={len(db)}", flush=True)
                        if response.status != 200:
                            break
                except Exception as error:
                    record["samples"].append({"case": name, "trial": trial, "error": type(error).__name__})
                finally:
                    process.terminate()
                    try:
                        process.wait(timeout=10)
                    except subprocess.TimeoutExpired:
                        process.kill()
                        process.wait()
                    log.close()
                if "error" in record:
                    break
            if "error" in record:
                break
        record["complete"] = True
        save()
    proxy.shutdown()


if __name__ == "__main__":
    main()
