"""Loopback-only transport regression/benchmark; no model, screen, or external traffic."""
import statistics
import sys
import threading
import time
import unittest
import urllib.request as http
from contextlib import contextmanager
from http.server import BaseHTTPRequestHandler, HTTPServer
from pathlib import Path
from unittest.mock import patch
from urllib.error import HTTPError

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "engine"))
import planner


@contextmanager
def fixture():
    paths = []

    class Endpoint(BaseHTTPRequestHandler):
        def do_POST(self):
            self.rfile.read(int(self.headers.get("Content-Length", 0)))
            paths.append(self.path)
            if self.path == "/v1/chat/completions":
                body = b'{"choices":[{"message":{"content":"{\\"op\\":\\"done\\",\\"text\\":\\"fixture\\"}"}}]}'
                self.send_response(200)
                self.send_header("Content-Type", "application/json")
                self.end_headers()
                self.wfile.write(body)
            else:
                self.send_response(int(self.path[1:]))
                self.send_header("Location", "/must-not-follow")
                self.end_headers()

        def log_message(self, *_):
            pass

    with HTTPServer(("127.0.0.1", 0), Endpoint) as server:
        thread = threading.Thread(target=server.serve_forever, daemon=True)
        thread.start()
        try:
            yield "http://127.0.0.1:" + str(server.server_port), paths
        finally:
            server.shutdown()
            thread.join()


class Transport(unittest.TestCase):
    def test_no_tls_proxy_or_redirect_for_loopback(self):
        with fixture() as (url, paths), patch.dict("os.environ", HTTP_PROXY="http://127.0.0.1:1", NO_PROXY=""):
            with patch.object(http.HTTPSHandler, "__init__", side_effect=AssertionError("unused TLS setup")):
                opener = planner._planner_opener(url)
                for status in (301, 302, 303, 307, 308, 429, 500):
                    with self.assertRaises(HTTPError) as got:
                        opener.open(http.Request(f"{url}/{status}", b"test"), timeout=2)
                    self.assertEqual(got.exception.code, status)
                    got.exception.close()
                self.assertEqual(paths, ["/" + str(n) for n in (301, 302, 303, 307, 308, 429, 500)])

    def test_all_validated_local_http_model_routes_skip_tls(self):
        with fixture() as (url, paths), patch.dict("os.environ", HTTP_PROXY="http://127.0.0.1:1", NO_PROXY=""):
            with patch.dict(planner.ENDPOINTS, Ollama=url + "/v1/chat/completions",
                            **{"LM Studio": url + "/v1/chat/completions"}):
                with patch.object(http.HTTPSHandler, "__init__", side_effect=AssertionError("unused TLS setup")):
                    for vendor in ("Ollama", "LM Studio", "vLLM", "OpenAI-compatible"):
                        with self.subTest(provider=vendor):
                            req = dict(provider=vendor, endpoint=url + "/v1", model="fixture", live=False,
                                       mode="Background", text="What is shown here?")
                            self.assertEqual(planner.next_step(req, "fixture", []), {"op": "done", "text": "fixture"})
            self.assertEqual(paths, ["/v1/chat/completions"] * 4)

    def test_only_exact_local_http_hosts_skip_https_handler(self):
        for url in ("http://localhost:8080/v1", "http://[::1]:8080/v1", "HTTP://127.0.0.1:8080/v1"):
            with self.subTest(url=url), patch.object(http.HTTPSHandler, "__init__",
                                                      side_effect=AssertionError("unused TLS setup")):
                planner._planner_opener(url)
        for url in ("https://localhost:8080/v1", "http://localhost.example.test/v1",
                    "http://127.0.0.1.example.test/v1"):
            with self.subTest(url=url):
                self.assertTrue(any(isinstance(h, http.HTTPSHandler) for h in planner._planner_opener(url).handlers))
                if url.startswith("http://"):
                    with self.assertRaises(ValueError):
                        planner.compatible_base(url)

    def test_cloud_transport_retains_https_and_disallows_redirect(self):
        opener = planner._planner_opener("https://api.openai.com/v1/responses")
        self.assertTrue(any(isinstance(h, http.HTTPSHandler) for h in opener.handlers))
        with fixture() as (url, paths), self.assertRaises(HTTPError) as got:
            opener.open(http.Request(url + "/302", b"test"), timeout=2)
        self.assertEqual(got.exception.code, 302)
        got.exception.close()
        self.assertEqual(paths, ["/302"])


def benchmark(vendor="Ollama"):
    # Baseline opens the generic HTTP+TLS transport that the planner previously
    # used for this vendor’s local HTTP endpoint.
    # Use the same production request/response handling on both sides.
    def previous(_):
        class NoRedirect(http.HTTPRedirectHandler):
            def redirect_request(self, *args):
                return None
        return http.build_opener(http.ProxyHandler({}), NoRedirect())

    from local_title_latency import frame
    image = frame("Weekly Report")
    request = dict(provider=vendor, model="fixture", live=False, mode="Background", text="Read the title.")
    methods = (previous, planner._planner_opener)
    times = [[], []]
    with fixture() as (url, paths), patch.dict(planner.ENDPOINTS, {
        "Ollama": url + "/v1/chat/completions", "LM Studio": url + "/v1/chat/completions"
    }):
        request["endpoint"] = url + "/v1"
        for iteration in range(110):
            for i in (iteration % 2, 1 - iteration % 2):
                with patch.object(planner, "_planner_opener", methods[i]):
                    start = time.perf_counter_ns()
                    result = planner.next_step(request, image, [])
                    elapsed = (time.perf_counter_ns() - start) / 1e6
                if result != {"op":"done","text":"fixture"}:
                    raise RuntimeError("unexpected reply")
                if iteration >= 10:
                    times[i].append(elapsed)
        if len(paths) != 220 or set(paths) != {"/v1/chat/completions"}:
            raise RuntimeError("unexpected request")
    for label, samples in zip(("baseline", "http-only"), times):
        print(f"{vendor} {label}: n={len(samples)}, median={statistics.median(samples):.3f} ms, "
              f"p95={statistics.quantiles(samples,n=20,method='inclusive')[18]:.3f} ms")


if __name__ == "__main__":
    if sys.argv[1:] == ["--benchmark"]:
        benchmark()
    elif sys.argv[1:] == ["--benchmark-other-local"]:
        for provider in ("LM Studio", "vLLM", "OpenAI-compatible"):
            benchmark(provider)
    else:
        unittest.main()
