// The "Mirror Wall Stage" camera: a Media Foundation media source that Windows' Frame Server loads
// when an app (Teams, Zoom, the Camera app...) opens the camera. It shows what the app sends over
// the pipe. See https://learn.microsoft.com/windows-hardware/drivers/stream/frame-server-custom-media-source
#pragma once

#include "Common.h"

#include <mfapi.h>
#include <mferror.h>
#include <mfidl.h>
#include <ks.h>
#include <ksproxy.h>
#include <ksmedia.h>
#include <deque>

namespace mw {

class MediaSource;

enum class PixelFormat { Nv12, Yuy2 };

// The camera's one video stream: answers each RequestSample with the newest picture, 30 times a second.
class MediaStream : public IMFMediaStream2 {
public:
    explicit MediaStream(MediaSource *owner);

    HRESULT Initialize(IMFMediaType *const *types, DWORD typeCount);
    IMFStreamDescriptor *Descriptor() const { return descriptor_.Get(); }

    // The source forgets the stream (and the stream the source) when it shuts down.
    void Detach();
    HRESULT StartStreaming(IMFMediaType *type);
    void StopStreaming();
    void Shutdown();

    // IUnknown
    STDMETHODIMP QueryInterface(REFIID riid, void **object) override;
    STDMETHODIMP_(ULONG) AddRef() override;
    STDMETHODIMP_(ULONG) Release() override;

    // IMFMediaEventGenerator
    STDMETHODIMP GetEvent(DWORD flags, IMFMediaEvent **event) override;
    STDMETHODIMP BeginGetEvent(IMFAsyncCallback *callback, IUnknown *state) override;
    STDMETHODIMP EndGetEvent(IMFAsyncResult *result, IMFMediaEvent **event) override;
    STDMETHODIMP QueueEvent(MediaEventType type, REFGUID extendedType, HRESULT status, const PROPVARIANT *value) override;

    // IMFMediaStream
    STDMETHODIMP GetMediaSource(IMFMediaSource **source) override;
    STDMETHODIMP GetStreamDescriptor(IMFStreamDescriptor **descriptor) override;
    STDMETHODIMP RequestSample(IUnknown *token) override;

    // IMFMediaStream2
    STDMETHODIMP SetStreamState(MF_STREAM_STATE state) override;
    STDMETHODIMP GetStreamState(MF_STREAM_STATE *state) override;

private:
    ~MediaStream();
    static DWORD WINAPI PaceMain(LPVOID self);
    void Pace();
    void DeliverOne();
    HRESULT MakeSample(IUnknown *token, IMFSample **sample);

    volatile LONG refs_ = 1;
    Lock lock_;
    MediaSource *owner_;  // not owned; cleared by Detach
    Com<IMFStreamDescriptor> descriptor_;
    Com<IMFMediaEventQueue> queue_;
    MF_STREAM_STATE state_ = MF_STREAM_STATE_STOPPED;
    PixelFormat format_ = PixelFormat::Nv12;
    std::deque<Com<IUnknown>> tokens_;
    unsigned requests_ = 0;
    HANDLE pace_ = nullptr;
    HANDLE paceStop_ = nullptr;
    bool streaming_ = false;
    uint8_t *frame_ = nullptr;  // the picture being copied into a sample (pacing thread only)
    unsigned long long delivered_ = 0;
};

class MediaSource : public IMFMediaSourceEx, public IKsControl, public IMFGetService {
public:
    MediaSource();
    HRESULT Initialize();

    // IUnknown
    STDMETHODIMP QueryInterface(REFIID riid, void **object) override;
    STDMETHODIMP_(ULONG) AddRef() override;
    STDMETHODIMP_(ULONG) Release() override;

    // IMFMediaEventGenerator
    STDMETHODIMP GetEvent(DWORD flags, IMFMediaEvent **event) override;
    STDMETHODIMP BeginGetEvent(IMFAsyncCallback *callback, IUnknown *state) override;
    STDMETHODIMP EndGetEvent(IMFAsyncResult *result, IMFMediaEvent **event) override;
    STDMETHODIMP QueueEvent(MediaEventType type, REFGUID extendedType, HRESULT status, const PROPVARIANT *value) override;

    // IMFMediaSource
    STDMETHODIMP GetCharacteristics(DWORD *characteristics) override;
    STDMETHODIMP CreatePresentationDescriptor(IMFPresentationDescriptor **descriptor) override;
    STDMETHODIMP Start(IMFPresentationDescriptor *descriptor, const GUID *timeFormat, const PROPVARIANT *startPosition) override;
    STDMETHODIMP Stop() override;
    STDMETHODIMP Pause() override;
    STDMETHODIMP Shutdown() override;

    // IMFMediaSourceEx
    STDMETHODIMP GetSourceAttributes(IMFAttributes **attributes) override;
    STDMETHODIMP GetStreamAttributes(DWORD streamId, IMFAttributes **attributes) override;
    STDMETHODIMP SetD3DManager(IUnknown *manager) override;

    // IKsControl: no camera controls to offer.
    STDMETHODIMP KsProperty(PKSPROPERTY property, ULONG propertyLength, LPVOID data, ULONG dataLength, ULONG *bytesReturned) override;
    STDMETHODIMP KsMethod(PKSMETHOD method, ULONG methodLength, LPVOID data, ULONG dataLength, ULONG *bytesReturned) override;
    STDMETHODIMP KsEvent(PKSEVENT event, ULONG eventLength, LPVOID data, ULONG dataLength, ULONG *bytesReturned) override;

    // IMFGetService
    STDMETHODIMP GetService(REFGUID service, REFIID riid, LPVOID *object) override;

private:
    ~MediaSource();
    HRESULT CheckShutdown() const { return shutdown_ ? MF_E_SHUTDOWN : S_OK; }

    volatile LONG refs_ = 1;
    Lock lock_;
    bool shutdown_ = false;
    bool streamSelectedBefore_ = false;
    bool started_ = false;
    Com<IMFMediaEventQueue> queue_;
    Com<IMFAttributes> attributes_;
    Com<IMFPresentationDescriptor> presentation_;
    MediaStream *stream_ = nullptr;  // owned: one reference
};

// The class factory Frame Server asks for through DllGetClassObject.
class CameraFactory : public IClassFactory {
public:
    STDMETHODIMP QueryInterface(REFIID riid, void **object) override;
    STDMETHODIMP_(ULONG) AddRef() override { return 2; }
    STDMETHODIMP_(ULONG) Release() override { return 1; }
    STDMETHODIMP CreateInstance(IUnknown *outer, REFIID riid, void **object) override;
    STDMETHODIMP LockServer(BOOL lock) override;
};

}  // namespace mw
