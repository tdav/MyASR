#import <AVFoundation/AVFoundation.h>
#import <Carbon/Carbon.h>

typedef void (*Samples)(float *, int);
typedef void (*Action)(void);

@interface Recorder : NSObject<AVCaptureAudioDataOutputSampleBufferDelegate>
@property(nonatomic,strong) AVCaptureSession *session;
@property(nonatomic,strong) dispatch_queue_t queue;
@property(nonatomic) Samples samples;
@end
@implementation Recorder
- (void)captureOutput:(AVCaptureOutput *)output didOutputSampleBuffer:(CMSampleBufferRef)buffer
       fromConnection:(AVCaptureConnection *)connection {
    CMBlockBufferRef data = CMSampleBufferGetDataBuffer(buffer);
    if (!data) return;
    size_t size = CMBlockBufferGetDataLength(data);
    NSMutableData *pcm = [NSMutableData dataWithLength:size];
    if (CMBlockBufferCopyDataBytes(data, 0, size, pcm.mutableBytes) == noErr)
        self.samples(pcm.mutableBytes, (int)(size / sizeof(float)));
}
@end

void devices(void (*emit)(const char *, const char *)) {
    @autoreleasepool {
        for (AVCaptureDevice *dev in [AVCaptureDeviceDiscoverySession discoverySessionWithDeviceTypes:@[AVCaptureDeviceTypeMicrophone,AVCaptureDeviceTypeExternal] mediaType:AVMediaTypeAudio position:AVCaptureDevicePositionUnspecified].devices)
            emit(dev.uniqueID.UTF8String, dev.localizedName.UTF8String);
    }
}
void authorize(void (*done)(int)) {
    [AVCaptureDevice requestAccessForMediaType:AVMediaTypeAudio completionHandler:^(BOOL ok) { done(ok); }];
}
void *startAudio(const char *uid, Samples callback) {
    AVCaptureDevice *device = [AVCaptureDevice deviceWithUniqueID:@(uid)];
    if (!device) return NULL;
    AVCaptureDeviceInput *input = [AVCaptureDeviceInput deviceInputWithDevice:device error:NULL];
    Recorder *r = [Recorder new];
    r.session = [AVCaptureSession new];
    r.samples = callback;
    r.queue = dispatch_queue_create("MyASR.audio", DISPATCH_QUEUE_SERIAL);
    if (!input || ![r.session canAddInput:input]) return NULL;
    [r.session addInput:input];
    AVCaptureAudioDataOutput *out = [AVCaptureAudioDataOutput new];
    out.audioSettings = @{ AVFormatIDKey:@(kAudioFormatLinearPCM), AVSampleRateKey:@16000,
        AVNumberOfChannelsKey:@1, AVLinearPCMBitDepthKey:@32, AVLinearPCMIsFloatKey:@YES,
        AVLinearPCMIsBigEndianKey:@NO, AVLinearPCMIsNonInterleaved:@NO };
    [out setSampleBufferDelegate:r queue:r.queue];
    if (![r.session canAddOutput:out]) return NULL;
    [r.session addOutput:out];
    [r.session startRunning];
    return r.session.running ? (__bridge_retained void *)r : NULL;
}
void stopAudio(void *handle) {
    Recorder *r = (__bridge_transfer Recorder *)handle;
    [r.session stopRunning];
    dispatch_sync(r.queue, ^{});
}

static EventHotKeyRef keyRef;
static EventHandlerRef hook;
static OSStatus pressed(EventHandlerCallRef next, EventRef event, void *callback) {
    EventHotKeyID key;
    if (GetEventParameter(event,kEventParamDirectObject,typeEventHotKeyID,NULL,sizeof(key),NULL,&key)
            || key.signature != 'MyAS') return eventNotHandledErr;
    ((Action)callback)();
    return noErr;
}
void removeKey(void) {
    if (keyRef) UnregisterEventHotKey(keyRef);
    if (hook) RemoveEventHandler(hook);
    keyRef = NULL;
    hook = NULL;
}
int installKey(unsigned int code, unsigned int flags, Action callback) {
    removeKey();
    EventTypeSpec type = { kEventClassKeyboard, kEventHotKeyPressed };
    if (InstallApplicationEventHandler(pressed,1,&type,callback,&hook)) return 0;
    UInt32 mods = (flags & 1 ? optionKey : 0) | (flags & 2 ? controlKey : 0)
        | (flags & 4 ? shiftKey : 0) | (flags & 8 ? cmdKey : 0);
    EventHotKeyID key = { 'MyAS', 1 };
    if (RegisterEventHotKey(code, mods, key, GetApplicationEventTarget(), 0, &keyRef)) {
        removeKey();
        return 0;
    }
    return 1;
}
