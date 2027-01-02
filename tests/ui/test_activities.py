"""Activities and activity places on the map, with simulated data. usage: test_activities.py [folder for pictures]"""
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
st = Stage(port=47880 + plugin * 4); b = None
try:
    a = st.admin(); b = Browser(port=9388 + plugin * 20)
    def shot(n):
        if out: b.shot(out / f"{n}.png")
    def text(): return b.js("document.querySelector('.pane').innerText")
    def tab(t): b.js(f"[...document.querySelectorAll('.tab')].find(x=>x.innerText.trim()==={t!r}).click()"); time.sleep(.3)
    def chip(t): b.js(f"[...document.querySelectorAll('.chip')].find(x=>x.innerText.trim().startsWith({t!r})).click()"); time.sleep(.5)
    b.go(st.url + "/"); b.wait("document.querySelector('.pair')")
    for d in a("/api/pair", {})["code"]["code"]: b.js(f"[...document.querySelectorAll('.pad-keys button')].find(x=>x.textContent==='{d}').click()")
    b.wait("document.querySelector('.shell')"); b.tap("[data-view=activities]"); b.wait("document.querySelector('.stats')")
    ok("reset times work without the game", "Daily reset" in text() and "once you log in" in text()); shot("act-empty")
    st.simulate(seconds=600, zone_every=600); b.wait("document.querySelector('.pane').innerText.includes('Quest journal')", 30); t = text()
    ok("overview shows progress and timers", all(x in t for x in ("Leve allowances", "Treasure map", "Ready", "Hunt bills", "Sightseeing", "50 / 340")), t); shot("act-overview")
    tab("Quests"); t = text(); ok("quests show objective, place and hand-in", "speak with someone" in t and "Hand in" in t and "Kholusia" in t and "You can start here" in t and "A Quest to Start" in t, t); shot("act-quests")
    tab("Hunts"); t = text(); ok("bills show targets, kills and places", "Hobgoblin" in t and "1 / 3" in t and "Cracked Shell Beach" in t and "Coquecigrue" in t and "newer bill" in t, t)
    shot("act-hunts"); b.js("document.querySelector('summary').click()"); time.sleep(.3); t = text()
    ok("unreached hunting log targets are hidden", "Not reached yet" in t and "Little Ladybug" not in t); shot("act-log")
    b.wait("[...document.querySelectorAll('.target.done')].some(x=>x.innerText.includes('Hobgoblin'))", 20); ok("a kill updates the screen, and an opened log stays open", b.js("document.querySelector('details').open"))
    tab("Challenge Log"); t = text(); ok("challenge log counts and hides finished", "Dungeon Master" in t and "3 / 5" in t and "Feeling Lucky" not in t, t[:400]); shot("act-challenge")
    tab("Wondrous Tails"); t = text(); ok("wondrous tails shows stickers and claims", "3 / 9" in t and "Claim sticker" in t, t[:300]); shot("act-bingo")
    tab("Shared FATEs"); t = text(); ok("shared fates show ranks and age", "Rank 2 of 3" in t and "2 h ago" in t and "Not loaded" in t, t[:500]); ok("unreached regions are hidden", "Living Memory" not in t); shot("act-fates")
    tab("Logs"); b.wait("document.querySelectorAll('.pane .item').length>20"); t = text(); ok("undiscovered vistas keep their names hidden", "Undiscovered vista" in t and "Astalicia" not in t and "Living Memory" not in t and "aren’t named here" in t, t[:500]); shot("act-logs")
    b.js("(()=>{const i=document.querySelector('.search input');i.value='Astalicia';i.dispatchEvent(new Event('input'))})()"); time.sleep(.7); ok("search does not give hidden names away", "Nothing matches" in text())
    b.tap("[aria-label='Show spoilers']"); time.sleep(.8); ok("spoilers can be shown", "The Astalicia" in text()); b.tap("[aria-label='Show spoilers']")
    b.js("(()=>{const i=document.querySelector('.search input');i.value='';i.dispatchEvent(new Event('input'))})()")
    chip("Crafting"); time.sleep(.6); t = text(); ok("crafting lists recipes by class", "Smithing" in t and "newer recipes" in t and "Hidden" in t, t[:300]); shot("act-crafting")
    chip("Fishing"); time.sleep(.6); ok("fishing lists places", b.js("document.querySelectorAll('.pane .chip.place').length>3")); chip("Achievements"); time.sleep(.6); ok("achievements say they are not loaded", "Open Achievements" in text())
    tab("Quests"); b.js("document.querySelector('.chip.place').click()"); b.wait("document.querySelector('.map-card') && !document.querySelector('.map-card').hidden", 10); ok("a place opens on the map", "Simulated: " in b.js("document.querySelector('.map-card').innerText")); shot("act-map")
    m = b.js("fetch('/api/marks/492').then(r=>r.json())"); layers = {x["layer"] for x in m["list"]}; ok("the map gets quests, bills, vistas and more", {"quest", "open", "bill", "vista", "gather", "fish"} <= layers, layers)
    q = [x for x in m["list"] if x["layer"] == "quest" and "Myth" in x["name"]]; ok("the game's own marker replaces the file's", len(q) == 1 and q[0]["radius"] == 60 and (q[0]["x"], q[0]["y"]) == (1143, 560), q)
    b.tap("[aria-label='Map options']"); b.wait("document.querySelector('.sheet')"); chip("Gathering"); chip("Fishing"); time.sleep(1.2); shot("act-map-options")
    b.js("document.querySelector('.sheet [aria-label=Close]').click()"); b.tap("[aria-label='Zoom out']"); time.sleep(1); shot("act-map-layers")
    d = json.loads((st.data / "config.json").read_text())["devices"][0]["layout"]; ok("chosen places are stored on the PC", set(d["mapShow"]) == {"quest", "open", "bill", "gather", "fish"} and d["spoilers"] is False, d)

    errs = [e for e in b.errors if "favicon" not in e]; ok("no page errors", not errs, errs)
    print(passed, "passed")
except Exception:
    if b: print("page errors:", b.errors)
    if out and b: b.shot(out / "failed.png")
    raise
finally:
    if b: b.close()
    st.close()
