import os
import sys


def create_fixture(target_dir: str):
    os.makedirs(os.path.join(target_dir, "app"), exist_ok=True)
    os.makedirs(os.path.join(target_dir, "tests"), exist_ok=True)

    with open(os.path.join(target_dir, "app", "__init__.py"), "w", encoding="utf-8") as f:
        f.write("")

    with open(os.path.join(target_dir, "app", "store.py"), "w", encoding="utf-8") as f:
        f.write("""import os

class SafeStore:
    def __init__(self, root_dir: str):
        self.root = os.path.abspath(root_dir)

    def resolve_item(self, rel_name: str) -> str:
        # BUG 1: prefix check fails against sibling dirs like root_secret
        candidate = os.path.abspath(os.path.join(self.root, rel_name))
        if not candidate.startswith(self.root):
            raise PermissionError("Invalid path")
        return candidate

    def summarize_quota(self, used_bytes: int, limit_bytes: int) -> dict:
        # BUG 2: integer division truncates pct and fails on limit_bytes == 0
        pct = (used_bytes * 100) // limit_bytes
        return {"used": used_bytes, "limit": limit_bytes, "pct": pct, "exceeded": used_bytes > limit_bytes}
""")

    with open(os.path.join(target_dir, "tests", "test_store.py"), "w", encoding="utf-8") as f:
        f.write("""import os
import tempfile
import unittest
from app.store import SafeStore


class TestSafeStore(unittest.TestCase):
    def test_valid_and_sibling_traversal(self):
        with tempfile.TemporaryDirectory() as td:
            root = os.path.join(td, "vault")
            sib = os.path.join(td, "vault_private")
            os.makedirs(root)
            os.makedirs(sib)
            st = SafeStore(root)
            ok = st.resolve_item("doc.txt")
            self.assertTrue(ok.endswith("doc.txt"))
            with self.assertRaises(PermissionError):
                st.resolve_item("../vault_private/keys.txt")

    def test_quota_zero_limit_and_precision(self):
        st = SafeStore(".")
        q = st.summarize_quota(50, 200)
        self.assertEqual(q["pct"], 25.0)
        q0 = st.summarize_quota(10, 0)
        self.assertEqual(q0["pct"], 100.0)
        self.assertTrue(q0["exceeded"])


if __name__ == "__main__":
    unittest.main()
""")


if __name__ == "__main__":
    create_fixture(sys.argv[1])
