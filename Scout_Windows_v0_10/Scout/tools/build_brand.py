"""Render Scout's approved vector mascot to transparent PNG/Windows ICO assets."""
from pathlib import Path
import io
import cairosvg
from PIL import Image

ROOT = Path(__file__).resolve().parents[1] / "src" / "Scout.App" / "Assets"
BODY = "M128 12 C142 12 148 54 168 80 C186 100 210 104 236 117 C252 126 252 132 236 141 C210 154 186 158 168 178 C148 204 142 244 128 244 C114 244 108 202 88 178 C70 158 50 154 24 141 C8 132 8 126 24 117 C50 104 70 100 88 80 C108 54 114 12 128 12 Z"
COLORS = {"ShellCyan":"#429CFF", "ShellViolet":"#8C79FF", "Cyan":"#46D9EE", "Violet":"#B98AFF", "Amber":"#FFC05A", "Coral":"#FF887E"}

def main():
    folder = ROOT / "Brand"
    folder.mkdir(exist_ok=True)
    for name, color in COLORS.items():
        svg = f'<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 256 256"><path fill="{color}" d="{BODY}"/><g fill="#172333"><rect x="101" y="106" width="17" height="42" rx="8.5"/><rect x="138" y="106" width="17" height="42" rx="8.5"/></g></svg>'
        (folder / f"Scout-{name}.svg").write_text(svg)
        png = cairosvg.svg2png(bytestring=svg.encode(),output_width=512,output_height=512)
        (folder / f"Scout-{name}.png").write_bytes(png)
        image = Image.open(io.BytesIO(png))
        image.save(folder / f"Scout-{name}.ico", sizes=[(s,s) for s in (16,20,24,32,40,48,64,128,256)])
    (ROOT / "scout.svg").write_bytes((folder / "Scout-ShellCyan.svg").read_bytes())
    (ROOT / "scout.png").write_bytes((folder / "Scout-ShellCyan.png").read_bytes())
    (ROOT / "scout.ico").write_bytes((folder / "Scout-ShellCyan.ico").read_bytes())

if __name__ == "__main__":
    main()
