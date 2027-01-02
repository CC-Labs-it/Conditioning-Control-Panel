#import <AVFoundation/AVFoundation.h>
#import <UniformTypeIdentifiers/UniformTypeIdentifiers.h>
#include <stdint.h>

// Tiny fragmented movie in memory, no files, microphone, audio track or playback.
// The two groups of independent frames make both paused seeks easy to identify.
@interface Segments : NSObject <AVAssetWriterDelegate>
@property(nonatomic, strong) NSMutableData *bytes;
@end

@implementation Segments
- (void)assetWriter:(AVAssetWriter *)writer didOutputSegmentData:(NSData *)data
        segmentType:(AVAssetSegmentType)type
{
    (void)writer;
    (void)type;
    @synchronized (self) {
        if (data.length > 262144 - self.bytes.length) self.bytes = nil;
        else [self.bytes appendData:data];
    }
}
@end

static BOOL append(AVAssetWriterInputPixelBufferAdaptor *frames, int i)
{
    CVPixelBufferRef buffer = NULL;
    if (!frames.pixelBufferPool ||
        CVPixelBufferPoolCreatePixelBuffer(NULL, frames.pixelBufferPool, &buffer) != kCVReturnSuccess)
        return NO;
    BOOL ok = NO;
    if (CVPixelBufferLockBaseAddress(buffer, 0) == kCVReturnSuccess) {
        uint8_t *base = CVPixelBufferGetBaseAddress(buffer);
        size_t stride = CVPixelBufferGetBytesPerRow(buffer);
        if (base && stride >= 256 && CVPixelBufferGetHeight(buffer) == 64) {
            for (int y = 0; y < 64; y++) {
                uint32_t *p = (uint32_t *)(base + y * stride);
                for (int x = 0; x < 64; x++) p[x] = i < 4 ? 0xff4d7c8f : 0xffa5936f;
            }
            ok = YES;
        }
        CVPixelBufferUnlockBaseAddress(buffer, 0);
        if (ok) ok = [frames appendPixelBuffer:buffer withPresentationTime:CMTimeMake(i, 4)];
    }
    CVPixelBufferRelease(buffer);
    return ok;
}

NSData *silentMovie(void)
{
    @try {
        Segments *sink = [Segments new];
        sink.bytes = [NSMutableData data];
        AVAssetWriter *writer = [[AVAssetWriter alloc] initWithContentType:UTTypeMPEG4Movie];
        writer.delegate = sink;
        writer.outputFileTypeProfile = AVFileTypeProfileMPEG4AppleHLS;
        writer.preferredOutputSegmentInterval = CMTimeMake(2, 1);
        writer.initialSegmentStartTime = kCMTimeZero;
        AVAssetWriterInput *track = [AVAssetWriterInput assetWriterInputWithMediaType:AVMediaTypeVideo
            outputSettings:@{AVVideoCodecKey:AVVideoCodecTypeH264, AVVideoWidthKey:@64, AVVideoHeightKey:@64,
                AVVideoCompressionPropertiesKey:@{AVVideoMaxKeyFrameIntervalKey:@1, AVVideoAllowFrameReorderingKey:@NO}}];
        AVAssetWriterInputPixelBufferAdaptor *frames = [AVAssetWriterInputPixelBufferAdaptor
            assetWriterInputPixelBufferAdaptorWithAssetWriterInput:track sourcePixelBufferAttributes:@{
                (__bridge NSString *)kCVPixelBufferPixelFormatTypeKey:@(kCVPixelFormatType_32BGRA),
                (__bridge NSString *)kCVPixelBufferWidthKey:@64, (__bridge NSString *)kCVPixelBufferHeightKey:@64}];
        if (![writer canAddInput:track]) return nil;
        [writer addInput:track];
        if (![writer startWriting]) return nil;
        [writer startSessionAtSourceTime:kCMTimeZero];
        double deadline = NSProcessInfo.processInfo.systemUptime + 3;
        for (int i = 0; i < 8; i++) {
            while (!track.readyForMoreMediaData && writer.status == AVAssetWriterStatusWriting &&
                   NSProcessInfo.processInfo.systemUptime < deadline)
                [NSThread sleepForTimeInterval:0.01];
            if (!track.readyForMoreMediaData || !append(frames, i)) {
                [writer cancelWriting];
                return nil;
            }
        }
        [writer endSessionAtSourceTime:CMTimeMake(2, 1)];
        [track markAsFinished];
        dispatch_semaphore_t done = dispatch_semaphore_create(0);
        [writer finishWritingWithCompletionHandler:^{ dispatch_semaphore_signal(done); }];
        if (dispatch_semaphore_wait(done, dispatch_time(DISPATCH_TIME_NOW, 3 * NSEC_PER_SEC)) ||
            writer.status != AVAssetWriterStatusCompleted) return nil;
        @synchronized (sink) { return sink.bytes.length ? [sink.bytes copy] : nil; }
    }
    @catch (NSException *exception) { (void)exception; return nil; }
}
