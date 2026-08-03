#!/usr/bin/env python3
"""从 Resources/Main/logo.png 生成 Resources/Main/logo.ico。

用法:
    python tools/generate-icon.py

后期只需要替换 Resources/Main/logo.png，然后重新构建即可更新任务栏和托盘图标。
"""
from PIL import Image
from pathlib import Path

PROJECT_DIR = Path(__file__).resolve().parent.parent
PNG_PATH = PROJECT_DIR / "Resources" / "Main" / "logo.png"
ICO_PATH = PROJECT_DIR / "Resources" / "Main" / "logo.ico"

SIZES = [16, 32, 48, 256]


def main():
    if not PNG_PATH.exists():
        raise FileNotFoundError(f"找不到 Logo 源文件: {PNG_PATH}")

    img = Image.open(PNG_PATH)
    if img.mode != "RGBA":
        img = img.convert("RGBA")

    images = [img.resize((size, size), Image.Resampling.LANCZOS) for size in SIZES]
    images[0].save(
        ICO_PATH,
        format="ICO",
        sizes=[(size, size) for size in SIZES],
        append_images=images[1:],
    )
    print(f"已生成: {ICO_PATH}")


if __name__ == "__main__":
    main()
