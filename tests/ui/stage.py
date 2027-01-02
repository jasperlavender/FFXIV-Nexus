"""Starts a separate copy of Nexus (own settings, own ports) plus the simulator, for interface tests."""
import json, os, pathlib, re, shutil, subprocess, sys, tempfile, time, urllib.request, http.cookiejar

ROOT = pathlib.Path(__file__).resolve().parents[2]
HOST = ROOT / "src/Nexus.Host/bin/Release/net10.0-windows/win-x64/Nexus.exe"
PLUGIN = ROOT / "tests/Nexus.PluginStage/bin/Release/net10.0-windows/win-x64/NexusPluginStage.exe"
SIM = ROOT / "src/Nexus.Simulator/bin/Release/net10.0/NexusSimulator.dll"
PORT = 47810
# Names and maps read from the game, kept between runs. Building them takes seconds, which test_handover still covers.
WARM = pathlib.Path(tempfile.gettempdir()) / "nexus-test-cache"

class Stage:
    def __init__(self, data=None, simulator_allowed=True, port=PORT, warm=True):
        self.warm = warm; self.port, self.aport, self.url = port, port + 1, f"https://localhost:{port}"
        self.data = pathlib.Path(data or tempfile.mkdtemp(prefix="nexus-stage-")); self.data.mkdir(exist_ok=True)
        self.env = {**os.environ, "NEXUS_DATA": str(self.data), "NEXUS_PIPE": f"nexus-game-test-{port}"}
        cfg = self.data / "config.json"
        if not cfg.exists(): cfg.write_text(json.dumps({"schema": 1, "server": {"port": self.port, "adminPort": self.aport}, "allowSimulator": simulator_allowed, "pages": [], "deckReady": True, "checkForUpdates": False, "devices": []}))
        if warm and WARM.exists(): shutil.copytree(WARM, self.data / "cache", dirs_exist_ok=True, ignore=lambda d, n: [x for x in n if x[-1:].isdigit() and "." in x and not x.startswith("game-")])
        self.host = self.sim = None
        self.start()

    def start(self):
        (self.data / "admin-url.txt").unlink(missing_ok=True)
        self.host = subprocess.Popen([str(HOST), "--no-tray", "--print-admin-url"], env=self.env)
        for _ in range(300): # usually two seconds, longer on a busy PC
            if (self.data / "admin-url.txt").exists(): break
            if self.host.poll() is not None: raise RuntimeError(f"Nexus exited with {self.host.returncode}")
            time.sleep(.1)
        else: self.host.kill(); raise RuntimeError("Nexus didn't start within 30 seconds")
        time.sleep(.1)
        self.admin_url = (self.data / "admin-url.txt").read_text()

    def simulate(self, seconds=600, zone_every=600, hz=10):
        self.sim = subprocess.Popen([os.environ["DOTNET_ROOT"] + "/dotnet.exe", str(SIM), str(seconds), str(zone_every), str(hz)], env=self.env, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)

    def admin(self):
        """Signs in once and returns call(path, body=None)."""
        jar = urllib.request.build_opener(urllib.request.HTTPCookieProcessor(http.cookiejar.CookieJar()))
        jar.open(self.admin_url).read()
        def call(path, body=None):
            r = urllib.request.Request(f"http://127.0.0.1:{self.aport}{path}", data=None if body is None else json.dumps(body).encode(), headers={"Origin": f"http://127.0.0.1:{self.aport}", "content-type": "application/json"})
            b = jar.open(r).read()
            return json.loads(b) if b[:1] in (b"[", b"{") else b.decode()
        return call

    def stop_sim(self):
        if self.sim: self.sim.kill(); self.sim.wait(); self.sim = None
    def stop_host(self):
        subprocess.run([str(HOST), "--quit"], env=self.env)
        try: self.host.wait(12)
        except subprocess.TimeoutExpired: self.host.kill(); print("host had to be killed")
    def close(self, keep=False):
        self.stop_sim(); self.stop_host()
        for f in (self.data / "cache").glob("game-*/*") if self.warm else []:
            to = WARM / f.parent.name / f.name
            if to.exists() and f.suffix != ".json" or f.suffix == ".tmp": continue
            to.parent.mkdir(parents=True, exist_ok=True); part = to.with_name(f"{f.name}.{os.getpid()}"); shutil.copyfile(f, part)
            try: part.replace(to)
            except OSError: part.unlink(missing_ok=True) # another test is reading it
        if not keep: shutil.rmtree(self.data, ignore_errors=True)

def T(i, label, icon=None, color=None, **action): return {"id": f"t{i}", "label": label, "icon": icon, "color": color, "action": action}
DECK = [
    {"id": "p1", "name": "Main", "tiles": [
        T(1, "File Explorer", type="app", path=r"C:\Windows\explorer.exe", process="explorer"), T(2, "Notepad", type="app", path=r"C:\Windows\System32\notepad.exe"),
        T(3, "Previous", "skip-back", type="media", media="prev"), T(4, "Play / pause", "play", type="media", media="playpause"), T(5, "Next", "skip-forward", type="media", media="next"),
        T(6, "Mute sound", "volume-x", type="mute"), T(7, "Mute mic", "mic-off", type="mic"), T(8, "Live map", "map", "#24476b", type="view", view="map"),
        T(9, "Wiki", "globe", "#533a7a", type="url", url="https://ffxiv.consolegameswiki.com"), T(10, "More", "folder", "#6b5420", type="page", pageId="p2"),
        T(11, "Unused shortcut", "keyboard", type="hotkey", keys=["Ctrl", "Shift", "F24"])]},
    {"id": "p2", "name": "Second page", "tiles": [T(12, "Back", "undo-2", type="page", pageId="p1")]},
]

class PluginStage(Stage):
    """The plugin's own tablet server, with the simulator in place of the game. No PC app."""
    def __init__(self, data=None, simulator_allowed=True, port=PORT, warm=True):
        super().__init__(data, simulator_allowed, port, warm)
    def start(self):
        self.env["NEXUS_SIM_PIPE"] = f"nexus-sim-{self.port}"
        self.log = open(self.data / "plugin.log", "a")
        self.host = subprocess.Popen([str(PLUGIN)], env=self.env, stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=self.log, text=True, bufsize=1)
        for _ in range(100):
            if self.state()["serving"]: return
            time.sleep(.1)
        raise RuntimeError("the plugin stage never served")
    def say(self, command):
        self.host.stdin.write(command + "\n"); self.host.stdin.flush(); return self.host.stdout.readline().strip()
    def state(self): return json.loads(self.say("state"))
    def simulate(self, seconds=600, zone_every=600, hz=10):
        self.sim = subprocess.Popen([os.environ["DOTNET_ROOT"] + "/dotnet.exe", str(SIM), str(seconds), str(zone_every), str(hz)], env={**self.env, "NEXUS_PIPE": self.env["NEXUS_SIM_PIPE"]}, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    def admin(self):
        """Same calls the tests make on the settings page, answered by the plugin's own pairing."""
        def call(path, body=None):
            if path == "/api/pair": return {"code": {"code": self.say("code")}}
            if path == "/api/state": return {"game": {"connected": self.state()["zone"] is not None}}
            return {}
        return call
    def stop_host(self):
        try: self.host.stdin.write("quit\n"); self.host.stdin.flush(); self.host.wait(12)
        except (subprocess.TimeoutExpired, OSError): self.host.kill(); print("plugin stage had to be killed")
        self.log.close()

if os.environ.get("NEXUS_STAGE") == "plugin": Host, Stage = Stage, PluginStage
