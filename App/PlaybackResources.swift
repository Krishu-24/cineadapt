import Foundation

struct PlaybackResources {
    enum Pressure {
        case normal, warning, critical
    }

    let memory: UInt64
    let cpuCount: Int
    let thermal: ProcessInfo.ThermalState
    let lowPower: Bool
    let pressure: Pressure

    static func read(pressure: Pressure = .normal) -> Self {
        let host = ProcessInfo.processInfo
        return Self(memory: host.physicalMemory, cpuCount: host.activeProcessorCount,
                    thermal: host.thermalState, lowPower: host.isLowPowerModeEnabled, pressure: pressure)
    }

    var constrained: Bool {
        lowPower || thermal == .serious || thermal == .critical || pressure != .normal
    }

    private var hasHeadroom: Bool { memory >= 16 * 1_024 * 1_024 * 1_024 && cpuCount >= 8 }

    func readAhead(rebuffers: Int) -> Int64 {
        if constrained { return 1_000_000 }
        let baseline: Int64 = hasHeadroom && thermal == .nominal ? 1_800_000 : 1_500_000
        return baseline + Int64(max(0, min(rebuffers, 2))) * 300_000
    }

    func pendingByteLimit(bufferBelowMinimum: Bool) -> Int {
        if bufferBelowMinimum { return StreamPacket.maximumBytes }
        if constrained { return StreamPacket.maximumBytes / 2 }
        return hasHeadroom && thermal == .nominal ? StreamPacket.maximumBytes * 3 / 2 : StreamPacket.maximumBytes
    }

    func sdrFrameLimit(pixels: Int, reorderDepth: Int) -> Int {
        let largeFrame = pixels >= 3_840 * 2_160
        let desired: Int
        if pressure == .critical || thermal == .critical {
            desired = 4
        } else if largeFrame && (constrained || !hasHeadroom) {
            desired = 6
        } else {
            desired = 8
        }
        return min(8, max(desired, reorderDepth + 2))
    }

    func pumpInterval(working: Bool, clockRunning: Bool) -> TimeInterval {
        guard working else { return 0.20 }
        return constrained && clockRunning ? 0.033 : 0.025
    }

    var summary: String {
        var reasons: [String] = []
        if lowPower { reasons.append("Low Power Mode") }
        if thermal == .serious || thermal == .critical { reasons.append("thermal pressure") }
        if pressure != .normal { reasons.append("memory pressure") }
        return reasons.isEmpty ? "Adaptive buffering" : "Reduced background work · " + reasons.joined(separator: " · ")
    }
}
