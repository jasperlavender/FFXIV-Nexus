"""Coming back after the tablet slept or the network went away, including the ways iPads lose connections. usage: test_reconnect.py [part]"""
import os, sys, time, pathlib
sys.path.insert(0, str(pathlib.Path(__file__).parent))
from stage import Stage; from browser import Browser; from relay import Relay
plugin = os.environ.get("NEXUS_STAGE") == "plugin"; parts = ["sleep", "stuck", "button", "requests"]
part = sys.argv[1] if len(sys.argv) > 1 else None
if part is None: # each part has its own copy of Nexus, so they can run side by side
    import subprocess
    runs = [(p, subprocess.Popen([sys.executable, __file__, p], stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True, encoding="utf-8")) for p in parts]
    bad = 0
    for p, r in runs: out = r.communicate()[0]; print(out.strip()); bad += r.returncode != 0
    print(f"{bad} parts failed" if bad else "all reconnect checks passed"); sys.exit(bad)

n = parts.index(part) + 4 * plugin; P = 48000 + n * 10; passed = 0
def ok(name, cond, info=""):
    global passed
    if not cond: raise AssertionError(f"{name} {info}")
    passed += 1; print("ok  ", name)
st = Stage(port=P); r = Relay(P + 5, P); b = None
UP = "!!document.querySelector('.shell:not(.offline)')"; DOWN = "!!document.querySelector('.shell.offline')"
WAKE = "document.dispatchEvent(new Event('visibilitychange'))"
def back(limit):
    t = time.time()
    while time.time() - t < limit:
        try:
            if b.js(UP): return time.time() - t
        except RuntimeError: pass # between two pages
        time.sleep(.1)
    return None
try:
    a = st.admin(); st.simulate(seconds=600, zone_every=600)
    b = Browser(port=9430 + n, args=(f"--host-resolver-rules=MAP localhost:{P} 127.0.0.1:{P + 5}",)); b.go(st.url + "/"); b.wait("document.querySelector('.pair')")
    for d in a("/api/pair", {})["code"]["code"]: b.js(f"[...document.querySelectorAll('.pad-keys button')].find(x=>x.textContent==='{d}').click()")
    b.wait(UP); b.js("window.same = true")

    if part == "sleep":
        r.lose(); time.sleep(4); b.js(WAKE); b.wait(DOWN, 6); ok("a connection lost during a short sleep is noticed on waking", True)
        t = back(8); ok(f"and replaced ({t or 0:.1f} s)", t is not None); ok("without reloading the page", b.js("window.same"))
        r.lose(silent=True); b.wait(DOWN, 30); time.sleep(12); r.restore(); t = back(12); ok(f"back after the network was away ({t or 0:.1f} s)", t is not None)
    if part == "stuck":
        # WebKit bug 308073: new live connections hang, ordinary requests work, and only a new page helps.
        b.js("window.WebSocket = class { constructor() { this.readyState = 0 } close() {} send() {} }; WebSocket.OPEN = 1"); r.lose(); time.sleep(1); b.js(WAKE)
        b.wait(DOWN, 8); t = back(30); ok(f"stuck live connections are cured by a new page ({t or 0:.1f} s)", t is not None); ok("the page was reloaded", not b.js("window.same"))
        # If that doesn't help, the page must not reload over and over.
        b.js("window.again = true; window.WebSocket = class { constructor() { this.readyState = 0 } close() {} send() {} }; WebSocket.OPEN = 1"); r.lose(); time.sleep(1); b.js(WAKE); b.wait(DOWN, 8); time.sleep(20)
        ok("it doesn't reload again right away", b.js("window.again")); ok("and offers to reload by hand", b.js("[...document.querySelectorAll('.notice .btn')].some(x => x.textContent === 'Reload' && !x.hidden)"))
    if part == "button":
        b.js("""(() => { const Real = WebSocket; let hang = 1; window.made = 0; window.WebSocket = function (u) { made++; return hang-- > 0 ? { readyState: 0, close() {}, send() {} } : new Real(u); }; WebSocket.OPEN = 1; })()""")
        r.lose(); time.sleep(1); b.js(WAKE); b.wait("window.made === 1", 10); time.sleep(2)
        ok("the button can be pressed", b.js("(()=>{const x=document.querySelector('.notice .btn');return !x.disabled&&getComputedStyle(x).pointerEvents!=='none'})()"))
        b.tap(".notice .btn"); t = back(3); ok(f"Try now replaces a hanging attempt at once ({t or 0:.1f} s)", t is not None)
        b.js("window.fetch = () => new Promise(() => {})"); r.lose(); time.sleep(1); b.js(WAKE); b.wait(DOWN, 8); t = back(10); ok(f"hanging requests don't hold up the live connection ({t or 0:.1f} s)", t is not None)
    if part == "requests":
        b.js("[...document.querySelectorAll('[data-view=map]')][0].click()"); b.wait("document.querySelector('.map-title strong')?.innerText==='Kholusia'", 30)
        # The next zone's map fails to load once, as it does when the tablet sleeps in the middle of it.
        b.js("(()=>{const f=window.fetch;let n=1;window.fetch=(u,o)=>String(u).startsWith('/api/map/')&&n-->0?Promise.reject(new TypeError('lost')):f(u,o)})()")
        st.stop_sim(); st.simulate(zone_every=8); b.wait("document.querySelector('.map-title strong').innerText==='Lakeland'", 30); ok("a zone map that failed to load is tried again", True)
    errs = [e for e in b.errors if not any(x in e for x in ("WebSocket", "ERR_", "favicon"))]; ok("no page errors", not errs, errs)
    print(f"{part}: {passed} passed")
except Exception as e: print(f"FAILED {part}: {type(e).__name__} {e}", b and (b.js("document.body.innerText")[:200], b.errors)); sys.exit(1)
finally:
    if b: b.close()
    r.close(); st.close()
