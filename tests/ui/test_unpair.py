"""Unpairing from the tablet must really remove it, whichever half of Nexus serves the page."""
import sys, json, pathlib, time, os
sys.path.insert(0, str(pathlib.Path(__file__).parent))
from stage import Stage
from browser import Browser
code = 0; plugin = os.environ.get("NEXUS_STAGE") == "plugin"; passed = 0
st = Stage(port=47842 if plugin else 47840); b = None
def ok(name, cond, info=""):
    global passed
    if not cond: raise AssertionError(f"{name}: {info}")
    passed += 1; print("ok  ", name)
devices = lambda: json.loads((st.data / "config.json").read_text(encoding="utf-8-sig"))["devices"]
try:
    a = st.admin(); b = Browser(port=9396 if plugin else 9395); b.go(st.url); b.wait("document.querySelector('.pair')")
    for d in a("/api/pair", {})["code"]["code"]: b.tap(f"[...document.querySelectorAll('.pad-keys button')].find(b=>b.textContent==='{d}')")
    b.wait("document.querySelector('nav')"); ok("paired", len(devices()) == 1)
    b.js(b.text("Layout") + ".click()"); b.wait(b.text("Unpair this tablet")); b.js(b.text("Unpair this tablet") + ".click()"); time.sleep(.4)
    ok("one tap only asks", len(devices()) == 1 and b.js(f"!!{b.text('Tap again to unpair')}"))
    b.js(b.text("Tap again to unpair") + ".click()"); b.wait("document.querySelector('.pair')", 10, "pairing page after unpairing"); ok("the tablet asks for a code again", True)
    ok("it is gone from the PC", devices() == [], devices())
    b.go(st.url); b.wait("document.querySelector('.pair')", 10); ok("reloading doesn't bring it back", True)
    print(f"\n{passed} unpair checks passed")
except Exception as e: print("FAILED", type(e).__name__, e, devices()); code = 1
finally:
    if b: b.close()
    st.close()
sys.exit(code)
