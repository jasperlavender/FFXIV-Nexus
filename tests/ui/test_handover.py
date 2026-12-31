"""The game plugin alone, then the PC app starting and stopping next to it, seen from one paired tablet."""
import sys, json, pathlib, time, os
sys.path.insert(0, str(pathlib.Path(__file__).parent))
import stage
from stage import PluginStage, DECK
from browser import Browser
Host = getattr(stage, "Host", stage.Stage)
OUT = pathlib.Path(os.environ["NEXUS_SHOTS"]) if os.environ.get("NEXUS_SHOTS") else None
passed = 0
def ok(name, cond, info=""):
    global passed
    if not cond: raise AssertionError(f"{name}: {info}")
    passed += 1; print("ok  ", name)
def shot(n): OUT and b.shot(OUT / f"{n}.png")
def until(f, t=15):
    end = time.time() + t; start = time.time()
    while time.time() < end:
        if f(): return round(time.time() - start, 1)
        time.sleep(.1)
    raise AssertionError("timed out waiting")
st = PluginStage(port=47850, warm=False); app = b = None
off = "[...document.querySelectorAll('nav button.off')].map(x=>x.dataset.view).join()"
view = "document.querySelector('nav button.on')?.dataset.view"
try:
    st.simulate(); time.sleep(1.5)
    n = st.state()["sent"]; ok("the game isn't read while no tablet looks", n == 0, n)
    b = Browser(port=9385); b.go(st.url); b.wait("document.querySelector('.pair')")
    ok("pairing page explains the in-game way", b.js("document.body.textContent.includes('/nexus')")); shot("plugin-pair")
    for d in st.say("code"): b.tap(f"[...document.querySelectorAll('.pad-keys button')].find(b=>b.textContent==='{d}')")
    b.wait("document.querySelector('nav')"); b.wait(f"{off}.length")
    ok("PC tabs are greyed out", b.js(off) == "deck,audio,apps,monitor", b.js(off))
    ok("a new tablet starts on the map", b.js(view) == "map", b.js(view))
    b.wait("document.querySelector('.pane-map').textContent.includes('Kholusia')", what='live map'); time.sleep(1.5); shot("plugin-map")
    b.tap("nav [data-view=deck]"); b.wait("document.body.textContent.includes('Deck isn’t available in the plugin version')"); ok("tapping one explains and stays put", b.js(view) == "map")
    for v, text in (("fates", None), ("teleports", None), ("activities", None), ("social", None)):
        b.tap(f"nav [data-view={v}]"); b.wait(f"{view} === '{v}'"); b.wait(f"document.querySelector('.pane-{v}').textContent.length > 60", what=v)
    ok("all FFXIV screens work without the app", True); shot("plugin-social")
    # A choice that is sent but never arrives, as when the plugin is just shutting down, must survive the hand-over.
    b.tap("nav [data-view=fates]"); b.wait(f"{view} === 'fates'"); time.sleep(1.2)
    b.js("(()=>{const p=WebSocket.prototype,s=window.__send=p.send;window.__lost=0;p.send=function(m){if(String(m).includes('\"t\":\"layout\"')){window.__lost++;return}return s.call(this,m)}})()")
    b.tap("nav [data-view=social]"); b.wait("window.__lost === 1", 5, "the choice was sent"); b.js("WebSocket.prototype.send = window.__send; 1")
    b.js("window.__same = 1")

    app = Host(data=st.data, port=47850, warm=False)
    took = until(lambda: not st.state()["serving"]); ok("the plugin steps aside for the app", st.state()["connected"], took)
    a = app.admin(); took = until(lambda: a("/api/state")["tablet"]["problem"] is None or "firewall" in a("/api/state")["tablet"]["problem"].lower(), 20); print(f"      app serving after {took} s")
    b.wait(f"{off} === ''", 25, "tabs unlock"); ok("the tablet comes back by itself with every tab", b.js("window.__same === 1") and b.js(view) == "social", b.js(view))
    ok("still the same paired tablet", len(a("/api/state")["devices"]) == 1 and b.js("!document.querySelector('.pair')"))
    ok("the game data keeps coming through the app", until(lambda: a("/api/state")["game"]["connected"]) >= 0)
    a("/api/deck", DECK); b.tap("nav [data-view=deck]"); b.wait("document.querySelector('.pane-deck').textContent.includes('Notepad')"); ok("the deck works", True); shot("app-deck")
    time.sleep(1)

    app.stop_host(); t0 = time.time()
    b.wait(f"{off}.length", 25, "tabs lock again"); print(f"      plugin serving again after {time.time()-t0:.1f} s")
    ok("the plugin takes over again", st.state()["serving"])
    ok("an open PC screen says what it needs", b.js("document.querySelector('.pane-deck').textContent.includes('Nexus Suite is a separate Windows program')")); shot("plugin-deck")
    cfg = json.loads((st.data / "config.json").read_text())
    ok("deck, tablet and layout survive", len(cfg["pages"]) == 2 and len(cfg["devices"]) == 1 and cfg["devices"][0]["layout"]["a"] == "deck", cfg["devices"])
    b.tap("nav [data-view=map]"); b.wait("document.querySelector('.pane-map canvas')")

    st.stop_host() # at once, before the choice of screen was stored; b.wait("document.querySelector('.notice')?.textContent.includes('Waiting for FFXIV')", 25); ok("with the game closed it waits for FFXIV", True); shot("waiting")
    st.start(); b.wait("!document.querySelector('.notice').textContent.includes('Waiting')", 25); ok("and returns when the game starts", b.js(view) == "map")
    errs = [e for e in b.errors if "Failed to load resource" not in e and "WebSocket connection" not in e]; ok("no page errors", not errs, errs)
    log = (st.data / "plugin.log").read_text(); ok("no failures in the plugin's log", "ERROR" not in log and "FAILED" not in log, log[-600:])
    print(f"\n{passed} hand-over checks passed")
except AssertionError as e: print("FAILED", e); b and shot("handover-failed"); print(st.state()); print((st.data / "plugin.log").read_text()[-900:]); failed = True
finally:
    if b: b.close()
    if app and app.host.poll() is None: app.stop_host()
    st.close()
if "failed" in globals(): sys.exit(1)
