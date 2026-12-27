#!/usr/bin/env python3
"""Unit tests for .github/scripts/verify-domains.py, against a small control plane of their own."""

from __future__ import annotations

import contextlib
import importlib.util
import io
import json
import os
import sys
import threading
import unittest
from http.server import BaseHTTPRequestHandler, HTTPServer
from pathlib import Path
from typing import Any
from unittest import mock
from urllib.parse import parse_qs, urlsplit

SCRIPT_PATH = Path(__file__).resolve().parent / "verify-domains.py"
SPEC = importlib.util.spec_from_file_location("verify_domains", SCRIPT_PATH)
assert SPEC is not None and SPEC.loader is not None
verify_domains = importlib.util.module_from_spec(SPEC)
sys.modules["verify_domains"] = verify_domains
SPEC.loader.exec_module(verify_domains)

LAST_PAGE = {"items": [{"id": "3", "host": "c.example"}]}


class ControlPlane(HTTPServer):
    """Has two pages of domains and answers each verification with `ok`, except for the hosts in `failing`."""

    def __init__(self, second_page: Any, failing: tuple[str, ...] = ()) -> None:
        super().__init__(("127.0.0.1", 0), Handler)
        self.pages = {
            "": {"items": [{"id": "1", "host": "a.example"}, {"id": "2", "host": "b.example"}], "next_cursor": "a+b/c="},
            "a+b/c=": second_page,
        }
        self.failing = failing
        self.requests: list[str] = []


class Handler(BaseHTTPRequestHandler):
    server: ControlPlane

    def do_GET(self) -> None:
        query = parse_qs(urlsplit(self.path).query)
        self.server.requests.append(f"GET limit={query['limit'][0]}")
        self.answer(self.server.pages[query.get("cursor", [""])[0]])

    def do_POST(self) -> None:
        self.rfile.read(int(self.headers["Content-Length"]))
        domain = self.path.removeprefix("/api/v1/domains/").removesuffix("/verify")
        self.server.requests.append(f"POST {domain}")
        self.answer({"ok": domain not in self.server.failing, "checks": []})

    def answer(self, payload: Any) -> None:
        body = json.dumps(payload).encode()
        self.send_response(200)
        self.send_header("Content-Length", str(len(body)))
        self.end_headers()
        self.wfile.write(body)

    def log_message(self, *arguments: Any) -> None:
        pass


def run(control: ControlPlane) -> tuple[int, str]:
    """Runs the script as nightly.yml does, and returns its exit code and what it writes."""
    thread = threading.Thread(target=control.serve_forever)
    thread.start()
    output = io.StringIO()
    address = {"KYBERWARE_CONTROL_URL": f"http://127.0.0.1:{control.server_port}", "KYBERWARE_API_KEY": "key", "GITHUB_STEP_SUMMARY": ""}
    try:
        with mock.patch.dict(os.environ, address), contextlib.redirect_stdout(output):
            return verify_domains.main(), output.getvalue()
    finally:
        control.shutdown()
        control.server_close()
        thread.join()


class PagesTests(unittest.TestCase):
    def test_the_domains_of_all_pages_are_verified(self) -> None:
        control = ControlPlane(LAST_PAGE)

        code, output = run(control)

        self.assertEqual(0, code, output)
        self.assertEqual(["GET limit=200", "GET limit=200", "POST 1", "POST 2", "POST 3"], control.requests)
        self.assertIn("3 domain(s) checked", output)

    def test_a_failure_on_the_last_page_is_a_failure(self) -> None:
        code, output = run(ControlPlane(LAST_PAGE, failing=("3",)))

        self.assertEqual(1, code, output)
        self.assertIn("1 domain(s) failed", output)

    def test_a_page_with_another_form_stops_the_check(self) -> None:
        for page in ([], {"domains": []}, None):
            with self.subTest(page=page):
                control = ControlPlane(page)

                code, output = run(control)

                # The first page alone must not look like the full check.
                self.assertEqual(2, code, output)
                self.assertEqual(["GET limit=200", "GET limit=200"], control.requests)


if __name__ == "__main__":
    unittest.main()
