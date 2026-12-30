"""本机集成测试。用法：python test_transfer.py <测试版 harness.exe>"""

import argparse
import http.client
import json
import os
import queue
import re
import socket
import subprocess
import tempfile
import threading
import time
import unittest
from concurrent.futures import ThreadPoolExecutor
from contextlib import contextmanager
from pathlib import Path
from urllib.parse import quote, unquote, urlsplit


def encoded(name):
    return quote(name, safe="~!*'()")  # 与浏览器 encodeURIComponent 一致


class Browser:
    def __init__(self, url, code):
        if not re.fullmatch(r"http://127\.0\.0\.1:\d+/s/[a-fA-F0-9]{32}/", url):
            raise ValueError("仅接受测试启动器返回的本机回环地址")
        if not re.fullmatch(r"[0-9]{6}", code):
            raise ValueError("测试启动器第二行应为六位数字配对码")
        parsed = urlsplit(url)
        self.port = parsed.port
        self.origin = "http://" + parsed.netloc
        self.base = parsed.path
        self.code = code

    def request(self, path, body=None, headers=None):
        # 直接连接本机，绝不跟随重定向或使用系统代理。
        conn = http.client.HTTPConnection("127.0.0.1", self.port, timeout=10)
        try:
            route = path if path.startswith("/") else self.base + path
            method = "GET" if body is None else "POST"
            conn.request(method, route, body=body, headers=headers or {})
            response = conn.getresponse()
            return response.status, response.headers, response.read()
        finally:
            conn.close()

    def upload(self, name, data, path="upload", **extra):
        headers = {"Content-Type": "application/octet-stream",
                   "X-File-Name": encoded(name), "Origin": self.origin, **extra}
        return self.request(path, data, headers)

    def pair(self, code):
        return self.request("/pair", b"", {"X-Pair-Code": code})


@contextmanager
def server(exe, incoming, shared):
    with subprocess.Popen([exe, incoming, shared], stdin=subprocess.PIPE,
                          stdout=subprocess.PIPE,
                          creationflags=subprocess.CREATE_NO_WINDOW) as proc:
        details = queue.Queue()
        reader = threading.Thread(
            target=lambda: details.put((proc.stdout.readline(), proc.stdout.readline())),
            daemon=True)
        reader.start()
        try:
            try:
                line, code = details.get(timeout=10)
            except queue.Empty:
                raise TimeoutError("测试启动器没有及时输出地址和配对码") from None
            yield Browser(line.decode("utf-8-sig").strip(), code.decode("ascii").strip())
        finally:
            if proc.poll() is None:
                try:
                    proc.stdin.write(b"stop\n")
                    proc.stdin.flush()
                except BrokenPipeError:
                    pass
                try:
                    proc.wait(timeout=5)
                except subprocess.TimeoutExpired:
                    proc.kill()
                    proc.wait()
                    raise TimeoutError("测试服务收到 stop 后未正常退出，已强制关闭")
            if proc.returncode:
                raise RuntimeError(f"测试服务退出码 {proc.returncode}")


class TransferTests(unittest.TestCase):
    harness: Path

    def setUp(self):
        self.root = Path(self.enterContext(tempfile.TemporaryDirectory()))
        self.incoming = self.root / "接收文件"
        self.incoming.mkdir()
        self.shared = self.root / "计划书 +50% # (终稿).bin"
        self.shared.write_bytes(os.urandom(1024 * 1024 + 57))
        self.private = self.root / "private.txt"
        self.private.write_bytes(b"keep private")

    def start(self):
        return self.enterContext(server(self.harness, self.incoming, self.shared))

    def listing(self, client):
        status, _, body = client.request("list")
        self.assertEqual(status, 200)
        listing = json.loads(body)
        self.assertTrue(listing["folder"])
        self.assertNotIn(self.root.name, json.dumps(listing, ensure_ascii=False))
        self.assertEqual(len(listing["files"]), 1)
        item = listing["files"][0]
        self.assertEqual(item["name"], self.shared.name)
        self.assertEqual(item["size"], self.shared.stat().st_size)
        return item["id"]

    def saved(self, result, expected):
        status, _, body = result
        self.assertEqual(status, 200, body[:200])
        info = json.loads(body)
        name = info["name"]
        self.assertEqual(info["size"], len(expected))
        self.assertEqual(Path(name).name, name)
        self.assertNotIn(":", name)
        path = self.incoming / name
        self.assertEqual(path.resolve().parent, self.incoming.resolve())
        self.assertEqual(path.read_bytes(), expected)
        return name

    def denied(self, result):
        status, _, body = result
        self.assertTrue(400 <= status < 500, f"意外状态码 {status}")
        self.assertNotIn(self.private.read_bytes(), body)

    def test_manual_pair(self):
        client = self.start()
        status, headers, body = client.request("/")
        self.assertEqual(status, 200)
        self.assertIn("text/html", headers.get("Content-Type", ""))
        page = body.decode()
        self.assertIn("<html", page.lower())
        self.assertNotIn(client.base, page)
        self.assertNotIn(self.shared.name, page)
        status, _, body = client.pair(client.code)
        self.assertEqual(status, 200)
        self.assertEqual(json.loads(body)["url"], client.base)
        self.listing(client)

    def test_pair_rate_limit(self):
        client = self.start()
        for attempt in range(1, 6):
            wrong = f"{(int(client.code) + attempt) % 1000000:06d}"
            status, _, body = client.pair(wrong)
            self.assertIn(status, (403, 429) if attempt == 5 else (403,))
            self.assertTrue(json.loads(body)["error"])
            self.assertNotIn(client.base, body.decode())
        status, _, body = client.pair(client.code)
        self.assertEqual(status, 429)
        info = json.loads(body)
        self.assertTrue(info["error"])
        self.assertTrue(0 < info["retryAfter"] <= 60)
        self.listing(client)  # 限制配对猜测期间，原扫码链接仍能直连

    def test_page_list_and_download(self):
        client = self.start()
        status, headers, page = client.request("")
        self.assertEqual(status, 200)
        self.assertIn("text/html", headers.get("Content-Type", ""))
        self.assertIn("<html", page.decode().lower())
        item_id = self.listing(client)
        status, headers, data = client.request("download/" + item_id)
        self.assertEqual(status, 200)
        disposition = headers.get("Content-Disposition", "")
        self.assertIn("attachment", disposition.lower())
        self.assertIn(self.shared.name, unquote(disposition))
        self.assertEqual(data, self.shared.read_bytes())

    def test_replaced_source_is_not_shared(self):
        client = self.start()
        item_id = self.listing(client)
        replacement = b"new file, not selected"
        self.shared.unlink()
        self.shared.write_bytes(replacement)
        status, _, body = client.request("download/" + item_id)
        self.assertGreaterEqual(status, 400)
        self.assertNotIn(replacement, body)

    def test_replaced_source_same_size_and_time(self):
        client = self.start()
        item_id = self.listing(client)
        original = self.shared.stat()
        other = self.root / "同大小的替换文件.bin"
        data = os.urandom(original.st_size)
        other.write_bytes(data)
        os.utime(other, ns=(original.st_atime_ns, original.st_mtime_ns))
        other.replace(self.shared)
        self.assertEqual(self.shared.stat().st_size, original.st_size)
        self.assertEqual(self.shared.stat().st_mtime_ns, original.st_mtime_ns)
        status, _, body = client.request("download/" + item_id)
        self.assertEqual(status, 409)
        self.assertNotIn(data, body)
        self.shared.unlink()  # 拒绝下载后也要释放句柄

    def test_upload_unicode_duplicate_and_empty(self):
        client = self.start()
        data = os.urandom(2 * 1024 * 1024 + 17)
        name = "照片 空格+50% # (样例).bin"
        self.assertEqual(self.saved(client.upload(name, data), data), name)
        second = self.saved(client.upload(name, b"new"), b"new")
        self.assertNotEqual(second.casefold(), name.casefold())
        self.assertEqual((self.incoming / name).read_bytes(), data)
        self.saved(client.upload("空文件.txt", b""), b"")
        self.listing(client)  # 接收的内容不会自动共享

    def test_concurrent_same_name(self):
        client = self.start()
        payloads = [os.urandom(262144 + n) for n in range(4)]
        with ThreadPoolExecutor(max_workers=4) as pool:
            results = list(pool.map(lambda data: client.upload("同时发送.dat", data),
                                    payloads))
        names = {self.saved(r, d).casefold() for r, d in zip(results, payloads)}
        self.assertEqual(len(names), len(payloads))
        self.assertEqual(len(list(self.incoming.iterdir())), len(payloads))

    def start_partial_upload(self, client):
        headers = (f"POST {client.base}upload HTTP/1.1\r\n"
                   f"Host: 127.0.0.1:{client.port}\r\nOrigin: {client.origin}\r\n"
                   "X-File-Name: partial.bin\r\nContent-Type: application/octet-stream\r\n"
                   "Content-Length: 1048576\r\nConnection: close\r\n\r\n")
        sock = socket.create_connection(("127.0.0.1", client.port), timeout=5)
        self.addCleanup(sock.close)
        sock.sendall(headers.encode("ascii") + os.urandom(131072))
        return sock

    def test_interrupted_upload(self):
        client = self.start()
        with self.start_partial_upload(client) as sock:
            sock.shutdown(socket.SHUT_WR)
            try:
                response = sock.recv(1024)
                self.assertNotIn(b" 200 ", response)
            except ConnectionResetError:
                pass
        self.listing(client)
        deadline = time.monotonic() + 3
        while any(self.incoming.iterdir()) and time.monotonic() < deadline:
            time.sleep(0.05)
        self.assertEqual(list(self.incoming.iterdir()), [])

    def test_stop_during_upload(self):
        with server(self.harness, self.incoming, self.shared) as client:
            self.start_partial_upload(client)  # 保持客户端连接，直接要求服务退出
            deadline = time.monotonic() + 2
            while not any(self.incoming.iterdir()) and time.monotonic() < deadline:
                time.sleep(0.02)
            self.assertEqual(len(list(self.incoming.glob("*.part"))), 1, "尚未开始接收")
        self.assertEqual(list(self.incoming.iterdir()), [])

    def test_access_limits(self):
        client = self.start()
        item_id = self.listing(client)
        wrong = client.base[:3] + ("1" if client.base[3] == "0" else "0") + client.base[4:]
        for prefix in ("/", wrong):
            self.denied(client.request(prefix + "list"))
            self.denied(client.request(prefix + "download/" + item_id))
            self.denied(client.upload("denied.txt", b"x", prefix + "upload"))
        for path in ("private.txt", "download/private.txt", "download/../private.txt",
                     "download/..%2Fprivate.txt", "download/" + encoded(str(self.private))):
            self.denied(client.request(path))
        self.denied(client.request("list", headers={"Host": "other.invalid"}))
        self.denied(client.upload("denied.txt", b"x", Origin="http://other.invalid"))
        self.assertEqual(list(self.incoming.iterdir()), [])

    def test_unsafe_names(self):
        client = self.start()
        originals = set(self.root.iterdir())
        for name in ("../private.txt", r"..\escape.txt", str(self.private),
                     "file.txt:ads", "evil\r\nheader.txt"):
            with self.subTest(filename=name):
                result = client.upload(name, b"new data")
                if result[0] == 200:
                    self.saved(result, b"new data")
                else:
                    self.denied(result)
                self.assertEqual(set(self.root.iterdir()), originals)
                self.assertEqual(self.private.read_bytes(), b"keep private")

    def test_restart_invalidates_link(self):
        with server(self.harness, self.incoming, self.shared) as old:
            self.listing(old)
        client = self.start()
        self.assertNotEqual(old.base, client.base)
        self.denied(client.request(old.base + "list"))
        self.listing(client)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("harness", type=Path)
    TransferTests.harness = parser.parse_args().harness.resolve(strict=True)
    unittest.main(argv=[__file__], verbosity=2)
