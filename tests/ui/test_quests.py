"""The full quest panel on the map, with simulated quests on real quest rows. usage: test_quests.py [folder for pictures]"""
import os, sys, time, pathlib
sys.path.insert(0, str(pathlib.Path(__file__).parent))
from stage import Stage; from browser import Browser
out = pathlib.Path(sys.argv[1]) if len(sys.argv) > 1 else None
passed = 0
def ok(name, cond, info=""):
    global passed
    if not cond: raise AssertionError(f"{name} {info}")
    passed += 1; print("ok  ", name)
plugin = os.environ.get("NEXUS_STAGE") == "plugin"
st = Stage(port=47930 if plugin else 47920); b = None
try:
    a = st.admin(); b = Browser(port=9398 if plugin else 9397)
    def shot(n):
        if out: b.shot(out / f"quest-{n}{'-plugin' if plugin else ''}.png")
    def card(): return b.js("document.querySelector('.map-card').innerText")
    def status(p): return b.js(f"fetch({p!r}).then(r=>r.status)")
    def marker(name):
        # Where a marker is on screen: the map fills its pane, whole and centered.
        m = b.js("fetch('/api/marks/492').then(r=>r.json())"); s = next(x for x in m["list"] if name in x["name"])
        r = b.js("(()=>{const r=document.querySelector('.map-canvas').getBoundingClientRect();return [r.x,r.y,r.width,r.height]})()"); z = min(r[2], r[3]) / 2048 * .96
        return (r[0] + r[2] / 2 + (s["x"] - 1024) * z, r[1] + r[3] / 2 + (s["y"] - 1024) * z)
    def open_(name, ready):
        b.js("document.querySelector('.map-card:not([hidden]) [aria-label=Close]')?.click()"); b.js("for(let i=0;i<4;i++)document.querySelector('[aria-label=\"Zoom out\"]').click()"); time.sleep(.6)
        # The page ignores a touch of over half a second, which a busy PC can turn a tap into.
        for _ in range(3):
            b.tap(marker(name)); time.sleep(.8)
            if b.js("!!document.querySelector('.map-card.quest:not([hidden])')"): break
        b.wait(f"document.querySelector('.map-card.quest:not([hidden])')?.innerText.includes({ready!r})", 20, f"{name}: {ready}"); time.sleep(.5)
    def pictures(): return b.js("[...document.querySelectorAll('.map-card img')].map(i=>[new URL(i.src).pathname,i.complete&&i.naturalWidth])")
    b.go(st.url + "/"); b.wait("document.querySelector('.pair')")
    for d in a("/api/pair", {})["code"]["code"]: b.js(f"[...document.querySelectorAll('.pad-keys button')].find(x=>x.textContent==='{d}').click()")
    b.wait("document.querySelector('.shell')"); st.simulate(seconds=600, zone_every=600); b.tap("[data-view=map]")
    b.wait("document.querySelector('.map-title strong').innerText==='Kholusia'", 30); b.wait("fetch('/api/marks/492').then(r=>r.json()).then(m=>m.list.length>3)"); time.sleep(1)

    open_("Unlock Quest", "Requirements"); t = card()
    ok("a quest to start shows its description, rewards and requirements", all(x in t for x in ("You can start this", "Level 15", "description of a quest you can start", "Jandelaine's Token", "Rewards", "1,440", "Given by")), t)
    ok("it shows no journal or objectives", "Journal" not in t and "What to do now" not in t, t)
    p = pictures(); ok("banner and reward pictures come from the game files", p[0] == ["/img/quest/66746", 736] and len(p) >= 3 and all(w for _, w in p), p); shot("open")
    open_("Choice of Rewards", "Requirements"); t = card()
    ok("rewards to choose from are listed", "Choose one" in t and "Bone Armillae" in t and "Allagan Bronze Piece" in t and "hasn’t arrived" in t, t); ok("a quest without banner has none", not any("/img/quest/" in x for x, _ in pictures())); shot("choice")
    open_("Myth Takes Form", "Requirements"); t = card()
    ok("an accepted quest shows its journal entry and objective", all(x in t for x in ("In progress", "description of the first quest", "journal entry for step one", "What to do now", "speak with someone", "Show on this map", "1,701 gil", "Miner or Botanist")), t)
    ok("paragraphs are kept apart", b.js("[...document.querySelectorAll('.map-card section')].find(s=>s.innerText.startsWith('Journal')).querySelectorAll('p').length") == 2); shot("accepted")
    ok("the panel stays on the map", b.js("(()=>{const c=document.querySelector('.map-card').getBoundingClientRect(),m=document.querySelector('.map').getBoundingClientRect();return c.left>=m.left&&c.right<=m.right&&c.top>=m.top&&c.bottom<=m.bottom})()"))
    b.js("document.querySelector('.quest-scroll').scrollTop=90"); before = b.js("document.querySelector('.quest-scroll').scrollTop"); time.sleep(14 if not plugin else 6)
    ok("news from the game keep the reading place", b.js("document.querySelector('.quest-scroll').scrollTop") == before, before)
    b.js("[...document.querySelectorAll('.map-card .chip.place')][0].click()"); time.sleep(1.2); ok("an objective opens on the map, with the panel", "speak with someone" in card() and "Requirements" in card()); shot("objective")

    ok("other quests are not answered", [status("/api/quest/65781"), status("/img/quest/65781"), status("/api/quest/999999"), status("/api/quest/x")] == [404] * 4)
    ok("item pictures nobody opened are not served", status("/img/icon/25001") == 404)
    b.tap("[data-view=activities]"); b.wait("document.querySelector('.tabs')"); b.js("[...document.querySelectorAll('.tab')].find(x=>x.innerText.trim()==='Quests').click()"); b.wait("[...document.querySelectorAll('.panel')].some(x=>x.innerText.includes('Morsel of the Deep')&&x.querySelector('.chip.place'))")
    b.js("[...document.querySelectorAll('.panel')].find(x=>x.innerText.includes('Morsel of the Deep')).querySelector('.chip.place').click()"); b.wait("document.querySelector('.map-card.quest')?.innerText.includes('Requirements')")
    ok("a quest from Activities opens the same panel", "Ready to hand in" in card() and "To finish" in card(), card()); shot("handin")
    b.cmd("Emulation.setDeviceMetricsOverride", width=800, height=1280, deviceScaleFactor=1.5, mobile=True); time.sleep(.6); b.js("document.querySelector('[aria-label=\"Close\"]').click()"); time.sleep(.3)
    b.js("document.querySelector('[aria-label=\"Zoom out\"]').click()"); time.sleep(.5); shot("upright-map")
    st.stop_sim(); b.wait("fetch('/api/quest/68774').then(r=>r.status===404)", 20); ok("simulated quests are gone when the source stops", True)
    errs = [e for e in b.errors if "favicon" not in e and "404" not in e]; ok("no page errors", not errs, errs)
    print(passed, "passed")
except Exception:
    if b: print("page errors:", b.errors)
    if out and b: b.shot(out / f"quest-failed{'-plugin' if plugin else ''}.png")
    raise
finally:
    if b: b.close()
    st.close()
