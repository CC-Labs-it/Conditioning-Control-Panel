import AVFoundation

// A ten-second moving bar made locally with no audio, source files or external encoder.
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
for i in 0..<250 {
    while !input.isReadyForMoreMediaData {
        guard writer.status == .writing else { exit(4) }
        Thread.sleep(forTimeInterval: 0.01)
    }
    var pixel: CVPixelBuffer?
    guard let pool = frames.pixelBufferPool,
          CVPixelBufferPoolCreatePixelBuffer(nil, pool, &pixel) == kCVReturnSuccess,
          let buffer = pixel else { exit(3) }
    CVPixelBufferLockBaseAddress(buffer, [])
    let base = CVPixelBufferGetBaseAddress(buffer)!
    for row in 0..<180 {
        let line = base.advanced(by: row * CVPixelBufferGetBytesPerRow(buffer))
        let pixels = line.assumingMemoryBound(to: UInt32.self)
        for x in 0..<320 {
            let stripe = (x + 320 - i) % 320
            pixels[x] = stripe < 48 ? 0xff6cccc4 : (row < 90 ? 0xff383069 : 0xff21234a)
        }
    }
    CVPixelBufferUnlockBaseAddress(buffer, [])
    guard frames.append(buffer, withPresentationTime: CMTime(value: Int64(i), timescale: 25)) else { exit(5) }
}
input.markAsFinished()
let done = DispatchSemaphore(value: 0)
writer.finishWriting { done.signal() }
guard done.wait(timeout: .now() + 10) == .success, writer.status == .completed else { exit(6) }
