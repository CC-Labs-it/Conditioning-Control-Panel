import Foundation
import CoreGraphics
import CoreMedia
import CoreVideo
import ScreenCaptureKit

// The caller only checks an existing system grant. Never open a permission dialog.
@_cdecl("ccp_desktop_allowed")
public func desktopAllowed() -> Int32 {
    guard getenv("CCP_USERDATA_DIR") == nil, getenv("CI") == nil,
          getenv("GITHUB_ACTIONS") == nil else { return 0 }
    return CGPreflightScreenCaptureAccess() ? 1 : 0
}

// Keep just the latest small opaque frame in memory. A stream represents exactly
// one requested monitor and never includes audio, the pointer or CCP's windows.
private final class DesktopStream: NSObject, SCStreamOutput, SCStreamDelegate, @unchecked Sendable {
    private let width: Int, height: Int
    private let gate = NSLock()
    private var stopped = false
    private var active: SCStream?
    private var latest: CVPixelBuffer?
    private let delivery = DispatchQueue(label: "ccp.capture", qos: .userInitiated)

    init(width: Int, height: Int) {
        self.width = width
        self.height = height
        super.init()
    }

    private func live() -> Bool {
        gate.lock()
        defer { gate.unlock() }
        return !stopped
    }

    private func keep(_ stream: SCStream) -> Bool {
        gate.lock()
        defer { gate.unlock() }
        if stopped { return false }
        active = stream
        return true
    }

    func start(displayID: CGDirectDisplayID, excludingPID: Int32) {
        Task {
            do {
                guard live(), desktopAllowed() == 1 else { stop(); return }
                let content = try await SCShareableContent.excludingDesktopWindows(false, onScreenWindowsOnly: true)
                let own = content.applications.filter { $0.processID == excludingPID }
                guard live(), !own.isEmpty,
                      let display = content.displays.first(where: { $0.displayID == displayID }) else {
                    stop()
                    return
                }
                let filter = SCContentFilter(display: display, excludingApplications: own, exceptingWindows: [])
                let config = SCStreamConfiguration()
                config.width = width
                config.height = height
                config.scalesToFit = true
                config.pixelFormat = kCVPixelFormatType_32BGRA
                config.showsCursor = false
                config.capturesAudio = false
                config.captureMicrophone = false
                config.minimumFrameInterval = CMTime(value: 1, timescale: 30)
                config.queueDepth = 3
                let stream = SCStream(filter: filter, configuration: config, delegate: self)
                try stream.addStreamOutput(self, type: .screen, sampleHandlerQueue: delivery)
                guard live(), desktopAllowed() == 1 else { stop(); return }
                try await stream.startCapture()
                if !keep(stream) { try? await stream.stopCapture() }
            } catch { stop() }
        }
    }

    func stream(_ stream: SCStream, didStopWithError error: Error) { stop() }

    func stream(_ stream: SCStream, didOutputSampleBuffer sample: CMSampleBuffer, of type: SCStreamOutputType) {
        guard type == .screen, sample.isValid,
              let info = CMSampleBufferGetSampleAttachmentsArray(sample, createIfNecessary: false)
                as? [[SCStreamFrameInfo: Any]],
              let code = info.first?[.status] as? Int, let status = SCFrameStatus(rawValue: code) else { return }
        if status == .idle || status == .started { return }
        guard status == .complete, let buffer = CMSampleBufferGetImageBuffer(sample),
              CVPixelBufferGetPixelFormatType(buffer) == kCVPixelFormatType_32BGRA,
              CVPixelBufferGetWidth(buffer) == width, CVPixelBufferGetHeight(buffer) == height else {
            stop()
            return
        }
        gate.lock()
        if !stopped { latest = buffer }
        gate.unlock()
    }

    func status() -> Int32 {
        gate.lock()
        defer { gate.unlock() }
        if stopped { return -1 }
        return latest == nil ? 0 : 1
    }

    // 0 while starting, 1 for a copied frame, -1 once capture has ended.
    func copy(to output: UnsafeMutableRawPointer, capacity: Int) -> Int32 {
        gate.lock()
        let ended = stopped
        let image = latest
        gate.unlock()
        if ended { return -1 }
        guard let image = image else { return 0 }
        let row = width * 4
        guard capacity >= row * height,
              CVPixelBufferLockBaseAddress(image, .readOnly) == kCVReturnSuccess else { return -1 }
        defer { CVPixelBufferUnlockBaseAddress(image, .readOnly) }
        let stride = CVPixelBufferGetBytesPerRow(image)
        guard stride >= row, let source = CVPixelBufferGetBaseAddress(image) else { return -1 }
        for y in 0..<height {
            output.advanced(by: y * row).copyMemory(from: source.advanced(by: y * stride), byteCount: row)
        }
        return live() ? 1 : -1
    }

    func stop() {
        gate.lock()
        stopped = true
        latest = nil
        let stream = active
        active = nil
        gate.unlock()
        stream?.stopCapture(completionHandler: { _ in })
    }
}

@_cdecl("ccp_desktop_start")
public func desktopStart(_ displayID: UInt32, _ width: Int32, _ height: Int32, _ excludingPID: Int32) -> UnsafeMutableRawPointer? {
    guard excludingPID == getpid(), displayID != 0, width >= 2, height >= 2,
          Int(width) * Int(height) <= 16_777_216 else { return nil }
    let stream = DesktopStream(width: Int(width), height: Int(height))
    stream.start(displayID: displayID, excludingPID: excludingPID)
    return Unmanaged.passRetained(stream).toOpaque()
}

@_cdecl("ccp_desktop_status")
public func desktopStatus(_ handle: UnsafeMutableRawPointer) -> Int32 {
    Unmanaged<DesktopStream>.fromOpaque(handle).takeUnretainedValue().status()
}

@_cdecl("ccp_desktop_copy")
public func desktopCopy(_ handle: UnsafeMutableRawPointer, _ output: UnsafeMutableRawPointer, _ capacity: Int32) -> Int32 {
    Unmanaged<DesktopStream>.fromOpaque(handle).takeUnretainedValue().copy(to: output, capacity: Int(capacity))
}

@_cdecl("ccp_desktop_stop")
public func desktopStop(_ handle: UnsafeMutableRawPointer) {
    Unmanaged<DesktopStream>.fromOpaque(handle).takeRetainedValue().stop()
}
