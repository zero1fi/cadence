"""Pure-logic tests (no X server, no GTK): python3 -m unittest discover linux/tests -p 'test_*.py'"""
from __future__ import annotations

import json
import os
import random
import sys
import tempfile
import time
import unittest

sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), ".."))

from cadence import i18n, settings as st  # noqa: E402
from cadence.engine import ClickConfig, next_interval_ms  # noqa: E402
from cadence.stats import ClickStats  # noqa: E402


class SettingsTests(unittest.TestCase):
    def test_presets(self):
        names = [p.name for p in st.default_profiles()]
        self.assertEqual(names, ["Legit", "Mid Legit", "Ultra Hard"])
        ultra = st.default_profiles()[2]
        self.assertEqual((ultra.cps, ultra.randomize, ultra.press_ms), (100.0, False, 0.0))
        legit = st.default_profiles()[0]
        self.assertEqual((legit.cps, legit.jitter, legit.press_ms), (11.0, 25.0, 18.0))

    def test_roundtrip_and_tolerance(self):
        with tempfile.TemporaryDirectory() as d:
            store = st.SettingsStore(d)
            s = store.load()
            self.assertEqual(len(s.profiles), 3)
            s.profiles[1].cps = 42
            s.active_profile = s.profiles[1].id
            s.hud.theme = "neon"
            store.save(s)
            s2 = store.load()
            self.assertEqual(s2.profile().cps, 42.0)
            self.assertEqual(s2.hud.theme, "neon")
            # wrong types and unknown keys are ignored, not fatal
            with open(store.path, "w") as f:
                json.dump({"general": {"safe_limit_cps": "x", "bogus": 1, "language": "fr"},
                           "profiles": [{"name": "A", "cps": 5}, 3], "active_profile": 9}, f)
            s3 = store.load()
            self.assertEqual(s3.general.safe_limit_cps, 120.0)
            self.assertEqual(s3.general.language, "fr")
            self.assertEqual([p.name for p in s3.profiles], ["A"])
            self.assertEqual(s3.profile().name, "A")
            with open(store.path, "w") as f:
                f.write("{broken")
            self.assertEqual(len(store.load().profiles), 3)

    def test_safe_limit(self):
        g = st.GeneralSettings()
        p = st.Profile(cps=1000)
        self.assertEqual(st.effective_cps(p, g), 120.0)
        g.safe_limit = False
        self.assertEqual(st.effective_cps(p, g), 1000.0)


class EngineMathTests(unittest.TestCase):
    def test_interval_exact_without_humanize(self):
        rng = random.Random(1)
        self.assertAlmostEqual(next_interval_ms(ClickConfig(cps=1000, randomize=False), rng), 1.0)
        self.assertAlmostEqual(next_interval_ms(ClickConfig(cps=100, randomize=False), rng), 10.0)
        self.assertAlmostEqual(next_interval_ms(ClickConfig(cps=5000, randomize=False), rng), 1.0)  # clamped

    def test_humanize_bounded_and_mean_preserving(self):
        rng = random.Random(7)
        cfg = ClickConfig(cps=20, randomize=True, jitter_percent=25)
        xs = [next_interval_ms(cfg, rng) for _ in range(20000)]
        self.assertTrue(all(37.5 - 1e-9 <= x <= 62.5 + 1e-9 for x in xs))
        self.assertAlmostEqual(sum(xs) / len(xs), 50.0, delta=0.3)


class StatsTests(unittest.TestCase):
    def test_live_cps(self):
        s = ClickStats()
        now = time.perf_counter_ns()
        for i in range(50):
            s.record(now - (49 - i) * 20_000_000)  # 50 CPS over the last second
        snap = s.snapshot()
        self.assertAlmostEqual(snap["cps"], 50.0, delta=1.0)
        self.assertAlmostEqual(snap["interval_ms"], 20.0, delta=0.01)
        self.assertEqual(snap["session"], 50)


class I18nTests(unittest.TestCase):
    def test_same_keys(self):
        self.assertEqual(set(i18n.EN), set(i18n.FR))

    def test_detect(self):
        old = {k: os.environ.get(k) for k in ("LC_ALL", "LC_MESSAGES", "LANG", "LANGUAGE")}
        try:
            for k in old:
                os.environ.pop(k, None)
            os.environ["LANG"] = "fr_FR.UTF-8"
            self.assertEqual(i18n.detect(), "fr")
            os.environ["LC_ALL"] = "en_US.UTF-8"
            self.assertEqual(i18n.detect(), "en")
        finally:
            for k, v in old.items():
                if v is None:
                    os.environ.pop(k, None)
                else:
                    os.environ[k] = v

    def test_format_placeholders(self):
        for code in ("en", "fr"):
            i18n.apply(code)
            self.assertIn("F6", i18n.T("ring.hint", key="F6"))
            self.assertIn("sober", i18n.T("state.paused_target", target="sober"))
        i18n.apply("en")


class HotkeyTests(unittest.TestCase):
    def test_parse_format(self):
        try:
            from cadence.hotkeys import Hotkey
        except OSError:
            self.skipTest("libX11 not available")
        hk = Hotkey.parse("Ctrl+Shift+o")
        self.assertEqual(hk.mods, ("Ctrl", "Shift"))
        self.assertEqual(hk.key, "o")
        self.assertEqual(hk.serialize(), "Ctrl+Shift+o")
        self.assertEqual(hk.label(), "Ctrl + Shift + O")
        self.assertTrue(Hotkey.parse("Mouse4").is_mouse)
        self.assertTrue(Hotkey.parse("").empty)


if __name__ == "__main__":
    unittest.main()
