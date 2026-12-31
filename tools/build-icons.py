"""Joins assets/icons/*.svg into one sprite file used by the tablet and settings pages."""
import json, pathlib, re
root = pathlib.Path(__file__).resolve().parent.parent
out, names = [], []
for f in sorted((root / "assets/icons").glob("*.svg")):
    s = re.sub(r"<!--.*?-->", "", f.read_text("utf-8"), flags=re.S)
    inner = re.search(r"<svg[^>]*>(.*)</svg>", s, re.S).group(1)
    out.append(f'<symbol id="i-{f.stem}" viewBox="0 0 24 24">{" ".join(inner.split())}</symbol>'); names.append(f.stem)
d = root / "src/Nexus.Shared/wwwroot/shared"
(d / "icons.svg").write_text('<svg xmlns="http://www.w3.org/2000/svg" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round">' + "".join(out) + "</svg>", "utf-8")
(d / "icons.json").write_text(json.dumps(names), "utf-8")
print(len(names), "icons")
