#!/usr/bin/env python3
# -*- coding: utf-8 -*-
import sys
"""
皮肤派生配色验证脚本
--------------------------------------------------
验证 SkinThemeManager 的派生算法（SkinThemeManager.ApplyShellPalette / ShellSurfaceFrom / TextOn / Mix）
对内置 4 款皮肤产出：
  1. 对话框底色之间是否有明显色差（用户能看出"跟着变"）
  2. 文字色在底色上的 WCAG 对比度是否 >= 4.5:1（正文标准）

与 C# 实现的对应关系：
  Luminance(c)  = (0.299R + 0.587G + 0.114B) / 255          # Rec.601 感知亮度
  Mix(a,b,t)    = a + (b-a)*t                               # 线性混合
  TextOn(bg)    = Luminance(bg) > 0.55 ? #161A20 : #F2F5F9
  ShellSurface  = Luminance(skin) >= 0.55 ? Mix(skin,White,0.12)
                                         : Mix(skin,Mix(#1A1F26,White,0.10),0.22)
  DockBase      = 深色主题 ? skin.DarkBackgroundColor : skin.BackgroundColor
"""

def srgb_to_linear(c):
    c = c / 255.0
    return c / 12.92 if c <= 0.03928 else ((c + 0.055) / 1.055) ** 2.4


def relative_luminance(rgb):
    """WCAG 相对亮度（与 Rec.601 感知亮度不同，用于对比度计算）"""
    r, g, b = rgb
    return 0.2126 * srgb_to_linear(r) + 0.7152 * srgb_to_linear(g) + 0.0722 * srgb_to_linear(b)


def contrast(c1, c2):
    """WCAG 对比度"""
    l1, l2 = relative_luminance(c1), relative_luminance(c2)
    lighter, darker = max(l1, l2), min(l1, l2)
    return (lighter + 0.05) / (darker + 0.05)


def hex2rgb(h):
    h = h.lstrip('#')
    return tuple(int(h[i:i + 2], 16) for i in (0, 2, 4))


def rgb2hex(rgb):
    return '#%02X%02X%02X' % tuple(int(round(v)) for v in rgb)


# ---------- C# 派生算法的 Python 复刻 ----------
def luminance(rgb):
    r, g, b = rgb
    return (0.299 * r + 0.587 * g + 0.114 * b) / 255.0


def mix(a, b, t):
    t = max(0.0, min(1.0, t))
    return tuple(a[i] + (b[i] - a[i]) * t for i in range(3))


def text_on(bg):
    return hex2rgb('161A20') if luminance(bg) > 0.55 else hex2rgb('F2F5F9')


def shell_surface(skin):
    if luminance(skin) >= 0.55:
        return mix(skin, (255, 255, 255), 0.12)
    # 深色分支：保留 78% 皮肤色相，仅向（比 DarkSkinBase 略亮的）深灰微调 22%
    return mix(skin, mix(hex2rgb('1A1F26'), (255, 255, 255), 0.10), 0.22)


def derive(skin_rgb):
    """完整派生：返回外壳派生色字典"""
    surface = shell_surface(skin_rgb)
    text = text_on(surface)
    light_surface = luminance(text) < 0.5
    return {
        'Surface.Dialog': surface,
        'Surface.Base': surface,
        'Surface.Raised': mix(surface, (255, 255, 255), 0.05),
        'Surface.Sunken': mix(surface, (0, 0, 0), 0.04 if light_surface else 0.12),
        'Text.Primary': text,
        'Text.Secondary': mix(surface, text, 0.80),
        'Text.Tertiary': mix(surface, text, 0.68),
        'Border.Default': mix(surface, text, 0.30),
        'Border.Subtle': mix(surface, text, 0.16),
        'Border.Strong': mix(surface, text, 0.55),
    }


# ---------- 内置皮肤 ----------
SKINS = {
    'default 默认': 'C5DCEF',
    'cream_honey 奶油蜜糖': 'F5E3CD',
    'logo_cyan 薄荷黑巧': 'CCDCC9',
    'logo_lavender 薰衣草日出': 'E2C8E2',
    # 额外验证：用户自定义深色（走深色分支）
    '(自定义深蓝)': '1E3A5F',
    '(自定义深棕)': '3B2A26',
}

# ---------- 内置皮肤的深色变体（跟随系统 → 深色主题时启用） ----------
DARK_VARIANTS = {
    'default 默认': '1E2C3C',
    'cream_honey 奶油蜜糖': '33291D',
    'logo_cyan 薄荷黑巧': '243026',
    'logo_lavender 薰衣草日出': '2E2434',
}

print('=' * 94)
print('皮肤派生配色验证 —— 外壳底色差异 + WCAG 对比度')
print('=' * 94)

derived = {}
for name, hexv in SKINS.items():
    skin = hex2rgb(hexv)
    p = derive(skin)
    derived[name] = p
    surface = p['Surface.Dialog']
    text = p['Text.Primary']
    c_primary = contrast(surface, text)
    c_secondary = contrast(surface, p['Text.Secondary'])
    c_tertiary = contrast(surface, p['Text.Tertiary'])
    c_border = contrast(surface, p['Border.Default'])
    c_strong = contrast(surface, p['Border.Strong'])

    print(f'\n■ {name}')
    print(f'  皮肤色 Skin.Base   {rgb2hex(skin)}   (luminance {luminance(skin):.3f})')
    print(f'  外壳底色 Surface   {rgb2hex(surface)}   (luminance {luminance(surface):.3f})')
    print(f'  主文字 Text.Primary {rgb2hex(text)}')
    print(f'  对比度  主文字 {c_primary:5.2f}:1   次级 {c_secondary:5.2f}:1   '
          f'三级 {c_tertiary:5.2f}:1')
    print(f'          描边 Default {c_border:4.2f}:1   Strong {c_strong:4.2f}:1'
          f'   (Strong 需 >= 3.0 满足 WCAG 1.4.11)')

    flags = []
    if c_primary < 4.5:
        flags.append('★主文字未达 4.5:1')
    if c_secondary < 4.5:
        flags.append('次级文字未达 4.5:1')
    if c_tertiary < 4.5:
        flags.append('三级文字未达 4.5:1')
    if c_strong < 3.0:
        flags.append('★Strong 描边未达 3:1')
    if flags:
        print('  ⚠ ' + '  '.join(flags))
    else:
        print('  ✓ 全部达标')

# ---------- 皮肤之间的色差 ----------
print('\n' + '=' * 94)
print('外壳底色两两色差（判断是否"看得出变化"）')
print('  参考：欧氏距离 < 10 基本看不出；10~30 细微；> 30 明显')
print('=' * 94)

names = list(SKINS.keys())
print('\n%-22s' % '', end='')
for n in names:
    print('%-14s' % n.split()[0][:13], end='')
print()
for i, a in enumerate(names):
    print('%-22s' % a.split()[0][:21], end='')
    for b in names:
        ca = derived[a]['Surface.Dialog']
        cb = derived[b]['Surface.Dialog']
        dist = sum((ca[k] - cb[k]) ** 2 for k in range(3)) ** 0.5
        print('%-14s' % ('—' if a == b else f'{dist:.1f}'), end='')
    print()

# ---------- 浅色皮肤结论检查 ----------
print('\n' + '=' * 94)
print('结论检查（浅色主题）')
print('=' * 94)
dists = []
for i, a in enumerate(names):
    for b in names[i + 1:]:
        ca = derived[a]['Surface.Dialog']
        cb = derived[b]['Surface.Dialog']
        dists.append((sum((ca[k] - cb[k]) ** 2 for k in range(3)) ** 0.5, a, b))
dists.sort()
print(f'最小色差：{dists[0][0]:.1f}  ({dists[0][1]} vs {dists[0][2]})')
print(f'最大色差：{dists[-1][0]:.1f}  ({dists[-1][1]} vs {dists[-1][2]})')
if dists[0][0] < 10:
    print('⚠ 存在"几乎看不出差异"的皮肤组合')
else:
    print('✓ 任意两款皮肤的外壳底色差异均可辨（最小 %.1f >= 10）' % dists[0][0])

# ---------- 深色变体验证（跟随系统 → 深色主题） ----------
print('\n' + '=' * 94)
print('深色变体验证 —— 「跟随系统」入夜后的 dock / 外壳底色')
print('  要求：底色 luminance < 0.55（否则 TextOn 不会切到浅色文字）；四款之间色差可辨')
print('=' * 94)

dark_derived = {}
dark_ok = True
for name, hexv in DARK_VARIANTS.items():
    base = hex2rgb(hexv)
    p = derive(base)
    dark_derived[name] = p
    surface = p['Surface.Dialog']
    text = p['Text.Primary']
    c_primary = contrast(surface, text)
    c_tertiary = contrast(surface, p['Text.Tertiary'])
    c_strong = contrast(surface, p['Border.Strong'])
    ok = luminance(base) < 0.55 and c_primary >= 4.5 and c_tertiary >= 4.5 and c_strong >= 3.0
    dark_ok = dark_ok and ok
    print(f'\n■ {name}（深色变体 #{hexv}）')
    print(f'  皮肤深色 Skin.Base  {rgb2hex(base)}   (luminance {luminance(base):.3f})')
    print(f'  外壳底色 Surface    {rgb2hex(surface)}   (luminance {luminance(surface):.3f})')
    print(f'  主文字 Text.Primary {rgb2hex(text)}')
    print(f'  对比度  主文字 {c_primary:5.2f}:1   三级 {c_tertiary:5.2f}:1   Strong 描边 {c_strong:4.2f}:1')
    print('  ✓ 达标' if ok else '  ⚠ 未达标')

dn = list(DARK_VARIANTS.keys())
ddists = []
for i, a in enumerate(dn):
    for b in dn[i + 1:]:
        ca = dark_derived[a]['Surface.Dialog']
        cb = dark_derived[b]['Surface.Dialog']
        ddists.append((sum((ca[k] - cb[k]) ** 2 for k in range(3)) ** 0.5, a, b))
ddists.sort()
print(f'\n深色变体外壳最小色差：{ddists[0][0]:.1f}  ({ddists[0][1]} vs {ddists[0][2]})')
if ddists[0][0] < 10:
    dark_ok = False
    print('⚠ 深色变体之间存在"几乎看不出差异"的组合')
else:
    print('✓ 深色变体之间差异均可辨')

print('\n★ 深色变体验证：' + ('全部通过' if dark_ok else '存在问题，需调整'))
sys.exit(0 if dark_ok else 1)
