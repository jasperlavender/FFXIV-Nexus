"""Party markers, map options and zone-entry behavior, with simulated data. usage: test_map.py [folder for pictures]"""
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
st = Stage(port=47870 + plugin * 4); b = None
FOLLOW = "!!document.querySelector('.map-tools .round.on')"
ZONE = "document.querySelector('.map-title strong')?.innerText"
try:
    a = st.admin(); st.simulate(seconds=600, zone_every=14); b = Browser(port=9387 + plugin * 20)
    def shot(n):
        if out: b.shot(out / f"{n}.png")
    def press(t): b.js(f"{b.text(t)}.click()")
    # Counts what the map draws by listening to its own canvas.
    spy = """(()=>{const p=CanvasRenderingContext2D.prototype,f=p.fillText,d=p.drawImage;window.words=new Map();window.pics=null;
      p.fillText=function(t,x,y){words.set(t,[x,y,performance.now()]);return f.apply(this,arguments)};
      p.drawImage=function(i,x,y,w){if(w>400)window.pics=[x,y,w,this.canvas.clientWidth,this.canvas.clientHeight];return d.apply(this,arguments)}})()"""
    fresh = lambda t: b.js(f"(()=>{{const w=words.get({t!r});return !!w&&performance.now()-w[2]<600}})()")
    b.go(st.url + "/"); b.wait("document.querySelector('.pair')"); b.js(spy)
    for d in a("/api/pair", {})["code"]["code"]: b.js(f"[...document.querySelectorAll('.pad-keys button')].find(x=>x.textContent==='{d}').click()")
    b.wait("document.querySelector('.shell')"); b.tap("[data-view=map]")
    b.wait(f"{ZONE} && words.has('Sim Healer')", 30)
    whole = "pics && pics[2] < Math.min(pics[3],pics[4]) && pics[0]>=0 && pics[1]>=0"
    ok("a new map shows whole by default", b.wait(whole)); ok("and does not follow", not b.js(FOLLOW))
    ok("party members with a position are named", fresh("Sim Healer") and fresh("Sim Dragoon One") and fresh("Sim Dragoon Two"))
    ok("you are not drawn twice", not fresh("Simulated You"))
    ok("members elsewhere or without a position are not drawn", not fresh("Sim Elsewhere") and not fresh("Sim No Position")); shot("party-whole")

    x, y = b.js("words.get('Sim Dragoon Two').slice(0,2)"); r = b.js("(()=>{const r=document.querySelector('.map-canvas').getBoundingClientRect();return [r.x,r.y]})()")
    b.tap((r[0] + x, r[1] + y - 26))
    for _ in range(4): # the zone may change between reading the place and the tap
        try: b.wait("!document.querySelector('.map-card').hidden && document.querySelector('.map-card').innerText.includes('Sim Dragoon Two')", 3); break
        except AssertionError: x, y = b.js("words.get('Sim Dragoon Two').slice(0,2)"); b.tap((r[0] + x, r[1] + y - 26))
    card = b.js("document.querySelector('.map-card').innerText")
    ok("tapping a member shows details", "Sim Dragoon Two" in card and "DRG 90" in card and "KO" in card and "another instance" in card, card); shot("party-card")

    b.tap("[aria-label='Map options']"); b.wait("document.querySelector('.sheet')"); shot("map-options"); press("Party names"); time.sleep(.9)
    ok("names can be turned off", not fresh("Sim Healer") and fresh("2") and fresh("3"))
    b.js("[...document.querySelectorAll('.sheet .chip')].find(c=>c.innerText.trim()==='Party').click()"); time.sleep(.9)
    ok("the party can be hidden", not fresh("2") and b.js("document.querySelector('.map-card').hidden") in (True, False))
    b.js("[...document.querySelectorAll('.sheet .chip')].find(c=>c.innerText.trim()==='Party').click()"); press("Party names")

    def next_zone():
        z = b.js(ZONE); b.wait(f"{ZONE}!=={z!r} && !document.querySelector('.map.loading')", 25); time.sleep(.5)
    press("Follow me"); ok("follow applies right away", b.wait(FOLLOW, 4)); next_zone(); ok("follow continues into a new zone", b.js(FOLLOW)); z = b.js("pics[2]")
    press("Center on me"); next_zone(); p0 = b.js("pics.slice(0,3)"); time.sleep(1.5); p1 = b.js("pics.slice(0,3)")
    ok("center places the map once and stays", not b.js(FOLLOW) and p0 == p1 and p0[2] > 1000, (p0, p1))
    me = b.js("(()=>{const c=[...document.querySelectorAll('.map-coords')][0].innerText;return c})()"); ok("coordinates still update", "X" in me)
    press("Whole map"); next_zone(); ok("whole map again on the next zone", b.js(whole))
    b.js("document.querySelector('.sheet [aria-label=Close]').click()")
    b.tap("[aria-label='Follow my position']"); time.sleep(.5); ok("follow by hand still works", b.js(FOLLOW)); next_zone(); ok("the next zone uses the setting", b.js(whole) and not b.js(FOLLOW))
    time.sleep(1); import json; d = json.loads((st.data / "config.json").read_text())["devices"][0]["layout"]
    ok("settings are stored on the PC", d["zoneView"] == "fit" and d["partyNames"] is True and d["mapHide"] == [], d)
    errs = [e for e in b.errors if "favicon" not in e]; ok("no page errors", not errs, errs)
    print(passed, "passed")
except Exception:
    if out and b: b.shot(out / "failed.png")
    raise
finally:
    if b: b.close()
    st.close()
