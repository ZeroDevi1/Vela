"""将项目中的 Vela PNG 母版转换为 Windows 多尺寸 ICO；使用 uv run --with pillow 运行。"""

from pathlib import Path

from PIL import Image


def main() -> None:
    """读取固定项目母版并覆盖对应 ICO；无入参，无返回值，缺图或写入失败直接抛错。"""
    # 使用仓库内副本，使后续构建无需依赖 JellyCine 的本机路径。
    assets = Path(__file__).resolve().parents[1] / "src" / "Vela.App" / "Assets"
    sizes = [(size, size) for size in (16, 20, 24, 32, 40, 48, 64, 128, 256)]
    with Image.open(assets / "vela-app-icon.png") as source:
        if source.size != (1024, 1024):
            raise ValueError("Vela 图标母版必须为 1024×1024 像素。")
        # 保留原图颜色与透明度，只进行系统图标要求的确定性缩放和编码。
        source.convert("RGBA").save(assets / "vela-app.ico", format="ICO", sizes=sizes)
    with Image.open(assets / "vela-app.ico") as icon:
        if icon.ico.sizes() != set(sizes):
            raise ValueError("ICO 缺少预期尺寸，不能交付不完整图标。")
    print("Vela ICO: 9 sizes verified (16–256 px).")


if __name__ == "__main__":
    main()
