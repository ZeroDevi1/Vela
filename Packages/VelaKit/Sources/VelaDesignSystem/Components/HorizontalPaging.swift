import SwiftUI

public extension View {
    /// macOS 的「显示滚动条」偏好可以覆盖 `.hidden`，横向列表用 `.never` 强制隐藏。
    func velaHideHorizontalScrollIndicators() -> some View {
        #if os(macOS)
        scrollIndicators(.never, axes: .horizontal)
        #else
        scrollIndicators(.hidden)
        #endif
    }

    /// 横向滚动列表的翻页按钮（仅 macOS）：鼠标悬停在列表上时，两侧显示「上一页 / 下一页」，点按滚动约一屏。
    /// Mac 没有触屏，鼠标滚轮只能纵向滚动，触控板横扫也容易误触页面滚动，横滑列表需要可点的入口。
    /// iOS 不做任何改变（触屏横滑即可，iPad 指针也支持横向滚动）。
    ///
    /// 作用于 `ScrollView(.horizontal)` 本身，内部挂 `scrollPosition`；列表已用 `scrollPosition(id:)` 定位时
    /// 改用 `velaHorizontalPaging(ids:position:pageSize:)`，同一个 ScrollView 不能挂两个滚动定位。
    func velaHorizontalPaging() -> some View {
        modifier(OffsetPagingModifier())
    }

    /// 按卡片 id 翻页（仅 macOS）：每次前进 / 后退 `pageSize` 张，写入与 `scrollPosition(id:)` 共用的绑定。
    /// - Parameters:
    ///   - ids: 列表中卡片的 id，按显示顺序。
    ///   - position: 与 `scrollPosition(id:anchor: .leading)` 相同的绑定（当前最左侧的卡片）。
    ///   - pageSize: 一屏可见的卡片数。
    func velaHorizontalPaging<ID: Hashable>(ids: [ID], position: Binding<ID?>, pageSize: Int) -> some View {
        modifier(IDPagingModifier(ids: ids, position: position, pageSize: max(1, pageSize)))
    }
}

#if os(macOS)
/// 悬停时两侧显示的圆形翻页按钮；已滚到头的一侧不显示。
private struct PagingButtons: ViewModifier {
    let canGoBack: Bool
    let canGoForward: Bool
    let page: (_ forward: Bool) -> Void
    @State private var hovering = false

    func body(content: Content) -> some View {
        content
            .overlay(alignment: .leading) {
                if hovering, canGoBack { button(forward: false).padding(.leading, 8) }
            }
            .overlay(alignment: .trailing) {
                if hovering, canGoForward { button(forward: true).padding(.trailing, 8) }
            }
            // 放在 overlay 之后：悬停范围要包含按钮本身，否则指针移到按钮上即判定离开，按钮消失、点击落空。
            .onHover { hovering = $0 }
    }

    private func button(forward: Bool) -> some View {
        Button {
            page(forward)
        } label: {
            Image(systemName: forward ? "chevron.right" : "chevron.left")
                .font(.system(size: 14, weight: .bold))
                .foregroundStyle(.white)
                .frame(width: 34, height: 34)
                .background(Color.black.opacity(0.62), in: .circle)
                .overlay(Circle().strokeBorder(.white.opacity(0.22), lineWidth: 0.6))
                .contentShape(.circle)
        }
        .buttonStyle(.plain)
        .help(forward ? "下一页" : "上一页")
        .transition(.opacity)
    }
}

/// 滚动偏移的非响应式缓存：避免 `onScrollGeometryChange` 每帧写入 `@State` 引发整行货架 120Hz 重建。
@MainActor
private final class ScrollMetricsStore {
    var offset: CGFloat = 0
    var visibleWidth: CGFloat = 0
    var minOffset: CGFloat = 0
    var maxOffset: CGFloat = 0
}
#endif

private struct OffsetPagingModifier: ViewModifier {
    #if os(macOS)
    @State private var position = ScrollPosition()
    @State private var edgeState = EdgeState()
    @State private var store = ScrollMetricsStore()

    /// 仅追踪首尾边界布尔状态：滚动全程最多变化两次，避免逐像素触发 SwiftUI body 重绘。
    struct EdgeState: Equatable {
        var canGoBack = false
        var canGoForward = false
    }

    func body(content: Content) -> some View {
        content
            .scrollPosition($position)
            .onScrollGeometryChange(for: EdgeState.self) { geometry in
                let minOffset = -geometry.contentInsets.leading
                let maxOffset = max(
                    minOffset,
                    geometry.contentSize.width + geometry.contentInsets.trailing - geometry.containerSize.width
                )
                store.offset = geometry.contentOffset.x
                store.visibleWidth = geometry.containerSize.width
                store.minOffset = minOffset
                store.maxOffset = maxOffset
                // 留 1pt 容差，避免浮点误差导致到头后按钮不消失。
                return EdgeState(
                    canGoBack: geometry.contentOffset.x > minOffset + 1,
                    canGoForward: geometry.contentOffset.x < maxOffset - 1
                )
            } action: { _, new in
                edgeState = new
            }
            .modifier(PagingButtons(
                canGoBack: edgeState.canGoBack,
                canGoForward: edgeState.canGoForward
            ) { forward in
                // 每次滚动可见宽度的 85%，保留一小段上一屏的内容作为衔接。
                let step = store.visibleWidth * 0.85 * (forward ? 1 : -1)
                let target = min(max(store.offset + step, store.minOffset), store.maxOffset)
                withAnimation(.easeOut(duration: 0.24)) { position.scrollTo(x: target) }
            })
    }
    #else
    func body(content: Content) -> some View { content }
    #endif
}

private struct IDPagingModifier<ID: Hashable>: ViewModifier {
    let ids: [ID]
    @Binding var position: ID?
    let pageSize: Int

    #if os(macOS)
    func body(content: Content) -> some View {
        let index = position.flatMap { ids.firstIndex(of: $0) } ?? 0
        content.modifier(PagingButtons(
            canGoBack: index > 0,
            canGoForward: index + pageSize < ids.count
        ) { forward in
            // 向后翻到最后一屏时以最后一张卡片收尾，不留空白。
            let target = forward ? min(index + pageSize, max(ids.count - pageSize, 0)) : max(index - pageSize, 0)
            withAnimation(.snappy) { position = ids[target] }
        })
    }
    #else
    func body(content: Content) -> some View { content }
    #endif
}
