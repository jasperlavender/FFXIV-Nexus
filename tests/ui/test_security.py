"""Tries things an intruder on the network, or a hostile web page, might try."""
import sys, json, ssl, http.client, pathlib, socket, subprocess, os, time
sys.path.insert(0, str(pathlib.Path(__file__).parent))
from stage import Stage, DECK
import websocket
_find = socket.getaddrinfo # Nexus listens on IPv4; trying IPv6 first costs Windows two seconds per connection
socket.getaddrinfo = lambda h, p, f=0, *a, **k: _find(h, p, socket.AF_INET, *a, **k)
PLUGIN = os.environ.get("NEXUS_STAGE") == "plugin" # the game plugin's own server, without any PC controls
st = Stage(port=47830, simulator_allowed=False); passed = 0
def ok(name, cond, info=""):
    global passed
    if not cond: raise AssertionError(f"{name}: {info}")
    passed += 1; print("ok  ", name)
trust = ssl.create_default_context(cafile=str(next((st.data / "certs").glob("*.crt"))))
def req(method, path, headers=None, body=None, host=None, port=47830, tls=True):
    c = http.client.HTTPSConnection("localhost", port, context=trust, timeout=8) if tls else http.client.HTTPConnection("127.0.0.1", port, timeout=8)
    h = {"Host": host or (f"localhost:{port}" if tls else f"127.0.0.1:{port}"), **(headers or {})}
    c.request(method, path, body=None if body is None else json.dumps(body), headers={**h, "content-type": "application/json"}); r = c.getresponse(); d = r.read(); return r, d
O = {"Origin": "https://localhost:47830"}
def ws(cookie=None, origin="https://localhost:47830"):
    try: return websocket.create_connection("wss://localhost:47830/ws", origin=origin, cookie=cookie, sslopt={"context": trust}, timeout=6)
    except websocket.WebSocketBadStatusException as e: return e.status_code
try:
    ok("certificate is valid for the private authority", req("GET", "/")[0].status == 200)
    for p in ("/api/maps", "/api/map/2", "/img/map/2", "/img/icon/60453", "/api/marks/492", "/api/log/vistas"): ok(f"unpaired is refused {p}", req("GET", p)[0].status == 401)
    ok("unpaired live link refused", ws() == 401); ok("made-up token refused", ws("__Host-nexus=" + "A" * 43) == 401)
    ok("wrong host name refused", req("GET", "/", host="evil.example")[0].status == 421)
    ok("pairing from another site refused", req("POST", "/api/pair", {"Origin": "https://evil.example"}, {"code": "1"})[0].status == 403)
    ok("pairing with no origin refused", req("POST", "/api/pair", body={"code": "1"})[0].status == 403)
    ok("no code active", json.loads(req("POST", "/api/pair", O, {"code": "123456"})[1])["reason"] == "NoCode")
    for p in ("/../config.json", "/..%2f..%2fNexus.dll", "/js/..%5c..%5cadmin%5cadmin.js", "/shared/../../Nexus.dll", "/admin.js"): ok(f"file escape refused {p}", req("GET", p)[0].status in (400, 404))
    # Without encryption there is only the set-up page and the public half of the certificate.
    def plain(path="/", method="GET", host="localhost:47830", headers=None):
        c = http.client.HTTPConnection("localhost", 47830, timeout=8); c.request(method, path, headers={"Host": host, **(headers or {})}); r = c.getresponse(); return r, r.read()
    r, page = plain(); ok("the set-up page opens without the certificate", r.status == 200 and b"Get the certificate" in page and b"https://localhost:47830/" in page, page[:200])
    r, crt = plain("/nexus-certificate.crt"); ok("and hands out this PC's certificate", r.status == 200 and r.getheader("content-type") == "application/x-x509-ca-cert" and crt == next((st.data / "certs").glob("*.crt")).read_bytes() and b"PRIVATE" not in crt)
    ok("Android gets it as a file", "attachment" in plain("/nexus-certificate.crt?save")[0].getheader("content-disposition"))
    for p in ("/api/me", "/api/pair", "/api/maps", "/ws", "/index.html", "/js/app.js", "/img/map/2", "/../certs/nexus-ca.key.dpapi", "/nexus-ca.key.dpapi", "/config.json"): ok(f"nothing else is answered unencrypted {p}", plain(p)[0].status == 404)
    ok("unencrypted pairing is refused", plain("/api/pair", "POST")[0].status == 405); ok("unencrypted page refuses other host names", plain(host="evil.example")[0].status == 421)
    ok("the unencrypted page sets no cookie", plain()[0].getheader("set-cookie") is None)
    c = socket.create_connection(("localhost", 47830), timeout=14); t0 = time.time(); c.sendall(b"GET / HTTP/1.1\r\nHost: loc")
    try: got = c.recv(100)
    except OSError: got = b""
    ok("a stalled unencrypted request is dropped", got == b"" and time.time() - t0 < 13, got); c.close()
    a = st.admin(); a("/api/deck", DECK); code = a("/api/pair", {})["code"]["code"]
    r, _ = req("POST", "/api/pair", O, {"code": code, "name": "Test"}); sc = r.getheader("set-cookie"); token = sc.split(";")[0]
    ok("cookie is locked down", all(k in sc.lower() for k in ("httponly", "secure", "samesite=strict", "path=/", "__host-")), sc)
    ok("page rules are strict", "default-src 'none'" in req("GET", "/")[0].getheader("content-security-policy"))
    ok("paired live link from another site refused", ws(token, "https://evil.example") == 403)
    s = ws(token); s.recv()
    def ask(m, n=[0]):
        n[0] += 1; s.send(json.dumps({**m, "rid": n[0]}))
        while True:
            d = json.loads(s.recv())
            if d.get("rid") == n[0]: return d
    ok("unknown button refused", not ask({"t": "act", "id": "nope"})["ok"]); ok("unknown window refused", not ask({"t": "focus", "id": "12345"})["ok"]); ok("unknown output refused", not ask({"t": "output", "id": "x"})["ok"])
    if PLUGIN:
        # The same tricks as below, but spelled out byte by byte, because this server reads requests itself.
        def raw(data, wait=3):
            c = trust.wrap_socket(socket.create_connection(("localhost", 47830), timeout=wait), server_hostname="localhost")
            try:
                c.sendall(data); got = b""
                while True:
                    part = c.recv(65536)
                    if not part: return got, True
                    got += part
            except TimeoutError: return got, False
            except (ConnectionError, ssl.SSLError): return got, True
            finally: c.close()
        H = b"Host: localhost:47830\r\n"
        def bad(name, data, *codes):
            got, closed = raw(data); code = int(got.split(b" ")[1]) if got else 0
            ok(name, closed and code in codes, (code, closed, got[:80]))
        bad("two lengths refused", b"POST /api/pair HTTP/1.1\r\n" + H + b"Content-Length: 2\r\nContent-Length: 40\r\n\r\n{}", 400)
        bad("chunked body refused", b"POST /api/pair HTTP/1.1\r\n" + H + b"Transfer-Encoding: chunked\r\n\r\n0\r\n\r\n", 400)
        bad("negative length refused", b"POST /api/pair HTTP/1.1\r\n" + H + b"Content-Length: -1\r\n\r\n", 400)
        bad("space before colon refused", b"GET / HTTP/1.1\r\n" + H + b"Origin : x\r\n\r\n", 400)
        bad("bare line ends refused", b"GET / HTTP/1.1\r\nHost: localhost:47830\nX: y\r\n\r\n", 400)
        bad("missing host refused", b"GET / HTTP/1.1\r\n\r\n", 400)
        bad("two hosts refused", b"GET / HTTP/1.1\r\n" + H + b"Host: evil.example\r\n\r\n", 400)
        bad("huge headers refused", b"GET / HTTP/1.1\r\n" + H + b"X: " + b"a" * 20000, 431, 0)
        bad("huge body refused", b"POST /api/pair HTTP/1.1\r\n" + H + b"Content-Length: 999999\r\n\r\n", 413)
        bad("other methods refused", b"DELETE / HTTP/1.1\r\n" + H + b"\r\n", 405)
        bad("full address in request refused", b"GET https://evil.example/ HTTP/1.1\r\n" + H + b"\r\n", 400)
        bad("live link needs a proper key", b"GET /ws HTTP/1.1\r\n" + H + b"Origin: https://localhost:47830\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Version: 13\r\nSec-WebSocket-Key: x\r\n\r\n", 400)
        got, _ = raw(b"GET /api/me HTTP/1.1\r\n" + H + b"\r\nGET /api/me HTTP/1.1\r\n" + H + b"Connection: close\r\n\r\n"); ok("two requests in a row each get an answer", got.count(b"HTTP/1.1 200") == 2, got[:200])
        with socket.create_connection(("localhost", 47830), timeout=3) as c:
            c.sendall(b"GET / HTTP/1.1\r\n" + H + b"\r\n")
            got = b""
            try:
                while part := c.recv(65536): got += part
            except ConnectionError: pass
        ok("unencrypted requests only get the set-up page", b"Set up this device" in got and b"set-cookie" not in got.lower(), got)
        t0 = time.time(); got, closed = raw(b"GET / HTTP/1.1\r\nHost: loc", 14); ok("a stalled request is dropped", closed and 5 < time.time() - t0 < 13, time.time() - t0)
        held = [socket.create_connection(("localhost", 47830)) for _ in range(80)]; time.sleep(.3)
        [c.close() for c in held]; time.sleep(.5); ok("still answers after a flood of connections", req("GET", "/")[0].status == 200)
        s = ws(token); s.recv()
    s.send(json.dumps({"t": "sub", "topics": ["deck", "secrets"]}))
    d = None if PLUGIN else json.loads(s.recv())
    if not PLUGIN: ok("tablet never receives program paths or keys", d["t"] == "deck" and "explorer.exe" not in json.dumps(d) and "F24" not in json.dumps(d))
    s.send(json.dumps({"t": "run", "path": "calc.exe"}))
    def ended(s):
        """True only if the server itself closed the connection."""
        end = time.time() + 5
        while time.time() < end:
            try: op = s.recv_data()[0]
            except (websocket.WebSocketConnectionClosedException, ConnectionError): return True
            except websocket.WebSocketTimeoutException: return False
            if op == 8: return True
        return False
    ok("unknown commands end the connection", ended(s))
    s = ws(token); s.recv(); s.send("x" * 20000); ok("oversized messages end the connection", ended(s))
    if PLUGIN: print(f"\n{passed} security checks passed (plugin)"); raise SystemExit
    # settings server
    A = dict(port=47831, tls=False)
    ok("settings need the tray key", req("GET", "/api/state", **A)[0].status == 401 and req("GET", "/", **A)[0].status == 401)
    ok("settings refuse a wrong key", req("GET", "/enter?k=" + "0" * 48, **A)[0].status == 403)
    ok("settings key works once", req("GET", "/enter?k=" + st.admin_url.split("k=")[1], **A)[0].status == 403)
    ok("settings refuse other host names", req("GET", "/", host="localhost:47831", **A)[0].status == 421)
    ok("settings refuse other sites", req("POST", "/api/pair", {"Origin": "http://evil.example"}, {}, **A)[0].status == 403)
    listen = subprocess.run(["netstat", "-ano", "-p", "TCP"], capture_output=True, text=True).stdout
    mine = [l.split()[1] for l in listen.splitlines() if l.split()[-1:] == [str(st.host.pid)] and "LISTENING" in l]
    ok("without a firewall rule only this PC can connect", mine and all(m.startswith("127.0.0.1:") for m in mine), mine)
    st.simulate(seconds=4); time.sleep(2.5); ok("simulator refused unless allowed", not a("/api/state")["game"]["connected"])
    ok("report has no personal name or code", os.environ["USERNAME"].lower() not in a("/api/report").lower() and code not in a("/api/report"))
    print(f"\n{passed} security checks passed")
except AssertionError as e: print("FAILED", e); failed = True
finally: st.close()
if "failed" in globals(): sys.exit(1)
