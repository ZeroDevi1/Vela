import SwiftUI

/// 卡片按压反馈样式：按住时轻柔内缩并略微压暗，松手按弹簧回弹，不阻碍 ScrollView 滚动。
public struct VelaCardButtonStyle: ButtonStyle {
    public var pressedScale: CGFloat

    public init(pressedScale: CGFloat = 0.965) {
        self.pressedScale = pressedScale
    }

    public func makeBody(configuration: Configuration) -> some View {
        configuration.label
            .scaleEffect(configuration.isPressed ? pressedScale : 1)
            // 使用纯 GPU 透明合成而非 `.brightness()` 滤镜，避免列表内每张卡片常驻颜色矩阵滤镜层拖慢滚动。
            .opacity(configuration.isPressed ? 0.92 : 1)
            .animation(VelaTheme.Motion.snappy, value: configuration.isPressed)
    }
}

/// 胶囊 / 操作按钮按压样式：比海报卡更明显的弹簧反馈，适合主按钮与玻璃胶囊。
public struct VelaPressButtonStyle: ButtonStyle {
    public var pressedScale: CGFloat

    public init(pressedScale: CGFloat = 0.94) {
        self.pressedScale = pressedScale
    }

    public func makeBody(configuration: Configuration) -> some View {
        configuration.label
            .scaleEffect(configuration.isPressed ? pressedScale : 1)
            .opacity(configuration.isPressed ? 0.88 : 1)
            .animation(VelaTheme.Motion.bouncy, value: configuration.isPressed)
    }
}

public extension ButtonStyle where Self == VelaCardButtonStyle {
    static var velaCard: VelaCardButtonStyle { VelaCardButtonStyle() }
}

public extension ButtonStyle where Self == VelaPressButtonStyle {
    static var velaPress: VelaPressButtonStyle { VelaPressButtonStyle() }
}

/// 占位图微光修饰：列表快速滚动时避免几十张占位卡同时挂载 `GeometryReader` 与 `repeatForever` 动画抢占 120Hz 帧预算。
private struct VelaShimmerModifier: ViewModifier {
    func body(content: Content) -> some View {
        content
    }
}

/// 海报 / 剧照的圆角裁切与细腻边缘高光描边。
/// 滚动列表内对复合视图加动态 `.shadow()` 会触发每卡一次离屏 alpha 蒙版渲染；
/// 统一改为纯 GPU 裁切 + 轻盈高光描边，确保 iPhone / iPad / Mac 120Hz 滚动零离屏合成开销。
private struct VelaArtworkFrameModifier: ViewModifier {
    let cornerRadius: CGFloat
    let shadowOpacity: Double
    @Environment(\.colorScheme) private var colorScheme

    func body(content: Content) -> some View {
        content
            .clipShape(.rect(cornerRadius: cornerRadius, style: .continuous))
            .overlay {
                RoundedRectangle(cornerRadius: cornerRadius, style: .continuous)
                    .strokeBorder(
                        colorScheme == .dark ? Color.white.opacity(0.15) : Color.black.opacity(0.08),
                        lineWidth: 0.65
                    )
                    .allowsHitTesting(false)
            }
    }
}

public extension View {
    func velaShimmer() -> some View {
        modifier(VelaShimmerModifier())
    }

    func velaArtworkFrame(cornerRadius: CGFloat = VelaTheme.Radius.card, shadowOpacity: Double = 0.22) -> some View {
        modifier(VelaArtworkFrameModifier(cornerRadius: cornerRadius, shadowOpacity: shadowOpacity))
    }

    /// 悬浮交互控件专用的 Liquid Glass 胶囊表面（用于浮标、线路切换条与顶部浮层，禁止在高频滚动卡片网格内调用）。
    func velaGlassPill(interactive: Bool = false) -> some View {
        glassEffect(interactive ? .regular.interactive() : .regular, in: .capsule)
    }

    /// 悬浮面板专用的连续曲率 Liquid Glass 卡片表面。
    func velaGlassSurface(cornerRadius: CGFloat = VelaTheme.Radius.panel, interactive: Bool = false) -> some View {
        glassEffect(interactive ? .regular.interactive() : .regular, in: .rect(cornerRadius: cornerRadius, style: .continuous))
    }
}
