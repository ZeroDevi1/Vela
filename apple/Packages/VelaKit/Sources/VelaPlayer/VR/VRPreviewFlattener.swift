import CoreGraphics
import Foundation
import simd

/// 拖动预览帧的 VR 转平面：把预览缩略图按当前视角反投影成与主画面一致的平面画面。
///
/// 对同一视角与分辨率缓存采样 LUT（仅重用 2 组），并采用定点双线性插值，
/// 避免拖动连续预览帧时重复执行数万次三角函数与浮点运算。
public enum VRPreviewFlattener {
    private struct MapKey: Hashable {
        let srcWidth: Int
        let srcHeight: Int
        let outWidth: Int
        let outHeight: Int
        let layout: VRLayout
        let view: VRViewState
    }

    private struct Sample {
        let i00: Int32
        let i10: Int32
        let i01: Int32
        let i11: Int32
        let wx: UInt16
        let wy: UInt16
    }

    private struct LUT {
        let key: MapKey
        let samples: [Sample]
    }

    private final class LUTCache: @unchecked Sendable {
        private let lock = NSLock()
        private var entries: [LUT] = []

        func lookup(for key: MapKey) -> [Sample] {
            if let hit = lock.withLock({ entries.first(where: { $0.key == key }) }) {
                return hit.samples
            }
            let built = buildLUT(for: key)
            lock.withLock {
                entries.removeAll { $0.key == key }
                entries.append(LUT(key: key, samples: built))
                if entries.count > 2 {
                    entries.removeFirst()
                }
            }
            return built
        }

        private func buildLUT(for key: MapKey) -> [Sample] {
            let srcWidth = key.srcWidth
            let srcHeight = key.srcHeight
            let outWidth = key.outWidth
            let outHeight = key.outHeight
            let aspect = Double(outWidth) / Double(outHeight)
            let tanHalf = tan(VRProjection.radians(key.view.outputFOV) / 2) / max(aspect, 1)
            let sx = aspect * tanHalf
            let sy = tanHalf

            let yaw = VRProjection.radians(key.view.yaw)
            let pitch = VRProjection.radians(key.view.pitch)
            let cy = cos(yaw), syYaw = sin(yaw)
            let cp = cos(pitch), sp = sin(pitch)

            let col0 = SIMD3(sx * cy, 0, -sx * syYaw)
            let col1 = SIMD3(-sy * sp * syYaw, sy * cp, -sy * sp * cy)
            let col2 = SIMD3(cp * syYaw, sp, cp * cy)

            let sourceFOV = key.layout.projection == .equirect ? 360.0 : max(Double(key.layout.inputFOV), 1)
            let invSourceFOVRad = 1 / VRProjection.radians(sourceFOV)
            let invPi = 1 / Double.pi
            let uvScaleX: Double = key.layout.stereo == .sideBySide ? 0.5 : 1
            let uvScaleY: Double = key.layout.stereo == .topBottom ? 0.5 : 1

            let maxX = Double(srcWidth - 1)
            let maxY = Double(srcHeight - 1)
            var samples = [Sample]()
            samples.reserveCapacity(outWidth * outHeight)

            for y in 0..<outHeight {
                // NDC 的 y 向上，位图行从上往下。
                let ndcY = 1 - (Double(y) + 0.5) / Double(outHeight) * 2
                let rowBase = col1 * ndcY + col2
                for x in 0..<outWidth {
                    let ndcX = (Double(x) + 0.5) / Double(outWidth) * 2 - 1
                    let look = simd_normalize(col0 * ndcX + rowBase)

                    var u: Double
                    var v: Double
                    switch key.layout.projection {
                    case .fisheye:
                        let theta = acos(min(max(look.z, -1), 1))
                        let r = theta * invSourceFOVRad
                        let mag = hypot(look.x, look.y)
                        if mag > 1e-6 {
                            u = (look.x / mag) * r + 0.5
                            v = 1 - ((look.y / mag) * r + 0.5)
                        } else {
                            u = 0.5
                            v = 0.5
                        }
                    case .halfEquirect, .equirect:
                        let lon = atan2(look.x, look.z)
                        let lat = asin(min(max(look.y, -1), 1))
                        u = lon * invSourceFOVRad + 0.5
                        v = 0.5 - lat * invPi
                    }

                    guard u >= 0, u <= 1, v >= 0, v <= 1 else {
                        samples.append(Sample(i00: -1, i10: 0, i01: 0, i11: 0, wx: 0, wy: 0))
                        continue
                    }

                    let fx = u * uvScaleX * maxX
                    let fy = v * uvScaleY * maxY
                    let x0 = Int(fx)
                    let y0 = Int(fy)
                    let x1 = min(x0 + 1, srcWidth - 1)
                    let y1 = min(y0 + 1, srcHeight - 1)
                    let wx = UInt16(((fx - Double(x0)) * 256).rounded())
                    let wy = UInt16(((fy - Double(y0)) * 256).rounded())
                    let row0 = y0 * srcWidth
                    let row1 = y1 * srcWidth
                    samples.append(Sample(
                        i00: Int32((row0 + x0) * 4),
                        i10: Int32((row0 + x1) * 4),
                        i01: Int32((row1 + x0) * 4),
                        i11: Int32((row1 + x1) * 4),
                        wx: wx,
                        wy: wy
                    ))
                }
            }
            return samples
        }
    }

    private static let lutCache = LUTCache()

    /// - Parameter outputSize: 输出像素尺寸，宽高比应与预览框一致。
    public static func flatten(_ image: CGImage, layout: VRLayout, view: VRViewState, outputSize: CGSize) -> CGImage? {
        let srcWidth = image.width, srcHeight = image.height
        let outWidth = Int(outputSize.width.rounded()), outHeight = Int(outputSize.height.rounded())
        guard srcWidth > 1, srcHeight > 1, outWidth > 0, outHeight > 0 else { return nil }

        let colorSpace = CGColorSpaceCreateDeviceRGB()
        let bitmapInfo = CGImageAlphaInfo.noneSkipLast.rawValue | CGBitmapInfo.byteOrder32Big.rawValue
        var source = [UInt8](repeating: 0, count: srcWidth * srcHeight * 4)
        let drawn = source.withUnsafeMutableBytes { buffer -> Bool in
            guard let context = CGContext(
                data: buffer.baseAddress, width: srcWidth, height: srcHeight, bitsPerComponent: 8,
                bytesPerRow: srcWidth * 4, space: colorSpace, bitmapInfo: bitmapInfo
            ) else { return false }
            context.draw(image, in: CGRect(x: 0, y: 0, width: srcWidth, height: srcHeight))
            return true
        }
        guard drawn else { return nil }

        let key = MapKey(
            srcWidth: srcWidth, srcHeight: srcHeight,
            outWidth: outWidth, outHeight: outHeight,
            layout: layout, view: view
        )
        let samples = lutCache.lookup(for: key)

        var output = [UInt8](repeating: 0, count: outWidth * outHeight * 4)
        source.withUnsafeBufferPointer { src in
            output.withUnsafeMutableBufferPointer { dst in
                guard let srcPtr = src.baseAddress, let dstPtr = dst.baseAddress else { return }
                let total = outWidth * outHeight
                for index in 0..<total {
                    let sample = samples[index]
                    let target = index * 4
                    dstPtr[target + 3] = 255
                    let i00 = Int(sample.i00)
                    guard i00 >= 0 else { continue }
                    let i10 = Int(sample.i10)
                    let i01 = Int(sample.i01)
                    let i11 = Int(sample.i11)
                    let wx = Int(sample.wx)
                    let wy = Int(sample.wy)
                    let invWx = 256 - wx
                    let invWy = 256 - wy
                    let w00 = invWx * invWy
                    let w10 = wx * invWy
                    let w01 = invWx * wy
                    let w11 = wx * wy
                    for channel in 0..<3 {
                        let sum = Int(srcPtr[i00 + channel]) * w00
                            + Int(srcPtr[i10 + channel]) * w10
                            + Int(srcPtr[i01 + channel]) * w01
                            + Int(srcPtr[i11 + channel]) * w11
                        dstPtr[target + channel] = UInt8((sum + 32_768) >> 16)
                    }
                }
            }
        }
        guard let provider = CGDataProvider(data: Data(output) as CFData) else { return nil }
        return CGImage(
            width: outWidth, height: outHeight, bitsPerComponent: 8, bitsPerPixel: 32, bytesPerRow: outWidth * 4,
            space: colorSpace, bitmapInfo: CGBitmapInfo(rawValue: bitmapInfo), provider: provider,
            decode: nil, shouldInterpolate: true, intent: .defaultIntent
        )
    }
}
