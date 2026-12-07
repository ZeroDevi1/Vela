import Dovi
import Foundation

/// 基于 `libdovi`（Rust `dovi_tool/dolby_vision`）的实时杜比视界 RPU 转换器。
///
/// 将蓝光双层 Profile 7 的 HEVC UNSPEC 62 RPU 实时改写为单层 Profile 8.1（mode 2：HDR10 兼容基础层、
/// 保留 L1/L2/L5/L6/L8 等逐帧动态色调映射元数据、重置映射曲线为无损透传、重算 CRC-32），
/// 配合 `PassthroughVideoDecode` 剥离 UNSPEC 63 增强层并重写 `dvvC`，让 Apple 硬件解码器直接点亮杜比视界。
enum DolbyVisionConverter {
    /// 将单帧 HEVC UNSPEC 62 NALU（以 `0x7C 0x01` 开头）转换为 Profile 8.1 UNSPEC 62 NALU。
    /// 解析或转换失败时返回 nil，调用方可丢弃该帧 RPU 以无损回退 HDR10 基础层而不中断解码。
    static func convertProfile7RPUTo81(_ data: UnsafePointer<UInt8>, length: Int) -> Data? {
        guard length > 2 else { return nil }
        guard let rpu = dovi_parse_unspec62_nalu(data, length) else { return nil }
        defer { dovi_rpu_free(rpu) }

        if dovi_rpu_get_error(rpu) != nil {
            return nil
        }
        // Mode 2: Convert RPU to Profile 8.1 compatible (no-op luma/chroma mapping, strip EL/NLQ).
        guard dovi_convert_rpu_with_mode(rpu, 2) == 0 else {
            return nil
        }
        guard let output = dovi_write_unspec62_nalu(rpu) else {
            return nil
        }
        defer { dovi_data_free(output) }

        guard let outBytes = output.pointee.data, output.pointee.len > 2 else {
            return nil
        }
        return Data(bytes: outBytes, count: output.pointee.len)
    }
}
