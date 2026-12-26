# Edamichi のアイコン: 青い角丸の正方形に、1 本の道が 2 つに分かれる形 (片方の行き先 = 今いるブランチを黄色で)
from PIL import Image, ImageDraw
import sys

N = 1024
BG = (47, 95, 167, 255)
WHITE = (255, 255, 255, 255)
YELLOW = (255, 211, 107, 255)

def bez(p0, p1, p2, p3, n=400):
    for i in range(n + 1):
        t = i / n
        a = (1 - t) ** 3; b = 3 * (1 - t) ** 2 * t; c = 3 * (1 - t) * t * t; d = t ** 3
        yield (a * p0[0] + b * p1[0] + c * p2[0] + d * p3[0], a * p0[1] + b * p1[1] + c * p2[1] + d * p3[1])

def stroke(dr, pts, w, col):
    r = w / 2
    for x, y in pts:
        dr.ellipse((x - r, y - r, x + r, y + r), fill=col)

def dot(dr, c, r, fill, ring=None, ring_w=0):
    x, y = c
    if ring:
        dr.ellipse((x - r - ring_w, y - r - ring_w, x + r + ring_w, y + r + ring_w), fill=ring)
    dr.ellipse((x - r, y - r, x + r, y + r), fill=fill)

img = Image.new('RGBA', (N, N), (0, 0, 0, 0))
dr = ImageDraw.Draw(img)
dr.rounded_rectangle((0, 0, N - 1, N - 1), radius=230, fill=BG)

W = 74
fork = (512, 590)
left_end = (300, 230)
right_end = (724, 230)
# 幹 (下から分かれ道まで)
stroke(dr, bez((512, 850), (512, 780), (512, 680), fork), W, WHITE)
# 左右の道
stroke(dr, bez(fork, (512, 450), left_end[0:1] + (430,), left_end), W, WHITE)
stroke(dr, bez(fork, (512, 450), right_end[0:1] + (430,), right_end), W, WHITE)
# コミットの点
dot(dr, fork, 62, WHITE)
dot(dr, fork, 32, BG)
dot(dr, (512, 820), 62, WHITE)
dot(dr, (512, 820), 32, BG)
dot(dr, left_end, 74, YELLOW)
dot(dr, right_end, 62, WHITE)
dot(dr, right_end, 34, BG)

# 使い方: python tools/icon/make-icon.py src/Edamichi/Assets/Edamichi  (→ .ico / .icns / .png / -512.png)
out = sys.argv[1]
big = img
big.resize((256, 256), Image.LANCZOS).save(out + '.png')
sizes = [(16, 16), (20, 20), (24, 24), (32, 32), (40, 40), (48, 48), (64, 64), (128, 128), (256, 256)]
big.save(out + '.ico', sizes=sizes)
# macOS のアイコンは、まわりに余白を取る (1024 の中に 824)
mac = Image.new('RGBA', (N, N), (0, 0, 0, 0))
mac.paste(big.resize((824, 824), Image.LANCZOS), (100, 100))
mac.save(out + '.icns')
big.resize((512, 512), Image.LANCZOS).save(out + '-512.png')
print('ok')
