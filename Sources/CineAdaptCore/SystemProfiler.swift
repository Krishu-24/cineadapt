import AppKit
import CoreGraphics
import CoreMedia
import Foundation
import Metal
import VideoToolbox

public struct SystemProfiler {
    public init() {}

    @MainActor
    public func profile() -> SystemProfile {
        let processInfo = ProcessInfo.processInfo
        let os = processInfo.operatingSystemVersionString
        let architecture = Self.machineArchitecture()

        let metal = MTLCreateSystemDefaultDevice().map {
            MetalDeviceProfile(
                name: $0.name,
                registryID: $0.registryID,
                isLowPower: $0.isLowPower,
                isRemovable: $0.isRemovable,
                hasUnifiedMemory: $0.hasUnifiedMemory,
                recommendedMaxWorkingSetBytes: $0.recommendedMaxWorkingSetSize
            )
        }

        let displays = Self.displayProfiles()
        var unavailable: [String] = []
        if metal == nil { unavailable.append("Metal device (MTLCreateSystemDefaultDevice returned nil)") }
        if displays.isEmpty { unavailable.append("Active displays (no display API returned a display)") }
        if displays.contains(where: { $0.potentialEDRHeadroom == nil }) {
            unavailable.append("EDR headroom for displays not represented by NSScreen")
        }

        return SystemProfile(
            capturedAt: ISO8601DateFormatter().string(from: Date()),
            cpuArchitecture: Evidence(architecture, kind: .measured, detail: "uname(3) machine architecture"),
            physicalMemoryBytes: Evidence(processInfo.physicalMemory, kind: .apiReported, detail: "ProcessInfo.physicalMemory"),
            operatingSystem: Evidence(os, kind: .apiReported, detail: "ProcessInfo.operatingSystemVersionString"),
            metalDevice: metal,
            hardwareDecoders: Self.decoderCapabilities(),
            displays: displays,
            unavailableTelemetry: unavailable
        )
    }

    private static func machineArchitecture() -> String {
        var info = utsname()
        uname(&info)
        return withUnsafePointer(to: &info.machine) {
            $0.withMemoryRebound(to: CChar.self, capacity: 1) {
                String(cString: $0)
            }
        }
    }

    private static func decoderCapabilities() -> [CodecCapability] {
        [
            ("h264", kCMVideoCodecType_H264),
            ("hevc", kCMVideoCodecType_HEVC),
            ("vp9", fourCC("vp09")),
            ("av1", fourCC("av01")),
        ].map { name, codec in
            CodecCapability(codec: name, hardwareDecode: VTIsHardwareDecodeSupported(codec))
        }
    }

    private static func fourCC(_ text: String) -> CMVideoCodecType {
        text.utf8.reduce(0) { ($0 << 8) | UInt32($1) }
    }

    @MainActor
    private static func displayProfiles() -> [DisplayProfile] {
        let appKitDisplays = NSScreen.screens.compactMap { screen -> DisplayProfile? in
            guard let number = screen.deviceDescription[NSDeviceDescriptionKey("NSScreenNumber")] as? NSNumber else {
                return nil
            }
            let id = CGDirectDisplayID(number.uint32Value)
            let mode = CGDisplayCopyDisplayMode(id)
            let millimetres = CGDisplayScreenSize(id)
            let colorName = screen.colorSpace?.localizedName

            return DisplayProfile(
                name: screen.localizedName,
                displayID: id,
                isBuiltIn: CGDisplayIsBuiltin(id) != 0,
                pixelWidth: CGDisplayPixelsWide(id),
                pixelHeight: CGDisplayPixelsHigh(id),
                physicalWidthMillimetres: millimetres.width,
                physicalHeightMillimetres: millimetres.height,
                refreshRateHz: mode.flatMap { $0.refreshRate > 0 ? $0.refreshRate : nil },
                backingScaleFactor: screen.backingScaleFactor,
                colorSpaceName: colorName,
                currentEDRHeadroom: screen.maximumExtendedDynamicRangeColorComponentValue,
                potentialEDRHeadroom: screen.maximumPotentialExtendedDynamicRangeColorComponentValue,
                referenceEDRHeadroom: screen.maximumReferenceExtendedDynamicRangeColorComponentValue
            )
        }
        if !appKitDisplays.isEmpty { return appKitDisplays }

        var count: UInt32 = 0
        guard CGGetActiveDisplayList(0, nil, &count) == .success, count > 0 else { return [] }
        var ids = [CGDirectDisplayID](repeating: 0, count: Int(count))
        guard CGGetActiveDisplayList(count, &ids, &count) == .success else { return [] }
        return ids.prefix(Int(count)).map { id in
            let mode = CGDisplayCopyDisplayMode(id)
            let millimetres = CGDisplayScreenSize(id)
            return DisplayProfile(
                name: "Display \(id)",
                displayID: id,
                isBuiltIn: CGDisplayIsBuiltin(id) != 0,
                pixelWidth: CGDisplayPixelsWide(id),
                pixelHeight: CGDisplayPixelsHigh(id),
                physicalWidthMillimetres: millimetres.width,
                physicalHeightMillimetres: millimetres.height,
                refreshRateHz: mode.flatMap { $0.refreshRate > 0 ? $0.refreshRate : nil },
                backingScaleFactor: 1,
                colorSpaceName: nil,
                currentEDRHeadroom: nil,
                potentialEDRHeadroom: nil,
                referenceEDRHeadroom: nil
            )
        }
    }
}
