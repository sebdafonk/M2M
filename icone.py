"""Dessine M2M.ico : grille de pads 5 x 5, allumés en forme de M. Demande Pillow."""
import io
import struct
import sys
from PIL import Image, ImageDraw, ImageFilter

M = {(0, r) for r in range(5)} | {(4, r) for r in range(5)} | {(1, 1), (3, 1), (2, 2)}
A, B = (255, 176, 32), (240, 62, 84)          # orange vers rouge, de gauche à droite


def mix(a, b, t): return tuple(round(x + (y - x) * t) for x, y in zip(a, b))


def draw(n):
    pad, gap = {16: (2, 1), 20: (3, 1), 24: (3, 1), 32: (4, 2), 40: (5, 2), 48: (6, 3), 64: (9, 3), 128: (18, 6), 256: (36, 11)}[n]
    k = 8; o = (n - 5 * pad - 4 * gap) // 2     # pads calés sur les pixels, donc nets en petite taille
    im = Image.new('RGBA', (n * k, n * k)); d = ImageDraw.Draw(im)
    d.rounded_rectangle((0, 0, n * k - 1, n * k - 1), n * k * .18, fill=(30, 32, 40, 255))
    glow = Image.new('RGBA', im.size); g = ImageDraw.Draw(glow); top = Image.new('RGBA', im.size); t = ImageDraw.Draw(top)
    for c in range(5):
        for r in range(5):
            x, y = (o + c * (pad + gap)) * k, (o + r * (pad + gap)) * k; box = (x, y, x + pad * k - 1, y + pad * k - 1)
            rad = pad * k * .2 if n >= 32 else 0; on = (c, r) in M; col = mix(A, B, c / 4) if on else (66, 70, 84)
            t.rounded_rectangle(box, rad, fill=col + (255,))
            if on and n >= 48: g.rounded_rectangle(box, rad, fill=col + (150,))
    if n >= 48: im.alpha_composite(glow.filter(ImageFilter.GaussianBlur(gap * k * .7)))
    im.alpha_composite(top)
    return im.resize((n, n), Image.BOX)


sizes = [16, 20, 24, 32, 40, 48, 64, 128, 256]; ims = [draw(n) for n in sizes]
data, head, off = [], b'', 6 + 16 * len(sizes)
for n, im in zip(sizes, ims):
    if n == 256:
        b = io.BytesIO(); im.save(b, 'PNG'); b = b.getvalue()
    else:                                       # BMP 32 bits : lu aussi par WinForms
        px = im.transpose(Image.FLIP_TOP_BOTTOM).tobytes('raw', 'BGRA')
        b = struct.pack('<IiiHHIIiiII', 40, n, n * 2, 1, 32, 0, len(px), 0, 0, 0, 0) + px + bytes((n + 31) // 32 * 4 * n)
    head += struct.pack('<BBBBHHII', n % 256, n % 256, 0, 0, 1, 32, len(b), off); off += len(b); data.append(b)
open('M2M.ico', 'wb').write(struct.pack('<HHH', 0, 1, len(sizes)) + head + b''.join(data))
if len(sys.argv) > 1:
    p = Image.new('RGB', (640, 300), (235, 235, 235)); p.paste(ims[-1], (10, 20), ims[-1]); x = 280
    for i in (6, 5, 3, 2, 0): p.paste(ims[i], (x, 20), ims[i]); x += sizes[i] + 12
    z = ims[0].resize((128, 128), Image.NEAREST); p.paste(z, (290, 120), z); z = ims[3].resize((128, 128), Image.NEAREST); p.paste(z, (440, 120), z); p.save(sys.argv[1])
