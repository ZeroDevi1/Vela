import Foundation
import ImageIO
import SwiftUI
import UniformTypeIdentifiers
import VelaCore
import VelaDesignSystem
#if os(iOS)
import Photos
#elseif os(macOS)
import AppKit
#endif

/// 保存图片到设备的执行结果。
public enum ImageSaveOutcome: Equatable, Sendable {
    case saved(String)
    case cancelled
    case permissionDenied
    case failed(String)
}

/// 跨 Apple 平台的图片保存服务：
/// - iOS / iPadOS（触摸设备）：写入系统「照片」图库（仅申请 `.addOnly` 权限）；非相册原生格式（如 WebP）自动无损转码。
/// - macOS（PC 设备）：弹出原生 `NSSavePanel` 保存到本地目录，默认定位到「图片」文件夹并推断原始格式后缀。
@MainActor
public enum ImageSaver {
    /// 菜单中展示的操作文案。
    public static var menuTitle: String {
        #if os(macOS)
        "保存图片…"
        #else
        "保存到相册"
        #endif
    }

    /// 媒体卡片上下文菜单中的封面保存文案。
    public static var coverMenuTitle: String {
        #if os(macOS)
        "保存封面图片…"
        #else
        "保存封面到相册"
        #endif
    }

    /// 从缓存或网络读取原图字节并保存到设备。
    public static func save(url: URL, suggestedName: String? = nil) async -> ImageSaveOutcome {
        guard let rawData = await ImagePipeline.shared.imageData(for: url), !rawData.isEmpty else {
            return .failed("无法获取图片数据")
        }
        #if os(iOS)
        return await saveToPhotos(rawData)
        #elseif os(macOS)
        return saveWithPanel(rawData, suggestedName: suggestedName)
        #endif
    }

    /// 保存图片并通过 `AppModel` 展示全局提示。
    public static func save(url: URL, suggestedName: String? = nil, app: AppModel) async {
        let outcome = await save(url: url, suggestedName: suggestedName)
        switch outcome {
        case .saved(let message):
            app.showToast(message, symbol: "checkmark.circle.fill")
        case .cancelled:
            break
        case .permissionDenied:
            app.showToast("无相册写入权限，请在系统设置中允许访问照片", symbol: "exclamationmark.triangle.fill", isError: true)
        case .failed(let message):
            app.showToast(message, symbol: "exclamationmark.triangle.fill", isError: true)
        }
    }

    /// 检测图片原始字节的 `UTType`；无法识别时回退 JPEG。
    nonisolated private static func detectImageType(from data: Data) -> UTType {
        if let source = CGImageSourceCreateWithData(data as CFData, nil),
           let identifier = CGImageSourceGetType(source) as String?,
           let type = UTType(identifier),
           type.conforms(to: .image) {
            return type
        }
        return .jpeg
    }

    nonisolated private static func fileExtension(for type: UTType) -> String {
        if let preferred = type.preferredFilenameExtension, !preferred.isEmpty {
            return preferred == "jpeg" ? "jpg" : preferred
        }
        return "jpg"
    }

    nonisolated private static func sanitizedBaseName(_ suggestedName: String?) -> String {
        let raw = suggestedName?.trimmingCharacters(in: .whitespacesAndNewlines) ?? ""
        let invalid = CharacterSet(charactersIn: "/:\\?%*|\"<>").union(.newlines)
        let cleaned = raw
            .components(separatedBy: invalid)
            .joined(separator: "_")
            .trimmingCharacters(in: CharacterSet(charactersIn: ". "))
        if !cleaned.isEmpty {
            return String(cleaned.prefix(80))
        }
        let formatter = DateFormatter()
        formatter.locale = Locale(identifier: "en_US_POSIX")
        formatter.dateFormat = "yyyyMMdd-HHmmss"
        return "Vela_\(formatter.string(from: .now))"
    }

    #if os(iOS)
    /// Photos 图库原生支持无损直存的图片格式。
    nonisolated private static let photosNativeTypes: Set<UTType> = [.jpeg, .png, .heic, .gif, .tiff]

    /// 显式脱离 `@MainActor`：Photos 在内部后台队列执行 `performChanges` 变更闭包，
    /// Swift 6 下若在 `@MainActor` 方法内直接构建该闭包，会插入主线程隔离断言导致保存时立即闪退。
    nonisolated private static func saveToPhotos(_ rawData: Data) async -> ImageSaveOutcome {
        let status = await PHPhotoLibrary.requestAuthorization(for: .addOnly)
        guard status == .authorized || status == .limited else {
            return .permissionDenied
        }
        let detected = detectImageType(from: rawData)
        let payload: Data
        let targetType: UTType
        if photosNativeTypes.contains(detected) {
            payload = rawData
            targetType = detected
        } else if let converted = transcodeForPhotos(rawData) {
            payload = converted.data
            targetType = converted.type
        } else {
            return .failed("不支持的图片格式")
        }

        let typeIdentifier = targetType.identifier
        do {
            try await PHPhotoLibrary.shared().performChanges {
                let options = PHAssetResourceCreationOptions()
                options.uniformTypeIdentifier = typeIdentifier
                PHAssetCreationRequest.forAsset().addResource(with: .photo, data: payload, options: options)
            }
            return .saved("已保存到相册")
        } catch {
            Log.app.error("图片保存到相册失败：\(error.localizedDescription, privacy: .public)")
            return .failed("保存失败：\(error.localizedDescription)")
        }
    }

    /// 将 WebP 等非相册原生格式转为 PNG（含透明通道）或高质量 JPEG。
    nonisolated private static func transcodeForPhotos(_ data: Data) -> (data: Data, type: UTType)? {
        guard let source = CGImageSourceCreateWithData(data as CFData, nil),
              let cgImage = CGImageSourceCreateImageAtIndex(source, 0, nil) else { return nil }
        let hasAlpha: Bool = switch cgImage.alphaInfo {
        case .first, .last, .premultipliedFirst, .premultipliedLast, .alphaOnly: true
        default: false
        }
        let targetType: UTType = hasAlpha ? .png : .jpeg
        let output = NSMutableData()
        guard let destination = CGImageDestinationCreateWithData(output, targetType.identifier as CFString, 1, nil) else {
            return nil
        }
        let options: CFDictionary? = targetType == .jpeg ? [kCGImageDestinationLossyCompressionQuality: 0.95] as CFDictionary : nil
        CGImageDestinationAddImage(destination, cgImage, options)
        guard CGImageDestinationFinalize(destination) else { return nil }
        return (output as Data, targetType)
    }
    #endif

    #if os(macOS)
    private static func saveWithPanel(_ rawData: Data, suggestedName: String?) -> ImageSaveOutcome {
        let detected = detectImageType(from: rawData)
        let ext = fileExtension(for: detected)
        let panel = NSSavePanel()
        panel.directoryURL = FileManager.default.urls(for: .picturesDirectory, in: .userDomainMask).first
        panel.nameFieldStringValue = "\(sanitizedBaseName(suggestedName)).\(ext)"
        panel.allowedContentTypes = [detected]
        panel.canCreateDirectories = true
        panel.isExtensionHidden = false

        guard panel.runModal() == .OK, let destination = panel.url else {
            return .cancelled
        }
        do {
            try rawData.write(to: destination, options: .atomic)
            return .saved("已保存到 \(destination.lastPathComponent)")
        } catch {
            Log.app.error("图片保存到磁盘失败：\(error.localizedDescription, privacy: .public)")
            return .failed("保存失败：\(error.localizedDescription)")
        }
    }
    #endif
}

/// 为任意图片视图附加「保存图片」上下文菜单（iOS/iPadOS 长按触发，macOS 右键触发）。
struct ImageSaveContextMenuModifier: ViewModifier {
    let url: URL?
    let suggestedName: String?
    let openPreviewLabel: String?
    let onOpenPreview: (() -> Void)?
    @Environment(AppModel.self) private var app

    func body(content: Content) -> some View {
        if let url {
            content.contextMenu {
                if let onOpenPreview {
                    Button(openPreviewLabel ?? "查看大图", systemImage: "arrow.up.left.and.arrow.down.right") {
                        onOpenPreview()
                    }
                }
                Button(ImageSaver.menuTitle, systemImage: "square.and.arrow.down") {
                    Task { await ImageSaver.save(url: url, suggestedName: suggestedName, app: app) }
                }
            }
        } else {
            content
        }
    }
}

extension View {
    func imageSaveContextMenu(
        url: URL?,
        suggestedName: String? = nil,
        openPreviewLabel: String? = nil,
        onOpenPreview: (() -> Void)? = nil
    ) -> some View {
        modifier(ImageSaveContextMenuModifier(
            url: url,
            suggestedName: suggestedName,
            openPreviewLabel: openPreviewLabel,
            onOpenPreview: onOpenPreview
        ))
    }
}
