"""The Social screen, with simulated data. usage: test_social.py [folder for pictures]"""
import os, sys, time, pathlib, json
sys.path.insert(0, str(pathlib.Path(__file__).parent))
from stage import Stage; from browser import Browser
out = pathlib.Path(sys.argv[1]) if len(sys.argv) > 1 else None
passed = 0
def ok(name, cond, info=""):
    global passed
    if not cond: raise AssertionError(f"{name} {info}")
    passed += 1; print("ok  ", name)
plugin = os.environ.get("NEXUS_STAGE") == "plugin"
st = Stage(port=47890 + plugin * 4); b = None
try:
    a = st.admin(); b = Browser(port=9389 + plugin * 20)
    def shot(n):
        if out: b.shot(out / f"{n}.png")
    def text(): return b.js("document.querySelector('.pane').innerText")
    def tab(t): b.js(f"[...document.querySelectorAll('.tab')].find(x=>x.innerText.trim()==={t!r}).click()"); time.sleep(.3)
    def chip(t): b.js(f"[...document.querySelectorAll('.chip')].find(x=>x.innerText.trim().startsWith({t!r})).click()"); time.sleep(.5)
    b.go(st.url + "/"); b.wait("document.querySelector('.pair')")
    for d in a("/api/pair", {})["code"]["code"]: b.js(f"[...document.querySelectorAll('.pad-keys button')].find(x=>x.textContent==='{d}').click()")
    b.wait("document.querySelector('.shell')"); st.simulate(seconds=600, zone_every=600)
    b.tap("[data-view=social]"); b.wait("document.querySelectorAll('.person').length===4"); t = text(); ok("friends show state, place and age", "Kholusia" in t and "visiting Elsewhere" in t and "Busy" in t and "min ago" in t and "2 of 4 online" in t, t); shot("social-friends")
    chip("Online only"); ok("online-only filter", b.js("document.querySelectorAll('.person').length") == 2); chip("Online only")
    b.js("document.querySelector(\"[aria-label='Add Sim Person 02 to favorites']\").click()"); b.wait("document.querySelector(\"[aria-label='Remove Sim Person 02 from favorites']\")"); tab("Favorites"); ok("favorites are kept", "Sim Person 02" in text() and b.js("document.querySelectorAll('.person').length") == 1)
    raw = (st.data / "config.json").read_text(); ok("favorites are stored without names", "0000000000000002" in raw and "Sim Person" not in raw)
    tab("Simulated Company"); t = text(); ok("a partly loaded company says so", "Not everyone is loaded" in t and "25 h ago" in t, t[:300]); tab("Never Opened"); ok("an unopened linkshell says so", "Not loaded yet" in text()); shot("social-unloaded")
    tab("Party"); ok("the party is listed", "Sim Healer" in text() and "Limsa Lominsa" in text()); shot("social-party")
    ok("simulated progress is never saved", not (st.data / "progress.json").exists())
    if os.environ.get("NEXUS_STAGE") != "plugin": st.stop_sim(); b.wait("document.querySelector('.pane').innerText.includes('connected')", 15); ok("people disappear with the game", b.js("document.querySelectorAll('.person').length") == 0)
    b.go(st.url + "/"); b.wait("document.querySelector('.shell')")
    errs = [e for e in b.errors if "favicon" not in e]; ok("no page errors", not errs, errs)
    print(passed, "passed")
except Exception:
    if b: print("page errors:", b.errors)
    if out and b: b.shot(out / "failed.png")
    raise
finally:
    if b: b.close()
    st.close()
