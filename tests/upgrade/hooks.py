"""A receiver of webhooks in this process, with the check of both signatures that README.md asks a receiver for."""

from __future__ import annotations

import base64
import hashlib
import hmac
import json
import subprocess
import tempfile
import threading
import time
from dataclasses import dataclass
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path


@dataclass
class Delivery:
    path: str
    headers: dict[str, str]
    body: bytes
    at: float


class Receiver:
    """Answers each path with the status that `answers` has for it, 200 by default."""

    def __init__(self) -> None:
        self.answers: dict[str, int] = {}
        self.deliveries: list[Delivery] = []
        self._server: ThreadingHTTPServer | None = None

    def start(self, address: str) -> str:
        """Listens only at the address of this computer in the network of the containers. Returns the URL."""
        receiver = self

        class Handler(BaseHTTPRequestHandler):
            def do_POST(self) -> None:
                body = self.rfile.read(int(self.headers.get("Content-Length", "0")))
                status = receiver.answers.get(self.path, 200)
                if status == 200:
                    receiver.deliveries.append(
                        Delivery(
                            self.path, {name.lower(): value for name, value in self.headers.items()}, body, time.time()
                        )
                    )
                self.send_response(status)
                self.send_header("Content-Length", "0")
                self.end_headers()

            def log_message(self, *_: object) -> None:
                pass

        self._server = ThreadingHTTPServer((address, 0), Handler)
        threading.Thread(target=self._server.serve_forever, daemon=True).start()
        return f"http://{address}:{self._server.server_address[1]}"

    def close(self) -> None:
        if self._server is not None:
            self._server.shutdown()
            self._server.server_close()


# In these releases, v2 signs the same bytes as v1. Each later one also signs the id of the webhook.
WITHOUT_THE_WEBHOOK_ID = ("1.0.0-a1", "1.0.0-a2", "1.0.0-a3")


def signature_problem(delivery: Delivery, release: str, webhook: str, secret: str, key_set: dict) -> str | None:
    """None when both signatures are correct. The public key comes from jwks.json, by the kid of the header. `webhook` is the
    id from the answer that created the webhook: an id from the delivery would prove nothing."""
    header = dict(
        part.strip().split("=", 1) for part in delivery.headers.get("kyberware-signature", "").split(",") if "=" in part
    )
    if {"t", "v1", "v2", "kid"} - set(header):
        return f"the header Kyberware-Signature has only {sorted(header)}"
    signed = header["t"].encode() + b"." + delivery.body
    expected = hmac.new(base64.b64decode(secret), signed, hashlib.sha256).digest()
    if not hmac.compare_digest(expected, base64.b64decode(header["v1"])):
        return "v1 does not fit the secret of the subscription"
    key = next((key for key in key_set["keys"] if key["kid"] == header["kid"]), None)
    if key is None:
        return f"jwks.json does not have the key {header['kid']}"
    recipient = b"" if release in WITHOUT_THE_WEBHOOK_ID else webhook.encode() + b"."
    signed = header["t"].encode() + b"." + recipient + delivery.body
    return (
        None
        if ed25519_is_valid(key["x"], signed, base64.b64decode(header["v2"]))
        else f"v2 does not fit the key {header['kid']}"
    )


def ed25519_is_valid(x: str, message: bytes, signature: bytes) -> bool:
    """Python has no Ed25519, and openssl is on each computer that can do the Helm steps of README.md."""
    raw = base64.urlsafe_b64decode(x + "=" * (-len(x) % 4))
    der = bytes.fromhex("302a300506032b6570032100") + raw
    with tempfile.TemporaryDirectory() as folder:
        paths = {name: Path(folder) / name for name in ("key.pem", "message", "signature")}
        paths["key.pem"].write_text(
            "-----BEGIN PUBLIC KEY-----\n" + base64.b64encode(der).decode() + "\n-----END PUBLIC KEY-----\n"
        )
        paths["message"].write_bytes(message)
        paths["signature"].write_bytes(signature)
        result = subprocess.run(
            [
                "openssl",
                "pkeyutl",
                "-verify",
                "-pubin",
                "-inkey",
                str(paths["key.pem"]),
                "-rawin",
                "-in",
                str(paths["message"]),
                "-sigfile",
                str(paths["signature"]),
            ],
            capture_output=True,
            text=True,
        )
    return result.returncode == 0


def data_of(delivery: Delivery) -> dict:
    return json.loads(delivery.body)["data"]
