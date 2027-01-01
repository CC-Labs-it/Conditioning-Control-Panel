import AVFoundation

// One constant colour, no audio track. Fit the Home reporter's player size threshold.
let file = URL(fileURLWithPath: CommandLine.arguments[1])
let writer = try AVAssetWriter(outputURL: file, fileType: .mp4)
let input = AVAssetWriterInput(mediaType: .video, outputSettings: [
    AVVideoCodecKey: AVVideoCodecType.h264, AVVideoWidthKey: 320, AVVideoHeightKey: 180
])
let frames = AVAssetWriterInputPixelBufferAdaptor(assetWriterInput: input,
    sourcePixelBufferAttributes: [kCVPixelBufferPixelFormatTypeKey as String: kCVPixelFormatType_32BGRA,
        kCVPixelBufferWidthKey as String: 320, kCVPixelBufferHeightKey as String: 180])
writer.add(input)
guard writer.startWriting() else { exit(2) }
writer.startSession(atSourceTime: .zero)
var pixel: CVPixelBuffer?
guard let pool = frames.pixelBufferPool,
      CVPixelBufferPoolCreatePixelBuffer(nil, pool, &pixel) == kCVReturnSuccess,
      let buffer = pixel else { exit(3) }
CVPixelBufferLockBaseAddress(buffer, [])
let base = CVPixelBufferGetBaseAddress(buffer)!
for row in 0..<180 {
    let line = base.advanced(by: row * CVPixelBufferGetBytesPerRow(buffer))
    line.assumingMemoryBound(to: UInt32.self).initialize(repeating: 0xff41677a, count: 320)
}
CVPixelBufferUnlockBaseAddress(buffer, [])
for i in 0..<80 {
    while !input.isReadyForMoreMediaData {
        guard writer.status == .writing else { exit(4) }
        Thread.sleep(forTimeInterval: 0.01)
    }
    guard frames.append(buffer, withPresentationTime: CMTime(value: Int64(i), timescale: 10)) else { exit(5) }
}
input.markAsFinished()
let done = DispatchSemaphore(value: 0)
writer.finishWriting { done.signal() }
guard done.wait(timeout: .now() + 10) == .success, writer.status == .completed else { exit(6) }
