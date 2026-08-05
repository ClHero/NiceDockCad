from PIL import Image, ImageDraw

SIZE = 400
# 深夜模式底色（与 SkinDefinition 中 BackgroundColor 一致）
BASE = (0x1E, 0x22, 0x2A, 0xFF)
# 略亮的背景高光色
HIGHLIGHT = (0x2E, 0x33, 0x3E, 0xFF)
# 图标横条：浅灰蓝，保证在深色底上有足够对比度
BAR = (0xA0, 0xA8, 0xB8, 0xFF)
BAR_SHADOW = (0x00, 0x00, 0x00, 0x40)

img = Image.new("RGBA", (SIZE, SIZE), (0, 0, 0, 0))
draw = ImageDraw.Draw(img)

# 圆角半径与现有 logo 保持一致
CORNER = int(SIZE * 0.22)

# 1) 绘制圆角方形底色，带轻微渐变
base_layer = Image.new("RGBA", (SIZE, SIZE), BASE)
grad_layer = Image.new("RGBA", (SIZE, SIZE))
grad_draw = ImageDraw.Draw(grad_layer)
for y in range(SIZE):
    for x in range(SIZE):
        # 从左上角到右下角的淡入淡出
        t = (x + y) / (2 * SIZE)
        r = int(HIGHLIGHT[0] * (1 - t) + BASE[0] * t)
        g = int(HIGHLIGHT[1] * (1 - t) + BASE[1] * t)
        b = int(HIGHLIGHT[2] * (1 - t) + BASE[2] * t)
        grad_draw.point((x, y), fill=(r, g, b, 0xFF))

# 用圆角蒙版裁剪渐变
mask = Image.new("L", (SIZE, SIZE), 0)
mask_draw = ImageDraw.Draw(mask)
mask_draw.rounded_rectangle((0, 0, SIZE, SIZE), radius=CORNER, fill=255)
base_grad = Image.composite(grad_layer, base_layer, mask)
img.paste(base_grad, (0, 0), mask)

# 2) 绘制三层圆角横条（宽度递增，与现有 logo 风格一致）
bar_height = int(SIZE * 0.11)
bar_radius = bar_height // 2
bar_specs = [
    (0.35, 0.28),  # 宽度比例，中心 Y 比例
    (0.50, 0.46),
    (0.65, 0.64),
]

for w_ratio, y_ratio in bar_specs:
    bar_w = int(SIZE * w_ratio)
    bar_x = (SIZE - bar_w) // 2
    bar_y = int(SIZE * y_ratio)

    # 微阴影（向下偏移 2px）
    shadow_rect = (bar_x, bar_y + 2, bar_x + bar_w, bar_y + bar_height + 2)
    draw.rounded_rectangle(shadow_rect, radius=bar_radius, fill=BAR_SHADOW)

    # 横条主体
    bar_rect = (bar_x, bar_y, bar_x + bar_w, bar_y + bar_height)
    draw.rounded_rectangle(bar_rect, radius=bar_radius, fill=BAR)

out_path = r"C:\AppCrt\NiceDockCad\NiceDockCad\Resources\Main\logo_midnight.png"
img.save(out_path, "PNG")
print(f"Saved {out_path}")
