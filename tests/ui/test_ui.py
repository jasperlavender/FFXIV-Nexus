"""Interface test: real app, real game files, simulated game position. usage: test_ui.py [folder for pictures]"""
import sys, time, pathlib
sys.path.insert(0, str(pathlib.Path(__file__).parent))
from stage import Stage, DECK; from browser import Browser
out = pathlib.Path(sys.argv[1]) if len(sys.argv) > 1 else None
passed = 0
def ok(name, cond, info=""):
    global passed
    if not cond: raise AssertionError(f"{name} {info}")
    passed += 1; print("ok  ", name)
def shot(n):
    if out: b.shot(out / f"{n}.png")

st = Stage(port=47820); b = None
try:
    a = st.admin(); a("/api/deck", DECK); st.simulate(seconds=600, zone_every=600); b = Browser(port=9378)
    def press(t): b.js(f"{b.text(t)}.click()")
    def pair():
        for d in a("/api/pair", {})["code"]["code"]: b.js(f"[...document.querySelectorAll('.pad-keys button')].find(x=>x.textContent==='{d}').click()")
        b.wait("document.querySelector('.shell')")
    b.go(st.url + "/"); b.wait("document.querySelector('.pair')"); pair(); b.wait("document.querySelector('.tile')")
    ok("pairing shows the deck", True)
    ok("simulated data is labeled", b.wait("document.querySelector('.notice.sim')?.innerText.includes('SIMULATED')"))
    press("More"); ok("button pages open", b.js("document.querySelector('.tab.on').innerText") == "Second page"); press("Back")

    # split layout
    press("Layout"); b.wait("document.querySelector('.sheet')"); shot("sheet"); press("Map and FATEs")
    b.wait("document.querySelectorAll('.pane').length===2 && document.querySelector('.map-title strong')?.innerText==='Kholusia' && document.querySelectorAll('.fate').length===4", 25); time.sleep(1.2); shot("split")
    ok("split layout shows map and FATEs together", True)
    x, y = b.rect(".divider"); w0 = b.js("document.querySelector('.pane').offsetWidth")
    b.touch("touchStart", [(x, y)]); [b.touch("touchMove", [(x - i * 30, y)]) for i in range(1, 6)]; b.touch("touchEnd", [])
    time.sleep(.3); ok("divider drags", b.js("document.querySelector('.pane').offsetWidth") < w0 - 100)

    # map gestures: compare pixels before and after
    pic = "(()=>{const c=document.querySelector('.map-canvas');return [...c.getContext('2d').getImageData(c.width/4|0,c.height/3|0,40,40).data].reduce((a,v,i)=>(a*31+v)%1e9,7)})()"
    x, y = b.rect(".map-canvas")
    b.touch("touchStart", [(x, y)]); [b.touch("touchMove", [(x - i * 15, y - i * 10)]) for i in range(1, 8)]; b.touch("touchEnd", [])
    time.sleep(.4); ok("dragging the map stops following", not b.js("!!document.querySelector('.map-tools .round.on')"))
    p1 = b.js(pic); b.touch("touchStart", [(x - 40, y), (x + 40, y)]); [b.touch("touchMove", [(x - 40 - i * 12, y), (x + 40 + i * 12, y)]) for i in range(1, 9)]; b.touch("touchEnd", [])
    time.sleep(.4); ok("pinch zooms", b.js(pic) != p1); shot("zoomed")
    b.tap("[aria-label='Follow my position']"); time.sleep(.5); ok("follow turns back on", b.js("!!document.querySelector('.map-tools .round.on')"))
    b.tap(".fate"); b.wait("!document.querySelector('.map-card').hidden"); time.sleep(.5); ok("a FATE tap shows it on the map", b.js("document.querySelector('.map-card strong').innerText").startswith("Simulated")); shot("card")

    # teleports open the map elsewhere, and there is a way back
    b.tap(".pane-fates"); b.tap("[data-view=teleports]"); b.wait("document.querySelector('.pane-teleports .item')")
    b.js("(()=>{const i=document.querySelector('.pane-teleports input');i.value='jobb';i.dispatchEvent(new Event('input'))})()")
    ok("teleport search filters", b.js("document.querySelectorAll('.pane-teleports .item').length") == 1)
    b.tap(".pane-teleports .item"); b.wait("document.querySelector('.map-title strong').innerText==='Lakeland' && !document.querySelector('.map-card').hidden", 20)
    ok("a destination shows its cost on the map", "312" in b.js("document.querySelector('.map-card').innerText")); time.sleep(.6); shot("destination")
    b.tap("[aria-label='Back to my map']"); b.wait("document.querySelector('.map-title strong').innerText==='Kholusia'"); ok("back to the live map", True)
    b.tap(".map-title"); b.wait("document.querySelector('.sheet .item')"); b.js("(()=>{const i=document.querySelector('.sheet input');i.value='limsa upper';i.dispatchEvent(new Event('input'))})()")
    ok("map browser search", "Limsa" in b.js("document.querySelector('.sheet .item').innerText")); b.tap(".sheet .item"); b.wait("document.querySelectorAll('.floors .chip').length>1", 20); time.sleep(.8); ok("floors are offered", True); shot("floors")

    # the game goes away and comes back in another zone
    st.stop_sim(); b.wait("!document.querySelector('.notice.sim')"); ok("the game disconnecting is noticed", True)
    st.simulate(zone_every=5); b.wait("document.querySelector('.map-title strong').innerText==='Kholusia'", 20); b.wait("document.querySelector('.map-title strong').innerText==='Lakeland'", 15); ok("the map follows zone changes", True)

    # the PC app restarts
    st.stop_sim(); st.stop_host(); b.wait("document.querySelector('.offline .notice')?.innerText.includes('Reconnecting')", 25); shot("offline"); ok("losing the PC is shown, with its symbol", b.js("document.querySelector('.notice .ic').getBBox().width") > 5)
    st.start(); a = st.admin(); t = time.time(); b.wait("!document.querySelector('.offline')", 20); ok(f"reconnects by itself ({time.time() - t:.1f} s)", True)
    ok("layout survived", b.js("document.querySelectorAll('.pane').length") == 2)
    expected = [e for e in b.errors if "WebSocket" not in e and "ERR_CONNECTION" not in e]
    ok("no page errors", not expected, expected)
    a(f"/api/devices/{a('/api/state')['devices'][0]['id']}/remove", {}); b.wait("document.querySelector('.pair')", 15); ok("removing the tablet locks it out at once", True)
    print(f"\n{passed} interface checks passed")
except AssertionError as e:
    print("FAILED", e); print(b.errors if b else ""); shot("failure"); failed = True
finally:
    if b: b.close()
    st.close()
if "failed" in globals(): sys.exit(1)
