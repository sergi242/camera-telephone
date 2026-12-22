"""Dessine les icônes des trois applications (relancer seulement si le dessin change)."""
from pathlib import Path
from PIL import Image, ImageDraw

ROOT = Path(__file__).resolve().parent.parent
S = 1024

def draw(background):
    img = Image.new("RGBA", (S, S), (37, 99, 235, 255) if background else (0, 0, 0, 0))
    d = ImageDraw.Draw(img)
    d.rounded_rectangle((332, 212, 692, 812), 64, fill="white")
    d.ellipse((392, 392, 632, 632), fill=(22, 26, 33))
    d.ellipse((452, 452, 572, 572), fill=(96, 165, 250))
    d.ellipse((486, 278, 538, 330), fill=(220, 38, 38))
    return img

full, front = draw(True), draw(False)
rounded = Image.new("L", (S, S), 0)
ImageDraw.Draw(rounded).rounded_rectangle((0, 0, S - 1, S - 1), 200, fill=255)
win = full.copy(); win.putalpha(rounded)
win.save(ROOT / "windows/CameraTelephone/app.ico", sizes=[(n, n) for n in (16, 24, 32, 48, 64, 256)])
res = ROOT / "android/app/src/main/res"
win.resize((192, 192), Image.Resampling.LANCZOS).save(res / "mipmap-xxxhdpi/ic_launcher.png")
front.resize((432, 432), Image.Resampling.LANCZOS).save(res / "mipmap-xxxhdpi/ic_launcher_front.png")
icon = ROOT / "ios/Assets.xcassets/AppIcon.appiconset"
icon.mkdir(parents=True, exist_ok=True)
full.convert("RGB").save(icon / "icone.png")
full.convert("RGB").save(ROOT / "ios/icone.png")
(icon / "Contents.json").write_text('{"images":[{"filename":"icone.png","idiom":"universal","platform":"ios","size":"1024x1024"}],"info":{"author":"xcode","version":1}}')
(ROOT / "ios/Assets.xcassets/Contents.json").write_text('{"info":{"author":"xcode","version":1}}')
