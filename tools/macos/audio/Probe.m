#import <AVFoundation/AVFoundation.h>
#import <AudioToolbox/AudioToolbox.h>
#import <CoreAudio/CoreAudio.h>
#include <stdlib.h>
#include "Frames.h"

typedef enum { ProbeOk, ProbeUnsupported, ProbeError } ProbeResult;

static ProbeResult propertyFailure(OSStatus status)
{
    return status == kAudioHardwareUnknownPropertyError ||
           status == kAudioHardwareUnsupportedOperationError ? ProbeUnsupported : ProbeError;
}

// Read only stream list sizes. Use transient IDs solely to match the current default.
ProbeResult ProbeDevices(int input, int *count, int *defaultMatch, int *status)
{
    *count = *defaultMatch = 0;
    AudioObjectPropertyAddress addr = {
        input ? kAudioHardwarePropertyDefaultInputDevice : kAudioHardwarePropertyDefaultOutputDevice,
        kAudioObjectPropertyScopeGlobal, kAudioObjectPropertyElementMain
    };
    AudioDeviceID current = kAudioObjectUnknown;
    UInt32 size = sizeof(current);
    *status = AudioObjectGetPropertyData(kAudioObjectSystemObject, &addr, 0, NULL, &size, &current);
    if (*status) return propertyFailure(*status);
    if (size != sizeof(current)) return ProbeError;
    if (current != kAudioObjectUnknown) *defaultMatch = -1;

    addr.mSelector = kAudioHardwarePropertyDevices;
    *status = AudioObjectGetPropertyDataSize(kAudioObjectSystemObject, &addr, 0, NULL, &size);
    if (*status) return propertyFailure(*status);
    if (!size) return ProbeOk;
    if (size % sizeof(AudioDeviceID)) return ProbeError;
    UInt32 capacity = size;
    AudioDeviceID *ids = malloc(capacity);
    if (!ids) return ProbeError;
    *status = AudioObjectGetPropertyData(kAudioObjectSystemObject, &addr, 0, NULL, &size, ids);
    if (!*status && (size > capacity || size % sizeof(AudioDeviceID))) {
        free(ids);
        return ProbeError;
    }

    addr.mSelector = kAudioDevicePropertyStreams;
    addr.mScope = input ? kAudioDevicePropertyScopeInput : kAudioDevicePropertyScopeOutput;
    for (UInt32 i = 0; !*status && i < size / sizeof(AudioDeviceID); i++) {
        UInt32 bytes = 0;
        *status = AudioObjectGetPropertyDataSize(ids[i], &addr, 0, NULL, &bytes);
        if (!*status && bytes % sizeof(AudioStreamID)) {
            free(ids);
            return ProbeError;
        }
        if (!*status && bytes) {
            (*count)++;
            if (current != kAudioObjectUnknown && ids[i] == current) *defaultMatch = 1;
        }
    }
    free(ids);
    return *status ? propertyFailure(*status) : ProbeOk;
}

static ProbeResult engineFailure(NSError *error, int64_t *status)
{
    *status = error.code;
    return [error.domain isEqualToString:NSOSStatusErrorDomain] &&
           error.code == kAudioUnitErr_FormatNotSupported ? ProbeUnsupported : ProbeError;
}

ProbeResult ProbeRender(const float *left, const float *right, int frames, int rate,
                        int *consumed, int *rendered, int64_t *status)
{
    *consumed = *rendered = 0;
    *status = 0;
    @autoreleasepool {
        const AVAudioFrameCount block = 512;
        AVAudioFormat *format = [[AVAudioFormat alloc] initStandardFormatWithSampleRate:rate channels:2];
        AVAudioEngine *engine = [AVAudioEngine new];
        NSError *error = nil;
        if (!format || !engine) return ProbeError;
        if (![engine enableManualRenderingMode:AVAudioEngineManualRenderingModeOffline
                                        format:format maximumFrameCount:block error:&error])
            return engineFailure(error, status);

        __block int cursor = 0;
        AVAudioSourceNode *source = [[AVAudioSourceNode alloc] initWithFormat:format
            renderBlock:^OSStatus(BOOL *silent, const AudioTimeStamp *time, AVAudioFrameCount n,
                                  AudioBufferList *buffers) {
                if (!buffers || buffers->mNumberBuffers != 2 || n > block)
                    return kAudio_ParamError;
                AudioBuffer *b = buffers->mBuffers;
                if (b[0].mDataByteSize < n * sizeof(float) || b[1].mDataByteSize < n * sizeof(float) ||
                    !supplyStereo(left, right, frames, &cursor, b[0].mData, b[1].mData, n))
                    return kAudio_ParamError;
                if (silent) *silent = YES;
                return noErr;
            }];
        AVAudioPCMBuffer *pcm = [[AVAudioPCMBuffer alloc] initWithPCMFormat:format frameCapacity:block];
        if (!source || !pcm || pcm.format.channelCount != 2 || pcm.format.isInterleaved) return ProbeError;
        [engine attachNode:source];
        [engine connect:source to:engine.mainMixerNode format:format];

        // Never start a hardware graph, even if the request above unexpectedly changed mode.
        if (![engine isInManualRenderingMode] ||
            engine.manualRenderingMode != AVAudioEngineManualRenderingModeOffline) return ProbeError;
        if (![engine startAndReturnError:&error]) return engineFailure(error, status);
        ProbeResult result = ProbeOk;
        while (*rendered < frames) {
            AVAudioFrameCount n = MIN(block, (AVAudioFrameCount)(frames - *rendered));
            AVAudioEngineManualRenderingStatus step = [engine renderOffline:n toBuffer:pcm error:&error];
            if (step != AVAudioEngineManualRenderingStatusSuccess) {
                result = engineFailure(error, status);
                if (!error) *status = step;
                break;
            }
            float *const *data = pcm.floatChannelData;
            if (!data || !acceptSilence(data[0], data[1], n, pcm.frameLength)) {
                result = ProbeError;
                break;
            }
            *rendered += (int)pcm.frameLength;
        }
        [engine stop];
        *consumed = cursor;
        return result == ProbeOk && cursor != frames ? ProbeError : result;
    }
}
