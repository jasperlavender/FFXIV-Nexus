"""A relay between the test browser and Nexus that can lose connections the way a sleeping tablet does: silently."""
import socket, threading

class Relay:
    def __init__(self, port, to):
        self.to = to; self.open = []; self.silent = False; self.gate = threading.Lock()
        self.s = socket.create_server(("127.0.0.1", port)); threading.Thread(target=self._accept, daemon=True).start()
    def _accept(self):
        while True:
            try: c, _ = self.s.accept()
            except OSError: return
            pair = {"dead": self.silent, "ends": [c]}
            with self.gate: self.open.append(pair)
            if pair["dead"]: continue # accepted, but never answered
            try: u = socket.create_connection(("127.0.0.1", self.to), 3)
            except OSError: c.close(); continue
            u.settimeout(None); pair["ends"].append(u)
            for a, b in ((c, u), (u, c)): threading.Thread(target=self._pump, args=(pair, a, b), daemon=True).start()
    def _pump(self, pair, a, b):
        try:
            while d := a.recv(65536):
                if not pair["dead"]: b.sendall(d)
        except OSError: pass
        if not pair["dead"]:
            for x in (a, b):
                try: x.close()
                except OSError: pass
    def lose(self, silent=False):
        """Every open connection stops carrying data without being closed. With silent, new ones don't get through either."""
        self.silent = silent
        with self.gate:
            for p in self.open: p["dead"] = True
    def restore(self): self.silent = False # what was lost stays lost; only new connections work
    def close(self):
        self.s.close()
        for p in self.open:
            for x in p["ends"]:
                try: x.close()
                except OSError: pass
