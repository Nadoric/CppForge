# 生成简约代码符号应用图标 (app.png / app.ico)
from PIL import Image, ImageDraw
import os

S = 1024
out = os.path.join(os.path.dirname(__file__), "..", "src", "CppForge", "Assets")
img = Image.new("RGBA", (S, S), (0, 0, 0, 0))
mask = Image.new("L", (S, S), 0)
ImageDraw.Draw(mask).rounded_rectangle((40, 40, S - 40, S - 40), radius=220, fill=255)
background = Image.new("RGBA", (S, S), (24, 32, 48, 255))
img.paste(background, (0, 0), mask)

d = ImageDraw.Draw(img)
light = (226, 238, 248, 255)
accent = (56, 189, 248, 255)
stroke = 58

for points, color in [
    ([(360, 370), (230, 512), (360, 654)], light),
    ([(664, 370), (794, 512), (664, 654)], light),
    ([(586, 340), (438, 684)], accent),
]:
    d.line(points, fill=color, width=stroke, joint="curve")
    radius = stroke // 2
    for x, y in points:
        d.ellipse((x - radius, y - radius, x + radius, y + radius), fill=color)

png = img.resize((256, 256), Image.Resampling.LANCZOS)
png.save(os.path.join(out, "app.png"))
img.save(os.path.join(out, "app.ico"), sizes=[(16, 16), (24, 24), (32, 32), (48, 48), (64, 64), (128, 128), (256, 256)])
print("ok")
