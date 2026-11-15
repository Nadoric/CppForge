# 生成 铸码 C++ 应用图标 (app.png / app.ico)
from PIL import Image, ImageDraw, ImageFont, ImageFilter
import math, os
S = 1024
out = os.path.join(os.path.dirname(__file__), "..", "src", "CppForge", "Assets")
img = Image.new("RGBA", (S, S), (0, 0, 0, 0))
# 渐变底色：深靛蓝 -> 熔炉橙
grad = Image.new("RGBA", (S, S))
gp = grad.load()
for y in range(S):
    for x in range(S):
        t = (x * 0.35 + y * 0.65) / S
        c1, c2 = (30, 27, 75), (232, 93, 36)
        k = max(0, min(1, (t - 0.25) / 0.75)) ** 1.6
        gp[x, y] = tuple(int(c1[i] + (c2[i] - c1[i]) * k) for i in range(3)) + (255,)
mask = Image.new("L", (S, S), 0)
ImageDraw.Draw(mask).rounded_rectangle((40, 40, S - 40, S - 40), radius=220, fill=255)
img.paste(grad, (0, 0), mask)
d = ImageDraw.Draw(img)
# 内描边
d.rounded_rectangle((40, 40, S - 40, S - 40), radius=220, outline=(255, 190, 120, 110), width=10)
# 砧台
anvil = [(250, 700), (774, 700), (774, 742), (700, 742), (640, 800), (700, 860), (324, 860), (384, 800), (324, 742), (250, 742)]
d.polygon(anvil, fill=(20, 18, 44, 235))
# 火花
for ang, ln in [(-60, 120), (-35, 90), (-85, 100), (-115, 80), (-140, 95)]:
    a = math.radians(ang)
    x0, y0 = 512, 640
    d.line((x0 + math.cos(a) * 40, y0 + math.sin(a) * 40, x0 + math.cos(a) * (40 + ln), y0 + math.sin(a) * (40 + ln)), fill=(255, 214, 120, 255), width=14)
font = ImageFont.truetype("/usr/share/fonts/truetype/dejavu/DejaVuSans-Bold.ttf", 330)
txt = "C++"
bb = d.textbbox((0, 0), txt, font=font)
w, h = bb[2] - bb[0], bb[3] - bb[1]
pos = ((S - w) // 2 - bb[0], 200 - bb[1])
glow = Image.new("RGBA", (S, S), (0, 0, 0, 0))
ImageDraw.Draw(glow).text(pos, txt, font=font, fill=(255, 150, 60, 200))
glow = glow.filter(ImageFilter.GaussianBlur(18))
img = Image.alpha_composite(img, glow)
ImageDraw.Draw(img).text(pos, txt, font=font, fill=(255, 248, 235, 255))
png = img.resize((256, 256), Image.LANCZOS)
png.save(os.path.join(out, "app.png"))
img.save(os.path.join(out, "app.ico"), sizes=[(16, 16), (24, 24), (32, 32), (48, 48), (64, 64), (128, 128), (256, 256)])
print("ok")
