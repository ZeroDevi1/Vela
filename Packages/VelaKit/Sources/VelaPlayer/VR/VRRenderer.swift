import AVFoundation
import CoreVideo
import MetalKit
import SwiftUI
import VelaCore

/// VR 转平面的画面来源：系统内核从 `AVPlayerItemVideoOutput` 取帧，KSPlayer 内核直接读取其解码帧。
@MainActor
protocol VRFrameSource: AnyObject {
    /// 有新帧时返回，否则 nil（继续显示上一帧）。
    func nextFrame(hostTime: CFTimeInterval) -> CVPixelBuffer?
    /// 内核正在播放（缓冲 / 暂停时没有新帧是正常的，不计入首帧超时）。
    var isPlaying: Bool { get }
    /// 长时间没有画面时的附加诊断（条目错误、画面尺寸、解码能力等）。
    func diagnosis() -> [String]
    func detach()
}

/// 系统内核：给当前 `AVPlayerItem` 挂视频输出；条目替换（切集、切换码流）时迁移到新条目。
///
/// 输出为 8 位 BT.709 视频范围 YUV 双平面：VR 片源多为 8K SDR HEVC，与解码器输出格式一致时系统不做逐帧转换
/// （此前要求 BGRA，8K 每帧约 120 MB 的颜色转换会拖慢起播与播放）；HDR 片源由系统色调映射到 BT.709。
@MainActor
final class AVPlayerVRFrameSource: VRFrameSource {
    private weak var player: AVPlayer?
    private var output: AVPlayerItemVideoOutput?
    private weak var attachedItem: AVPlayerItem?
    private var itemObservation: NSKeyValueObservation?

    /// 必须声明 Metal 兼容（IOSurface 支持），否则 `CVMetalTextureCacheCreateTextureFromImage` 失败、画面全黑。
    nonisolated static var attributes: [String: Any] {
        [
            kCVPixelBufferPixelFormatTypeKey as String: kCVPixelFormatType_420YpCbCr8BiPlanarVideoRange,
            kCVPixelBufferMetalCompatibilityKey as String: true,
            kCVPixelBufferIOSurfacePropertiesKey as String: [String: String]()
        ]
    }

    /// 视频输出设置：像素格式 + 固定 BT.709 色彩，着色器据此用固定矩阵转 RGB。
    nonisolated private static var outputSettings: [String: Any] {
        attributes.merging([
            AVVideoColorPropertiesKey: [
                AVVideoColorPrimariesKey: AVVideoColorPrimaries_ITU_R_709_2,
                AVVideoTransferFunctionKey: AVVideoTransferFunction_ITU_R_709_2,
                AVVideoYCbCrMatrixKey: AVVideoYCbCrMatrix_ITU_R_709_2
            ]
        ]) { current, _ in current }
    }

    init(player: AVPlayer) {
        self.player = player
        itemObservation = player.observe(\.currentItem, options: [.initial, .new]) { [weak self] player, _ in
            let item = player.currentItem
            Task { @MainActor in self?.attachOutput(to: item) }
        }
    }

    var isPlaying: Bool { player?.timeControlStatus == .playing }

    func nextFrame(hostTime: CFTimeInterval) -> CVPixelBuffer? {
        guard let output else { return nil }
        let time = output.itemTime(forHostTime: hostTime)
        guard output.hasNewPixelBuffer(forItemTime: time),
              let frame = output.pixelBufferAndDisplayTime(forItemTime: time).pixelBuffer else { return nil }
        // 纹理只在主线程的渲染回调中创建与使用；闭包内写入局部变量，避免跨隔离域返回非 Sendable 值。
        // 只读语义由调用方保证：渲染器只读取像素，不修改缓冲区。
        nonisolated(unsafe) var buffer: CVPixelBuffer?
        frame.withUnsafeBuffer { buffer = $0 }
        return buffer
    }

    func diagnosis() -> [String] {
        guard let item = attachedItem else { return [] }
        var parts: [String] = []
        if let error = item.error { parts.append("条目错误：\(error.localizedDescription)") }
        let size = item.presentationSize
        parts.append(size == .zero ? "系统解码器没有输出画面（常见原因：分辨率超过本机硬解上限，如 8192 宽的 8K；或 HEVC 标签为 hev1）" : "画面 \(Int(size.width))×\(Int(size.height))")
        if let track = item.tracks.first(where: { $0.assetTrack?.mediaType == .video }), !track.isEnabled {
            parts.append("视频轨未启用")
        }
        return parts
    }

    func detach() {
        itemObservation = nil
        attachOutput(to: nil)
        player = nil
    }

    private func attachOutput(to item: AVPlayerItem?) {
        if let attachedItem, let output { attachedItem.remove(output) }
        attachedItem = nil
        output = nil
        guard let item else { return }
        let output = AVPlayerItemVideoOutput(outputSettings: Self.outputSettings)
        item.add(output)
        self.output = output
        attachedItem = item
    }
}

/// 自带解码帧的内核（KSPlayer 等）：读取其最近一帧解码画面（KSPlayer 为 VideoToolbox 输出的 IOSurface 缓冲区，零拷贝）。
@MainActor
final class DecodedFrameVRFrameSource: VRFrameSource {
    private weak var engine: (any DecodedFrameProviding)?
    private var lastFrame: CVPixelBuffer?

    init(engine: any DecodedFrameProviding) {
        self.engine = engine
    }

    var isPlaying: Bool { engine?.status == .playing }

    func nextFrame(hostTime: CFTimeInterval) -> CVPixelBuffer? {
        guard let frame = engine?.currentPixelBuffer(), frame !== lastFrame else { return nil }
        lastFrame = frame
        return frame
    }

    func diagnosis() -> [String] {
        guard let engine else { return [] }
        let size = engine.videoSize
        if size == .zero { return ["解码器没有输出画面"] }
        return ["画面 \(Int(size.width))×\(Int(size.height))", "当前为软解或解码帧格式不受支持，VR 需要硬解（设置 → 解码）"]
    }

    func detach() {
        engine = nil
        lastFrame = nil
    }
}

/// VR 转平面渲染：逐帧从画面来源取图，经 Metal 反投影为普通 2D 画面（取左眼）。
///
/// 只在开启「VR 转平面」时创建；关闭或切换内核时移除。
/// 支持 8 / 10 位 YUV 双平面（4:2:0 / 4:2:2 / 4:4:4）、8 位 YUV 三平面与 BGRA 帧；YUV 按 BT.709 转 RGB。
@MainActor
final class VRRenderer: NSObject, MTKViewDelegate {
    var layout: VRLayout {
        didSet {
            if layout != oldValue { needsRender = true }
        }
    }

    var state = VRViewState() {
        didSet {
            if state != oldValue { needsRender = true }
        }
    }

    private struct Uniforms {
        var col0: SIMD4<Float>
        var col1: SIMD4<Float>
        var col2: SIMD4<Float>
        var meta: SIMD4<Float>
    }

    private let device: MTLDevice
    private let queue: MTLCommandQueue
    private let pipeline: MTLRenderPipelineState
    private var textureCache: CVMetalTextureCache?
    /// 最近一帧的纹理；GPU 使用期间必须保持 CVMetalTexture 存活。
    private var currentFrame: VRFrameTextures?

    private var source: VRFrameSource?
    private var loggedTextureFailure = false
    private var needsRender = true
    private var hasPresentedOnce = false
    private var textureUpdateCount = 0
    /// 诊断：开始等待首帧的时刻（挂载来源或开始播放时重置），以及已上报的问题。
    private var waitingSince: CFTimeInterval?
    private var reportedIssue: String?
    /// 画面问题变化时回调（nil 表示已正常出画面）。
    var onIssue: ((String?) -> Void)?
    /// 播放中超过该时长仍没有任何画面即视为失败并提示原因（秒）。8K 片源首帧本身较慢，留足余量。
    private static let firstFrameTimeout: CFTimeInterval = 6

    init?(layout: VRLayout) {
        guard let device = MTLCreateSystemDefaultDevice(), let queue = device.makeCommandQueue() else { return nil }
        do {
            let library = try device.makeLibrary(source: Self.shaderSource, options: nil)
            let descriptor = MTLRenderPipelineDescriptor()
            descriptor.vertexFunction = library.makeFunction(name: "vr_vertex")
            descriptor.fragmentFunction = library.makeFunction(name: "vr_fragment")
            descriptor.colorAttachments[0].pixelFormat = .bgra8Unorm
            pipeline = try device.makeRenderPipelineState(descriptor: descriptor)
        } catch {
            Log.player.error("VR 着色器编译失败：\(error.localizedDescription, privacy: .public)")
            return nil
        }
        self.device = device
        self.queue = queue
        self.layout = layout
        super.init()
        CVMetalTextureCacheCreate(nil, nil, device, nil, &textureCache)
    }

    func makeView() -> MTKView {
        let view = MTKView(frame: .zero, device: device)
        view.colorPixelFormat = .bgra8Unorm
        view.framebufferOnly = true
        view.preferredFramesPerSecond = 60
        view.clearColor = MTLClearColorMake(0, 0, 0, 1)
        view.delegate = self
        return view
    }

    func requestRender() {
        needsRender = true
    }

    /// 绑定画面来源（内核替换时由视图重建）。
    func attach(_ source: VRFrameSource) {
        self.source?.detach()
        self.source = source
        currentFrame = nil
        needsRender = true
        hasPresentedOnce = false
        waitingSince = nil
        if let textureCache { CVMetalTextureCacheFlush(textureCache, 0) }
        report(nil)
    }

    func detach() {
        source?.detach()
        source = nil
        currentFrame = nil
        if let textureCache { CVMetalTextureCacheFlush(textureCache, 0) }
    }

    // MARK: - MTKViewDelegate

    nonisolated func mtkView(_ view: MTKView, drawableSizeWillChange size: CGSize) {
        MainActor.assumeIsolated {
            needsRender = true
        }
    }

    nonisolated func draw(in view: MTKView) {
        MainActor.assumeIsolated { render(in: view) }
    }

    private func render(in view: MTKView) {
        let hasNewFrame = updateTexture()
        diagnose()
        guard hasNewFrame || needsRender || !hasPresentedOnce else { return }
        guard let descriptor = view.currentRenderPassDescriptor,
              let drawable = view.currentDrawable,
              let buffer = queue.makeCommandBuffer(),
              let encoder = buffer.makeRenderCommandEncoder(descriptor: descriptor) else { return }
        if let currentFrame, let luma = CVMetalTextureGetTexture(currentFrame.luma) {
            let chroma = currentFrame.chroma.flatMap(CVMetalTextureGetTexture) ?? luma
            let chromaRed = currentFrame.chromaRed.flatMap(CVMetalTextureGetTexture) ?? chroma
            var params = uniforms(viewSize: view.drawableSize, mode: currentFrame.mode)
            encoder.setRenderPipelineState(pipeline)
            encoder.setVertexBytes(&params, length: MemoryLayout<Uniforms>.stride, index: 0)
            encoder.setFragmentTexture(luma, index: 0)
            encoder.setFragmentTexture(chroma, index: 1)
            encoder.setFragmentTexture(chromaRed, index: 2)
            encoder.setFragmentBytes(&params, length: MemoryLayout<Uniforms>.stride, index: 0)
            encoder.drawPrimitives(type: .triangle, vertexStart: 0, vertexCount: 3)
            let frameInFlight = currentFrame
            buffer.addCompletedHandler { _ in _ = frameInFlight }
        }
        encoder.endEncoding()
        buffer.present(drawable)
        buffer.commit()
        needsRender = false
        hasPresentedOnce = true
    }

    @discardableResult
    private func updateTexture() -> Bool {
        guard let source, let cache = textureCache,
              let frame = source.nextFrame(hostTime: CACurrentMediaTime()) else { return false }
        switch Self.makeTextures(from: frame, cache: cache) {
        case .success(let textures):
            currentFrame = textures
            textureUpdateCount += 1
            if textureUpdateCount % 60 == 0 {
                CVMetalTextureCacheFlush(cache, 0)
            }
            report(nil)
            return true
        case .failure(let failure):
            guard !loggedTextureFailure else { return false }
            loggedTextureFailure = true
            Log.player.error("VR 纹理创建失败：\(failure.message, privacy: .public)")
            report("VR 纹理创建失败（\(failure.message)）")
            return false
        }
    }

    /// 播放中长时间没有画面：汇总来源给出的原因，让界面提示而不是一直黑屏。
    private func diagnose() {
        guard currentFrame == nil, reportedIssue == nil, let source else {
            if currentFrame != nil { waitingSince = nil }
            return
        }
        // 只在真正播放时计时：缓冲 / 暂停期间没有新帧是正常的。
        guard source.isPlaying else {
            waitingSince = nil
            return
        }
        let now = CACurrentMediaTime()
        guard let since = waitingSince else {
            waitingSince = now
            return
        }
        guard now - since > Self.firstFrameTimeout else { return }
        let message = (["VR 转平面没有收到视频画面"] + source.diagnosis()).joined(separator: "；")
        Log.player.error("\(message, privacy: .public)")
        report(message)
    }

    private func report(_ issue: String?) {
        guard issue != reportedIssue else { return }
        reportedIssue = issue
        onIssue?(issue)
    }

    /// 一帧画面对应的纹理与着色器取色方式。
    struct VRFrameTextures: @unchecked Sendable {
        var luma: CVMetalTexture
        /// 双平面时为 CbCr 交错平面；三平面时为 Cb 平面；BGRA 帧为 nil。
        var chroma: CVMetalTexture?
        /// 三平面（I420）的 Cr 平面；其余格式为 nil。
        var chromaRed: CVMetalTexture? = nil
        /// 0：双平面视频范围；1：双平面全范围；2：BGRA（luma 即 RGB 纹理）；3：三平面视频范围；4：三平面全范围。
        var mode: Float
    }

    struct TextureFailure: Error {
        var message: String
    }

    /// 像素缓冲区 → Metal 纹理（共享 IOSurface 内存，不拷贝）。10 位格式按 16 位纹理读取（数据在高 10 位，归一化后与 8 位等价）。
    nonisolated static func makeTextures(from buffer: CVPixelBuffer, cache: CVMetalTextureCache) -> Result<VRFrameTextures, TextureFailure> {
        let format = CVPixelBufferGetPixelFormatType(buffer)
        let planes: (luma: MTLPixelFormat, chroma: MTLPixelFormat, mode: Float)?
        switch format {
        case kCVPixelFormatType_420YpCbCr8BiPlanarVideoRange,
             kCVPixelFormatType_422YpCbCr8BiPlanarVideoRange,
             kCVPixelFormatType_444YpCbCr8BiPlanarVideoRange:
            planes = (.r8Unorm, .rg8Unorm, 0)
        case kCVPixelFormatType_420YpCbCr8BiPlanarFullRange,
             kCVPixelFormatType_422YpCbCr8BiPlanarFullRange,
             kCVPixelFormatType_444YpCbCr8BiPlanarFullRange:
            planes = (.r8Unorm, .rg8Unorm, 1)
        case kCVPixelFormatType_420YpCbCr10BiPlanarVideoRange,
             kCVPixelFormatType_422YpCbCr10BiPlanarVideoRange,
             kCVPixelFormatType_444YpCbCr10BiPlanarVideoRange:
            planes = (.r16Unorm, .rg16Unorm, 0)
        case kCVPixelFormatType_420YpCbCr10BiPlanarFullRange,
             kCVPixelFormatType_422YpCbCr10BiPlanarFullRange,
             kCVPixelFormatType_444YpCbCr10BiPlanarFullRange:
            planes = (.r16Unorm, .rg16Unorm, 1)
        case kCVPixelFormatType_420YpCbCr8Planar, kCVPixelFormatType_420YpCbCr8PlanarFullRange:
            // FFmpeg 软解输出的 I420（y420 / f420）：Y、Cb、Cr 三个单通道平面。
            guard CVPixelBufferGetPlaneCount(buffer) == 3 else { return .failure(TextureFailure(message: "平面数异常 \(fourCC(format))")) }
            var textures: [CVMetalTexture] = []
            for plane in 0..<3 {
                var texture: CVMetalTexture?
                let status = CVMetalTextureCacheCreateTextureFromImage(
                    nil, cache, buffer, nil, .r8Unorm,
                    CVPixelBufferGetWidthOfPlane(buffer, plane), CVPixelBufferGetHeightOfPlane(buffer, plane), plane, &texture
                )
                guard status == kCVReturnSuccess, let texture else {
                    return .failure(TextureFailure(message: "CVReturn \(status)，像素格式 \(fourCC(format))"))
                }
                textures.append(texture)
            }
            let fullRange = format == kCVPixelFormatType_420YpCbCr8PlanarFullRange
            return .success(VRFrameTextures(luma: textures[0], chroma: textures[1], chromaRed: textures[2], mode: fullRange ? 4 : 3))
        case kCVPixelFormatType_32BGRA:
            var texture: CVMetalTexture?
            let status = CVMetalTextureCacheCreateTextureFromImage(
                nil, cache, buffer, nil, .bgra8Unorm, CVPixelBufferGetWidth(buffer), CVPixelBufferGetHeight(buffer), 0, &texture
            )
            guard status == kCVReturnSuccess, let texture else { return .failure(TextureFailure(message: "CVReturn \(status)")) }
            return .success(VRFrameTextures(luma: texture, chroma: nil, mode: 2))
        default:
            planes = nil
        }
        guard let planes, CVPixelBufferGetPlaneCount(buffer) == 2 else {
            return .failure(TextureFailure(message: "不支持的像素格式 \(fourCC(format))"))
        }
        var luma: CVMetalTexture?
        var chroma: CVMetalTexture?
        var status = CVMetalTextureCacheCreateTextureFromImage(
            nil, cache, buffer, nil, planes.luma,
            CVPixelBufferGetWidthOfPlane(buffer, 0), CVPixelBufferGetHeightOfPlane(buffer, 0), 0, &luma
        )
        if status == kCVReturnSuccess {
            status = CVMetalTextureCacheCreateTextureFromImage(
                nil, cache, buffer, nil, planes.chroma,
                CVPixelBufferGetWidthOfPlane(buffer, 1), CVPixelBufferGetHeightOfPlane(buffer, 1), 1, &chroma
            )
        }
        guard status == kCVReturnSuccess, let luma, let chroma else {
            return .failure(TextureFailure(message: "CVReturn \(status)，像素格式 \(fourCC(format))"))
        }
        return .success(VRFrameTextures(luma: luma, chroma: chroma, mode: planes.mode))
    }

    nonisolated private static func fourCC(_ code: OSType) -> String {
        let bytes = [24, 16, 8, 0].map { UInt8((code >> $0) & 0xFF) }
        return bytes.allSatisfy { $0 >= 32 && $0 < 127 } ? String(decoding: bytes, as: UTF8.self) : String(code)
    }

    /// 测试用：与系统内核视频输出相同的像素缓冲区属性。
    nonisolated static var pixelBufferAttributes: [String: Any] { AVPlayerVRFrameSource.attributes }

    /// 预计算旋转射线基向量与反投影常量，由顶点着色器插值到像素片元。
    private func uniforms(viewSize: CGSize, mode: Float) -> Uniforms {
        let aspect = Float(viewSize.width / max(viewSize.height, 1))
        let tanHalf = tan(Float(state.outputFOV) * .pi / 360) / max(aspect, 1)
        let sx = aspect * tanHalf
        let sy = tanHalf

        let yaw = Float(state.yaw) * .pi / 180
        let pitch = Float(state.pitch) * .pi / 180
        let cy = cos(yaw), syYaw = sin(yaw)
        let cp = cos(pitch), sp = sin(pitch)

        let projection: Float = switch layout.projection {
        case .halfEquirect: 0
        case .equirect: 1
        case .fisheye: 2
        }
        let sourceFOVDeg: Float = layout.projection == .equirect ? 360 : max(Float(layout.inputFOV), 1)
        let invSourceFOVRad = 1 / (sourceFOVDeg * .pi / 180)
        let invPi: Float = 1 / .pi

        let uvScaleX: Float = layout.stereo == .sideBySide ? 0.5 : 1
        let uvScaleY: Float = layout.stereo == .topBottom ? 0.5 : 1

        return Uniforms(
            col0: SIMD4(sx * cy, 0, -sx * syYaw, invSourceFOVRad),
            col1: SIMD4(-sy * sp * syYaw, sy * cp, -sy * sp * cy, invPi),
            col2: SIMD4(cp * syYaw, sp, cp * cy, 0),
            meta: SIMD4(projection, uvScaleX, uvScaleY, mode)
        )
    }

    /// 与 `VRProjection.sourceUV` 相同的公式（该 Swift 版本有单测）。
    static let shaderSource = """
    #include <metal_stdlib>
    using namespace metal;

    struct Params {
        float4 col0;
        float4 col1;
        float4 col2;
        float4 meta;
    };

    struct VOut {
        float4 position [[position]];
        float3 ray;
    };

    vertex VOut vr_vertex(uint vid [[vertex_id]], constant Params &p [[buffer(0)]]) {
        const float2 positions[3] = { float2(-1, -1), float2(3, -1), float2(-1, 3) };
        float2 ndc = positions[vid];
        VOut out;
        out.position = float4(ndc, 0, 1);
        out.ray = p.col0.xyz * ndc.x + p.col1.xyz * ndc.y + p.col2.xyz;
        return out;
    }

    // BT.709 YCbCr → RGB（FP16）。mode：0 / 1 双平面（视频范围 / 全范围），2 纹理本身为 RGB，3 / 4 三平面（视频范围 / 全范围）。
    static half4 sample_rgb(texture2d<half> luma, texture2d<half> chroma, texture2d<half> chromaRed, sampler s, float2 uv, float mode) {
        if (mode > 1.5f && mode < 2.5f) { return half4(luma.sample(s, uv).rgb, 1.0h); }
        half y;
        half2 c;
        if (mode > 2.5f) {
            half2 raw = half2(chroma.sample(s, uv).r, chromaRed.sample(s, uv).r);
            if (mode > 3.5f) {
                y = luma.sample(s, uv).r;
                c = raw - 0.5h;
            } else {
                y = (luma.sample(s, uv).r - half(16.0 / 255.0)) * half(255.0 / 219.0);
                c = (raw - half(128.0 / 255.0)) * half(255.0 / 224.0);
            }
        } else if (mode > 0.5f) {
            y = luma.sample(s, uv).r;
            c = chroma.sample(s, uv).rg - 0.5h;
        } else {
            y = (luma.sample(s, uv).r - half(16.0 / 255.0)) * half(255.0 / 219.0);
            c = (chroma.sample(s, uv).rg - half(128.0 / 255.0)) * half(255.0 / 224.0);
        }
        half3 rgb = half3(y + 1.5748h * c.y, y - 0.1873h * c.x - 0.4681h * c.y, y + 1.8556h * c.x);
        return half4(saturate(rgb), 1.0h);
    }

    fragment half4 vr_fragment(VOut in [[stage_in]],
                               texture2d<half> luma [[texture(0)]],
                               texture2d<half> chroma [[texture(1)]],
                               texture2d<half> chromaRed [[texture(2)]],
                               constant Params &p [[buffer(0)]]) {
        constexpr sampler s(filter::linear, address::clamp_to_edge);
        float3 look = normalize(in.ray);

        float2 uv;
        if (p.meta.x > 1.5f) {
            float theta = acos(clamp(look.z, -1.0f, 1.0f));
            float r = theta * p.col0.w;
            float mag = length(look.xy);
            float2 n = mag > 1e-6f ? look.xy / mag : float2(0.0f);
            uv = n * r + 0.5f;
            uv.y = 1.0f - uv.y;
        } else {
            float lon = atan2(look.x, look.z);
            float lat = asin(clamp(look.y, -1.0f, 1.0f));
            uv = float2(lon * p.col0.w + 0.5f, 0.5f - lat * p.col1.w);
        }
        if (uv.x < 0.0f || uv.x > 1.0f || uv.y < 0.0f || uv.y > 1.0f) { return half4(0, 0, 0, 1); }
        uv *= p.meta.yz;
        return sample_rgb(luma, chroma, chromaRed, s, uv, p.meta.w);
    }
    """
}

/// SwiftUI 包装：VR 模式下覆盖在普通画面之上。
public struct VRVideoView: PlayerPlatformViewRepresentable {
    let controller: PlayerController
    let layout: VRLayout

    public init(controller: PlayerController, layout: VRLayout) {
        self.controller = controller
        self.layout = layout
    }

    public final class Coordinator {
        var renderer: VRRenderer?
        /// 「重力感应」开启时跟随设备朝向转视角；随本视图存在（关闭 VR、收起播放页时停止）。
        var motion: VRMotionTracker?
        var lastPausedTime: TimeInterval?
        var delayedRedraws: [Task<Void, Never>] = []

        func cancelDelayedRedraws() {
            delayedRedraws.forEach { $0.cancel() }
            delayedRedraws.removeAll()
        }
    }

    public func makeCoordinator() -> Coordinator { Coordinator() }

    @MainActor
    private func makeView(context: Context) -> PlayerPlatformView {
        guard let renderer = VRRenderer(layout: layout) else {
            // 不支持 Metal（极少数环境）：返回空视图，普通画面仍可见。
            return PlayerPlatformView()
        }
        context.coordinator.renderer = renderer
        context.coordinator.motion = VRMotionTracker()
        let controller = controller
        renderer.onIssue = { [weak controller] issue in controller?.vrIssue = issue }
        switch controller.engine.surface {
        case .avPlayer(let player): renderer.attach(AVPlayerVRFrameSource(player: player))
        case .view: if let engine = controller.engine as? any DecodedFrameProviding { renderer.attach(DecodedFrameVRFrameSource(engine: engine)) }
        }
        return renderer.makeView()
    }

    @MainActor
    private func update(_ view: PlayerPlatformView, context: Context) {
        context.coordinator.renderer?.layout = layout
        context.coordinator.renderer?.state = controller.vrState
        updateMotion(context.coordinator.motion)
        guard let view = view as? MTKView else { return }
        let playing = controller.engine.status == .playing
        // 播放中按屏幕刷新连续绘制；暂停 / 缓冲时改为按需绘制：只在视角变化或定位后重绘，
        // 省掉静止画面上每秒数十次的全屏反投影（GPU 与电量）。
        view.isPaused = !playing
        view.enableSetNeedsDisplay = !playing
        if playing {
            context.coordinator.cancelDelayedRedraws()
            context.coordinator.lastPausedTime = nil
            return
        }
        context.coordinator.renderer?.requestRender()
        Self.redraw(view)
        let current = controller.engine.currentTime
        if context.coordinator.lastPausedTime == nil || abs(current - (context.coordinator.lastPausedTime ?? 0)) > 0.001 {
            context.coordinator.lastPausedTime = current
            context.coordinator.cancelDelayedRedraws()
            let renderer = context.coordinator.renderer
            for delayMs in [150, 500] {
                let task = Task { @MainActor [weak view, weak renderer] in
                    try? await Task.sleep(for: .milliseconds(delayMs))
                    guard !Task.isCancelled, let view else { return }
                    renderer?.requestRender()
                    Self.redraw(view)
                }
                context.coordinator.delayedRedraws.append(task)
            }
        }
    }

    /// 按偏好启停陀螺仪；设备转动量叠加到当前视角（排布按回调时的实际值取，手动改选排布后仍正确限位）。
    @MainActor
    private func updateMotion(_ motion: VRMotionTracker?) {
        guard let motion else { return }
        guard controller.preferences.vrGyroscope else {
            motion.stop()
            return
        }
        guard !motion.isRunning else { return }
        let controller = controller
        motion.start { [weak controller] yaw, pitch in
            guard let controller, let layout = controller.effectiveVRLayout else { return }
            controller.vrState.rotate(yaw: yaw, pitch: pitch, layout: layout)
        }
    }

    @MainActor
    private static func redraw(_ view: MTKView) {
        #if os(iOS)
        view.setNeedsDisplay()
        #else
        view.needsDisplay = true
        #endif
    }

    #if os(iOS)
    public func makeUIView(context: Context) -> UIView { makeView(context: context) }
    public func updateUIView(_ view: UIView, context: Context) { update(view, context: context) }
    public static func dismantleUIView(_ view: UIView, coordinator: Coordinator) {
        MainActor.assumeIsolated {
            coordinator.cancelDelayedRedraws()
            coordinator.renderer?.detach()
            coordinator.motion?.stop()
        }
    }
    #else
    public func makeNSView(context: Context) -> NSView { makeView(context: context) }
    public func updateNSView(_ view: NSView, context: Context) { update(view, context: context) }
    public static func dismantleNSView(_ view: NSView, coordinator: Coordinator) {
        MainActor.assumeIsolated {
            coordinator.cancelDelayedRedraws()
            coordinator.renderer?.detach()
            coordinator.motion?.stop()
        }
    }
    #endif
}
