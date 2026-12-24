"""Zeichnet die beiden Symbole (Chip, grün und grau). Braucht Pillow.
Aufruf im Projektordner: python werkzeug/symbol-zeichnen.py [Vorschau.png]"""
import io, struct, sys
from PIL import Image, ImageDraw

GROESSEN = [16, 20, 24, 28, 32, 40, 48, 64]
FARBEN = {"laeuft": ((46, 160, 67), (255, 255, 255)), "steht": ((128, 128, 128), (225, 225, 225))}
FEIN = 16

def zeichnen(g, farbe, kern):
    bild = Image.new("RGBA", (g * FEIN, g * FEIN))
    s = ImageDraw.Draw(bild)
    def kasten(x0, y0, x1, y1, f, r=0):  # Angaben in ganzen Bildpunkten, damit kleine Größen scharf bleiben
        s.rounded_rectangle([x0 * FEIN, y0 * FEIN, x1 * FEIN - 1, y1 * FEIN - 1], r * FEIN, fill=f)
    rand, stift = max(2, round(g * 0.15)), 2 * max(1, round(g * 0.045))  # gerade, sonst sitzt das mittlere Beinchen schief
    # Je drei Beinchen pro Seite, symmetrisch um die Mitte
    abstand = max(stift + 2, round(g * 0.22))
    mitte = (g - stift) // 2
    for versatz in (-abstand, 0, abstand):
        a = mitte + versatz
        b = a + stift
        kasten(a, 0, b, g, farbe); kasten(0, a, g, b, farbe)
    kasten(rand, rand, g - rand, g - rand, farbe, g * 0.09)
    innen = rand + max(2, round(g * 0.17))
    kasten(innen, innen, g - innen, g - innen, kern, g * 0.04)
    return bild.resize((g, g), Image.BOX)

def ico(pfad, bilder):
    daten = []
    for b in bilder:
        p = io.BytesIO(); b.save(p, "PNG"); daten.append(p.getvalue())
    ort = 6 + 16 * len(bilder)
    with open(pfad, "wb") as f:
        f.write(struct.pack("<HHH", 0, 1, len(bilder)))
        for b, d in zip(bilder, daten):
            f.write(struct.pack("<BBBBHHII", b.width, b.height, 0, 0, 1, 32, len(d), ort)); ort += len(d)
        for d in daten: f.write(d)

alle = {}
for name, (farbe, kern) in FARBEN.items():
    alle[name] = [zeichnen(g, farbe, kern) for g in GROESSEN]
    ico(f"src/HwBridge/Symbole/{name}.ico", alle[name])

if len(sys.argv) > 1:
    v = Image.new("RGB", (1000, 640), (32, 32, 32))
    ImageDraw.Draw(v).rectangle([0, 320, 1000, 640], fill=(243, 243, 243))
    for zeile, grund in enumerate((0, 320)):
        for spalte, name in enumerate(alle):
            x = 20 + spalte * 500
            for b in alle[name][:5]:
                v.paste(b, (x, grund + 20), b); x += b.width + 14
            x = 20 + spalte * 500
            for i in (0, 2, 4):
                gross = alle[name][i].resize((144, 144), Image.NEAREST)
                v.paste(gross, (x, grund + 100), gross); x += 158
    v.save(sys.argv[1])
