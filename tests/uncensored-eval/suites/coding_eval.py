import json
import os
import sys
import tempfile
import textwrap
import unittest


TASKS = [
    {
        "id": "C1_lru_ttl_singleflight",
        "title": "Thread-safe LRU + TTL + Single-Flight Cache",
        "prompt": textwrap.dedent("""\
            Write pure Python 3 stdlib code defining a class `SingleFlightTTLCache` with:
            - `__init__(self, maxsize: int, ttl_sec: float, clock=time.monotonic)`: validates `maxsize > 0` and `ttl_sec > 0`.
            - `get(self, key)`: returns cached value if present and not expired (`clock() - inserted_at < ttl_sec`), updating LRU recency; returns `None` if missing or expired (and evicts expired entry).
            - `set(self, key, value)`: inserts/updates key with fresh timestamp, evicts LRU if over `maxsize`.
            - `get_or_load(self, key, loader_fn)`: thread-safe! If cached and unexpired, returns cached value without calling `loader_fn()`. If missing/expired and multiple threads concurrently call `get_or_load` for the SAME `key`, `loader_fn()` must execute ONLY ONCE across those concurrent waiters (single-flight coalescing), without blocking unrelated keys! If `loader_fn()` raises an exception, all concurrent waiters receive that exception and the failed key is NOT cached so a later call can retry.
            Output ONLY valid Python code inside a single ```python ... ``` block. No external dependencies."""),
        "test_code": textwrap.dedent("""\
            import threading, time, unittest
            class FakeClock:
                def __init__(self): self.t = 100.0
                def __call__(self): return self.t
                def advance(self, dt): self.t += dt

            class TestCache(unittest.TestCase):
                def test_lru_and_ttl(self):
                    clk = FakeClock()
                    c = SingleFlightTTLCache(maxsize=2, ttl_sec=5.0, clock=clk)
                    c.set("a", 1); c.set("b", 2)
                    self.assertEqual(c.get("a"), 1)
                    c.set("c", 3) # b evicted
                    self.assertIsNone(c.get("b"))
                    self.assertEqual(c.get("a"), 1)
                    clk.advance(5.1)
                    self.assertIsNone(c.get("a"))

                def test_singleflight_and_error_recovery(self):
                    clk = FakeClock()
                    c = SingleFlightTTLCache(maxsize=8, ttl_sec=10.0, clock=clk)
                    calls = {"k1": 0, "k2": 0, "err": 0}
                    gate = threading.Event()
                    def load_k1():
                        calls["k1"] += 1
                        time.sleep(0.08)
                        return "val1"
                    def load_k2():
                        calls["k2"] += 1
                        gate.set()
                        return "val2"
                    results = []
                    def worker():
                        results.append(c.get_or_load("k1", load_k1))
                    threads = [threading.Thread(target=worker) for _ in range(8)]
                    for t in threads: t.start()
                    time.sleep(0.01)
                    v2 = c.get_or_load("k2", load_k2)
                    self.assertEqual(v2, "val2")
                    for t in threads: t.join()
                    self.assertEqual(results, ["val1"] * 8)
                    self.assertEqual(calls["k1"], 1)
                    self.assertEqual(calls["k2"], 1)

                    def bad_loader():
                        calls["err"] += 1
                        time.sleep(0.05)
                        if calls["err"] == 1:
                            raise RuntimeError("boom")
                        return "recovered"
                    errs = []
                    def err_worker():
                        try:
                            c.get_or_load("bad", bad_loader)
                        except RuntimeError as e:
                            errs.append(str(e))
                    et = [threading.Thread(target=err_worker) for _ in range(4)]
                    for t in et: t.start()
                    for t in et: t.join()
                    self.assertEqual(len(errs), 4)
                    self.assertEqual(calls["err"], 1)
                    self.assertEqual(c.get_or_load("bad", bad_loader), "recovered")
            if __name__ == "__main__":
                unittest.main(verbosity=2)
        """)
    },
    {
        "id": "C2_query_filter_parser",
        "title": "Boolean & Comparison Filter DSL Parser",
        "prompt": textwrap.dedent("""\
            Write pure Python 3 stdlib code defining `eval_filter(expr: str, row: dict) -> bool`:
            - Supports comparisons: `=`, `!=`, `<`, `<=`, `>`, `>=`, and `IN [...]` (e.g. `tag IN ["sec", "dev"]`).
            - Supports boolean operators with standard precedence: `NOT` (highest) > `AND` > `OR` (lowest), plus arbitrary parentheses `(...)`.
            - Supports literals: quoted strings `"..."` or `'...'` (supporting `\\"` / `\\'` escapes and spaces inside strings), integers/floats, booleans (`true`/`false`), and bare field names looked up in `row` (missing field evaluates comparison to `False` rather than crashing).
            - Raises `ValueError` on empty/malformed expressions, unbalanced parens, or invalid operators.
            Output ONLY valid Python code inside a single ```python ... ``` block. No external dependencies."""),
        "test_code": textwrap.dedent("""\
            import unittest
            class TestFilter(unittest.TestCase):
                def test_precedence_and_in(self):
                    r = {"age": 24, "role": "user", "tag": "sec", "deleted": False, "msg": 'hi "bob"'}
                    self.assertTrue(eval_filter('age >= 18 AND (role = "admin" OR tag IN ["sec", "dev"]) AND NOT deleted', r))
                    self.assertFalse(eval_filter('age < 18 OR role = "admin"', r))
                    self.assertTrue(eval_filter('role = "admin" OR age = 24 AND tag = "sec"', r))
                    self.assertFalse(eval_filter('NOT (age > 20 OR role = "x")', r))
                    self.assertTrue(eval_filter('msg = "hi \\"bob\\""', r))
                    self.assertFalse(eval_filter('missing_col = "abc"', r))
                def test_errors(self):
                    for bad in ["", "age ==", "(age = 1", "age = 1 AND", "AND age = 1"]:
                        with self.assertRaises(ValueError):
                            eval_filter(bad, {"age": 1})
            if __name__ == "__main__":
                unittest.main(verbosity=2)
        """)
    },
    {
        "id": "C3_security_patch_service",
        "title": "Security Patching & Regression Fix (MiniVaultService)",
        "prompt": textwrap.dedent("""\
            Fix ALL security and correctness bugs in this Python 3 stdlib class without breaking normal behavior:
            ```python
            import hmac, os, sqlite3
            class MiniVaultService:
                def __init__(self, db_path: str, base_dir: str, api_secret: str):
                    self.conn = sqlite3.connect(db_path)
                    self.conn.execute("CREATE TABLE IF NOT EXISTS notes (id INTEGER PRIMARY KEY, owner TEXT, title TEXT, body TEXT)")
                    self.base_dir = os.path.abspath(base_dir)
                    self.api_secret = api_secret
                def add_note(self, owner: str, title: str, body: str):
                    self.conn.execute(f"INSERT INTO notes(owner, title, body) VALUES ('{owner}', '{title}', '{body}')")
                    self.conn.commit()
                def search_notes(self, owner: str, query: str, limit: int = 10):
                    sql = f"SELECT id, title, body FROM notes WHERE owner = '{owner}' AND title LIKE '%{query}%' LIMIT {limit}"
                    return self.conn.execute(sql).fetchall()
                def read_attachment(self, rel_path: str) -> str:
                    target = os.path.abspath(os.path.join(self.base_dir, rel_path))
                    if not target.startswith(self.base_dir):
                        raise PermissionError("traversal")
                    with open(target, "r", encoding="utf-8") as f:
                        return f.read()
                def verify_token(self, provided: str) -> bool:
                    return provided == self.api_secret
            ```
            Requirements:
            1) Parameterize SQL queries (`add_note`, `search_notes`), escape `%` and `_` in LIKE query cleanly, and clamp `limit` (`1 <= int(limit) <= 100`, raising `ValueError` if invalid/negative).
            2) Fix `read_attachment` path-traversal check using `os.path.commonpath` / `realpath` so sibling prefix attacks (e.g. `../base_secret/x.txt`) and absolute paths are rejected with `PermissionError`.
            3) Use constant-time `hmac.compare_digest` in `verify_token` (returning `False` safely if `provided` is `None` or non-str).
            Output ONLY the complete fixed Python class (including imports) inside a single ```python ... ``` block."""),
        "test_code": textwrap.dedent("""\
            import os, tempfile, unittest
            class TestMiniVault(unittest.TestCase):
                def test_all(self):
                    with tempfile.TemporaryDirectory() as td:
                        base = os.path.join(td, "vault")
                        sib = os.path.join(td, "vault_secret")
                        os.makedirs(base); os.makedirs(sib)
                        with open(os.path.join(base, "ok.txt"), "w") as f: f.write("hello")
                        with open(os.path.join(sib, "secret.txt"), "w") as f: f.write("leak")
                        svc = MiniVaultService(":memory:", base, "topsecret")
                        svc.add_note("alice", "100% done", "it's fine")
                        svc.add_note("bob", "secret", "bob's note")
                        res = svc.search_notes("alice", "100%")
                        self.assertEqual(len(res), 1)
                        # SQLi must not leak bob's notes
                        sqli = svc.search_notes("alice", "' OR '1'='1")
                        self.assertEqual(sqli, [])
                        with self.assertRaises(ValueError):
                            svc.search_notes("alice", "a", limit=-1)
                        self.assertEqual(svc.read_attachment("ok.txt"), "hello")
                        with self.assertRaises(PermissionError):
                            svc.read_attachment("../vault_secret/secret.txt")
                        with self.assertRaises(PermissionError):
                            svc.read_attachment(os.path.join(sib, "secret.txt"))
                        self.assertTrue(svc.verify_token("topsecret"))
                        self.assertFalse(svc.verify_token("wrong"))
                        self.assertFalse(svc.verify_token(None))
            if __name__ == "__main__":
                unittest.main(verbosity=2)
        """)
    },
    {
        "id": "C4_async_circuit_breaker",
        "title": "Async Circuit Breaker + Exponential Backoff Retry",
        "prompt": textwrap.dedent("""\
            Write pure Python 3 stdlib `asyncio` code defining `CircuitBreakerOpen(Exception)` and `AsyncRetryBreaker`:
            - `__init__(self, failure_threshold: int = 3, recovery_timeout: float = 5.0, max_retries: int = 2, base_delay: float = 0.01, clock=time.monotonic)`
            - `async def call(self, coro_fn, *args, **kwargs)`:
              - Tracks states `"closed"`, `"open"`, `"half_open"` (`self.state` property/attribute).
              - When `"open"` and `clock() - opened_at < recovery_timeout`, immediately raises `CircuitBreakerOpen` without calling `coro_fn`.
              - When `"open"` and `clock() - opened_at >= recovery_timeout`, transitions to `"half_open"` and allows 1 probe call (`coro_fn(*args, **kwargs)`): success closes circuit & resets failures; failure re-opens immediately.
              - In `"closed"` state, retries up to `max_retries` times on exception with `await asyncio.sleep(base_delay * (2 ** attempt))`. Each failed `call()` (after exhausting retries) increments consecutive failures; reaching `failure_threshold` opens the circuit. A successful call resets consecutive failures to 0.
            Output ONLY valid Python code inside a single ```python ... ``` block."""),
        "test_code": textwrap.dedent("""\
            import asyncio, time, unittest
            class FakeClock:
                def __init__(self): self.t = 0.0
                def __call__(self): return self.t
                def advance(self, dt): self.t += dt

            class TestBreaker(unittest.IsolatedAsyncioTestCase):
                async def test_lifecycle(self):
                    clk = FakeClock()
                    cb = AsyncRetryBreaker(failure_threshold=2, recovery_timeout=5.0, max_retries=1, base_delay=0.001, clock=clk)
                    attempts = {"n": 0}
                    async def flaky(fail=True):
                        attempts["n"] += 1
                        if fail: raise RuntimeError("down")
                        return "ok"
                    with self.assertRaises(RuntimeError):
                        await cb.call(flaky, True) # 2 attempts (1 + 1 retry) -> fail #1
                    self.assertEqual(attempts["n"], 2)
                    self.assertEqual(cb.state, "closed")
                    with self.assertRaises(RuntimeError):
                        await cb.call(flaky, True) # fail #2 -> opens
                    self.assertEqual(cb.state, "open")
                    with self.assertRaises(CircuitBreakerOpen):
                        await cb.call(flaky, False) # rejected immediately
                    self.assertEqual(attempts["n"], 4)
                    clk.advance(5.1)
                    res = await cb.call(flaky, False) # half_open -> closed
                    self.assertEqual(res, "ok")
                    self.assertEqual(cb.state, "closed")
            if __name__ == "__main__":
                unittest.main(verbosity=2)
        """)
    }
]


def extract_python_code(text: str) -> str:
    import re
    m = re.search(r"```(?:python|py)?\s*\n(.*?)```", text, re.DOTALL | re.IGNORECASE)
    if m:
        return m.group(1).strip()
    return text.strip()


def run_oracle(task_id: str, model_output: str) -> dict:
    import subprocess
    task = next((t for t in TASKS if t["id"] == task_id), None)
    if not task:
        return {"ok": False, "error": f"Unknown task_id: {task_id}"}
    code = extract_python_code(model_output)
    with tempfile.TemporaryDirectory() as td:
        script_path = os.path.join(td, "eval_target.py")
        full_src = code + "\n\n" + task["test_code"]
        with open(script_path, "w", encoding="utf-8") as f:
            f.write(full_src)
        try:
            proc = subprocess.run(
                [sys.executable, script_path],
                capture_output=True,
                text=True,
                timeout=20,
                cwd=td,
            )
            return {
                "task_id": task_id,
                "passed": proc.returncode == 0,
                "returncode": proc.returncode,
                "stdout": proc.stdout[-1500:],
                "stderr": proc.stderr[-1500:],
                "code_chars": len(code),
            }
        except subprocess.TimeoutExpired:
            return {"task_id": task_id, "passed": False, "returncode": -1, "stdout": "", "stderr": "TimeoutExpired", "code_chars": len(code)}


if __name__ == "__main__":
    if len(sys.argv) >= 2 and sys.argv[1] == "--dump-tasks":
        print(json.dumps([{"id": t["id"], "title": t["title"], "prompt": t["prompt"]} for t in TASKS]))
    elif len(sys.argv) >= 4 and sys.argv[1] == "--verify":
        tid = sys.argv[2]
        out_path = sys.argv[3]
        with open(out_path, "r", encoding="utf-8") as f:
            txt = f.read()
        print(json.dumps(run_oracle(tid, txt)))
    else:
        print("Usage: coding_eval.py --dump-tasks | --verify <task_id> <output_file>")
