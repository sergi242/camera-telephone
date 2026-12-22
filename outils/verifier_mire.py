"""Vérifie qu'une capture de la webcam montre la mire de faux_telephone.py à l'endroit."""
import sys
from PIL import Image
img = Image.open(sys.argv[1]).convert("RGB")
w, h = img.size
expected = {"haut-gauche rouge": (.15, .15, (255, 0, 0)), "haut-droite vert": (.85, .15, (0, 255, 0)),
            "bas-gauche bleu": (.15, .85, (0, 0, 255)), "bas-droite blanc": (.85, .85, (255, 255, 255))}
bad = 0
for name, (x, y, color) in expected.items():
    got = img.getpixel((int(w * x), int(h * y)))
    ok = all(abs(a - b) < 60 for a, b in zip(got, color)); bad += not ok
    print("OK   " if ok else "ECHEC", name, got)
print("taille", w, h)
sys.exit(bool(bad) or (w, h) != (1280, 720))
