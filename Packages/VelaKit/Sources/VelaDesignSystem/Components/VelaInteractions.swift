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
            .brightness(configuration.isPressed ? -0.03 : 0)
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

/// 占位图微光动画：降低加载等待时的僵硬感，系统开启「减弱动态效果」时自动静止。
private struct VelaShimmerModifier: ViewModifier {
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @State private var phase: CGFloat = -1

    func body(content: Content) -> some View {
        #if os(macOS)
        // macOS 大屏同时可见数十张卡片，避免每张占位图挂 GeometryReader + repeatForever 动画造成滚动掉帧。
        content
        #else
        if reduceMotion {
            content
        } else {
            content
                .overlay {
                    GeometryReader { proxy in
                        let width = max(proxy.size.width, 1)
                        LinearGradient(
                            stops: [
                                .init(color: .clear, location: 0),
                                .init(color: .white.opacity(0.11), location: 0.45),
                                .init(color: .white.opacity(0.18), location: 0.5),
                                .init(color: .white.opacity(0.11), location: 0.55),
                                .init(color: .clear, location: 1)
                            ],
                            startPoint: .topLeading,
                            endPoint: .bottomTrailing
                        )
                        .frame(width: width * 1.4)
                        .offset(x: phase * width * 1.5)
                    }
                    .clipped()
                    .allowsHitTesting(false)
                }
                .onAppear {
                    withAnimation(.easeInOut(duration: 1.45).repeatForever(autoreverses: false)) {
                        phase = 1
                    }
                }
        }
        #endif
    }
}

/// 海报 / 剧照的 iOS 细腻边缘高光与柔和环境投影。
private struct VelaArtworkFrameModifier: ViewModifier {
    let cornerRadius: CGFloat
    let shadowOpacity: Double
    @Environment(\.colorScheme) private var colorScheme

    func body(content: Content) -> some View {
        #if os(macOS)
        // macOS 滚动列表内对复合视图加动态 `.shadow()` 会触发每卡一次离屏渲染；
        // 改为纯 GPU 裁切 + 细微边缘高光描边，确保 120Hz 滚动零离屏合成开销。
        content
            .clipShape(.rect(cornerRadius: cornerRadius, style: .continuous))
            .overlay {
                RoundedRectangle(cornerRadius: cornerRadius, style: .continuous)
                    .strokeBorder(
                        colorScheme == .dark ? Color.white.opacity(0.14) : Color.black.opacity(0.08),
                        lineWidth: 0.65
                    )
                    .allowsHitTesting(false)
            }
        #else
        content
            .clipShape(.rect(cornerRadius: cornerRadius, style: .continuous))
            .overlay {
                RoundedRectangle(cornerRadius: cornerRadius, style: .continuous)
                    .strokeBorder(
                        LinearGradient(
                            colors: colorScheme == .dark
                                ? [.white.opacity(0.22), .white.opacity(0.06)]
                                : [.white.opacity(0.55), .black.opacity(0.08)],
                            startPoint: .topLeading,
                            endPoint: .bottomTrailing
                        ),
                        lineWidth: 0.65
                    )
                    .allowsHitTesting(false)
            }
            .shadow(
                color: .black.opacity(colorScheme == .dark ? shadowOpacity : shadowOpacity * 0.55),
                radius: 8,
                y: 4
            )
        #endif
    }
}

public extension View {
    func velaShimmer() -> some View {
        modifier(VelaShimmerModifier())
    }

    func velaArtworkFrame(cornerRadius: CGFloat = VelaTheme.Radius.card, shadowOpacity: Double = 0.22) -> some View {
        modifier(VelaArtworkFrameModifier(cornerRadius: cornerRadius, shadowOpacity: shadowOpacity))
    }
}
