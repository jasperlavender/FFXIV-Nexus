"""Drives a hidden Edge window through its debugging port. Used by the interface tests only."""
import base64, itertools, json, pathlib, shutil, subprocess, tempfile, time, urllib.request
import websocket

EDGE = r"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe"

class Browser:
    def __init__(self, port=9377, size=(1280, 800), scale=1.5, touch=True, args=()):
        self.dir = tempfile.mkdtemp(prefix="nexus-ui-")
        self.p = subprocess.Popen([EDGE, "--headless=new", f"--remote-debugging-port={port}", f"--user-data-dir={self.dir}", "--remote-allow-origins=*",
            "--ignore-certificate-errors", "--no-first-run", "--mute-audio", f"--window-size={size[0]},{size[1]}", *args, "about:blank"], stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
        for _ in range(60):
            try:
                t = [x for x in json.load(urllib.request.urlopen(f"http://127.0.0.1:{port}/json")) if x["type"] == "page"][0]; break
            except (OSError, IndexError): time.sleep(.25)
        self.ws = websocket.create_connection(t["webSocketDebuggerUrl"], timeout=20)
        self.ids = itertools.count(1); self.errors = []
        for d in ("Page", "Runtime", "Log", "Network"): self.cmd(f"{d}.enable")
        self.cmd("Emulation.setDeviceMetricsOverride", width=size[0], height=size[1], deviceScaleFactor=scale, mobile=touch)
        if touch: self.cmd("Emulation.setTouchEmulationEnabled", enabled=True, maxTouchPoints=2)

    def cmd(self, method, **params):
        i = next(self.ids); self.ws.send(json.dumps({"id": i, "method": method, "params": params}))
        while True:
            m = json.loads(self.ws.recv())
            if m.get("id") == i:
                if "error" in m: raise RuntimeError(m["error"])
                return m["result"]
            self.note(m)

    def note(self, m):
        k = m.get("method")
        if k == "Runtime.exceptionThrown": self.errors.append(m["params"]["exceptionDetails"].get("exception", {}).get("description", "?"))
        elif k == "Log.entryAdded" and m["params"]["entry"]["level"] == "error": self.errors.append(m["params"]["entry"]["text"] + " " + m["params"]["entry"].get("url", ""))
        elif k == "Runtime.consoleAPICalled" and m["params"]["type"] == "error": self.errors.append(" ".join(str(a.get("value", a.get("description"))) for a in m["params"]["args"]))

    def js(self, code):
        r = self.cmd("Runtime.evaluate", expression=code, awaitPromise=True, returnByValue=True)
        if "exceptionDetails" in r: raise RuntimeError(r["exceptionDetails"]["exception"].get("description"))
        return r["result"].get("value")

    def wait(self, cond, timeout=25, what=None):
        end = time.time() + timeout
        while time.time() < end:
            try:
                if self.js(f"!!({cond})"): return True
            except RuntimeError: pass
            time.sleep(.12)
        raise AssertionError(f"timed out: {what or cond}")

    def go(self, url): self.cmd("Page.navigate", url=url)
    def shot(self, path): pathlib.Path(path).write_bytes(base64.b64decode(self.cmd("Page.captureScreenshot", format="png")["data"]))
    def rect(self, sel):
        return self.js(f"(()=>{{const e={sel if sel.startswith('[...') else 'document.querySelector(' + json.dumps(sel) + ')'};if(!e)return null;const r=e.getBoundingClientRect();return [r.x+r.width/2,r.y+r.height/2]}})()")
    def tap(self, sel):
        x, y = sel if isinstance(sel, (tuple, list)) else self.rect(sel)
        self.touch("touchStart", [(x, y)]); self.touch("touchEnd", [])
    def touch(self, kind, pts): self.cmd("Input.dispatchTouchEvent", type=kind, touchPoints=[{"x": x, "y": y, "id": i} for i, (x, y) in enumerate(pts)])
    def text(self, t): return f"[...document.querySelectorAll('button')].find(b=>b.textContent.includes({json.dumps(t)}))"

    def close(self):
        try: self.cmd("Browser.close")
        except Exception: pass
        try: self.p.wait(8)
        except subprocess.TimeoutExpired: self.p.kill()
        shutil.rmtree(self.dir, ignore_errors=True)
