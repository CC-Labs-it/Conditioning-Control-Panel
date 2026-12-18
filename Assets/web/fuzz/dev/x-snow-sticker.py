"""The second Christmas sticker (x_snow): a snow shovel stuck in a heap of snow, in the clip art's look (ink outline,
flat fills), cut out like x_antler (white die-cut edge, soft grey offset shadow). Drawn at 4x, saved 256x256 webp."""
import sys
from PIL import Image, ImageDraw, ImageFilter

S = 4
W = 256 * S
INK = (40, 35, 43, 255)
SNOW = (252, 252, 255, 255)
SHADE = (204, 222, 242, 255)
WOOD = (196, 154, 108, 255)
WOOD_D = (160, 118, 76, 255)
BLADE = (226, 71, 63, 255)
BLADE_D = (176, 52, 48, 255)
LW = 7 * S // 2


def P(pts):
    return [(x * S, y * S) for x, y in pts]


art = Image.new('RGBA', (W, W), (0, 0, 0, 0))
d = ImageDraw.Draw(art)

# the shovel, leaning right: handle from the grip down into the heap
# grip (a D handle)
d.rounded_rectangle(P([(146, 22), (184, 48)]), radius=10 * S, fill=WOOD, outline=INK, width=LW)
d.rounded_rectangle(P([(155, 31), (175, 39)]), radius=4 * S, fill=(0, 0, 0, 0), outline=INK, width=LW // 2 + 2)
# shaft
shaft = P([(158, 46), (171, 48), (128, 148), (116, 145)])
d.polygon(shaft, fill=WOOD, outline=INK)
d.line(P([(158, 46), (116, 145)]), fill=INK, width=LW)
d.line(P([(171, 48), (128, 148)]), fill=INK, width=LW)
d.line(P([(161, 62), (131, 132)]), fill=WOOD_D, width=3 * S)
# blade, half in the snow (the heap is drawn over its lower part)
blade = P([(92, 136), (150, 152), (144, 210), (80, 192)])
d.polygon(blade, fill=BLADE)
d.line(blade + [blade[0]], fill=INK, width=LW, joint='curve')
d.line(P([(99, 150), (142, 162)]), fill=BLADE_D, width=4 * S)

# the heap of snow: overlapping lumps, shaded underneath, drawn over the blade's foot
lumps = [(58, 206, 34), (104, 198, 30), (152, 204, 32), (196, 210, 26)]
shade = Image.new('RGBA', (W, W), (0, 0, 0, 0))
sd = ImageDraw.Draw(shade)
base = P([(24, 214), (232, 214)])
# outline pass
for cx, cy, r in lumps:
    d.ellipse(P([(cx - r, cy - r * 0.62), (cx + r, cy + r * 0.62)]), fill=INK)
d.rectangle(P([(28, 210), (226, 226)]), fill=INK)
for cx, cy, r in lumps:
    rr = r - 3.4
    d.ellipse(P([(cx - rr, cy - rr * 0.62 + 0.4), (cx + rr, cy + rr * 0.62)]), fill=SNOW)
d.rectangle(P([(31.5, 203), (222.5, 222.5)]), fill=SNOW)
# blue shade along the bottom and under each lump
d.rectangle(P([(31.5, 215), (222.5, 222.5)]), fill=SHADE)
# a few loose flakes above
for x, y, r in []:
    d.ellipse(P([(x - r, y - r), (x + r, y + r)]), fill=SNOW, outline=INK, width=S * 2)

# die-cut: a white edge around everything, then a soft grey offset shadow
alpha = art.split()[3].point(lambda a: 255 if a > 8 else 0)
edge = alpha.filter(ImageFilter.MaxFilter(9 * S + 1 if (9 * S) % 2 == 0 else 9 * S))
cut = Image.new('RGBA', (W, W), (0, 0, 0, 0))
shadow = Image.new('RGBA', (W, W), (0, 0, 0, 0))
shadow.paste((201, 201, 201, 255), (3 * S, 4 * S), edge)
shadow = shadow.filter(ImageFilter.GaussianBlur(2 * S))
cut.alpha_composite(shadow)
white = Image.new('RGBA', (W, W), (0, 0, 0, 0))
white.paste((255, 255, 255, 255), (0, 0), edge)
cut.alpha_composite(white)
cut.alpha_composite(art)
out = cut.resize((256, 256), Image.Resampling.LANCZOS)
out.save(sys.argv[1], 'WEBP', quality=88, method=6)
bg = Image.new('RGBA', (256, 256), (255, 255, 255, 255))
bg.alpha_composite(out)
bg.convert('RGB').save(sys.argv[2])
