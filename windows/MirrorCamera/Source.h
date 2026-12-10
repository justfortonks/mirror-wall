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
    // The newest picture from the app that was delivered, and when (only touched by the pacing thread).
    unsigned long long lastSequence_ = 0;
    long long lastDelivered_ = 0;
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


// What Windows creates for the camera's class: an activator that makes the media source. Windows'
// Start() asks the registered class for IMFActivate (and its attributes, which it sets and the source
// is meant to see: the camera's symbolic link, for one) before it will add the camera to the list.
class Activator : public IMFActivate {
public:
    Activator();
    HRESULT Initialize();

    // IUnknown
    STDMETHODIMP QueryInterface(REFIID riid, void **object) override;
    STDMETHODIMP_(ULONG) AddRef() override;
    STDMETHODIMP_(ULONG) Release() override;

    // IMFActivate
    STDMETHODIMP ActivateObject(REFIID riid, void **object) override;
    STDMETHODIMP ShutdownObject() override { return E_NOTIMPL; }
    STDMETHODIMP DetachObject() override { return E_NOTIMPL; }

    // IMFAttributes: a plain attribute store
    STDMETHODIMP GetItem(REFGUID key, PROPVARIANT *value) override { return store_->GetItem(key, value); }
    STDMETHODIMP GetItemType(REFGUID key, MF_ATTRIBUTE_TYPE *type) override { return store_->GetItemType(key, type); }
    STDMETHODIMP CompareItem(REFGUID key, REFPROPVARIANT value, BOOL *result) override { return store_->CompareItem(key, value, result); }
    STDMETHODIMP Compare(IMFAttributes *theirs, MF_ATTRIBUTES_MATCH_TYPE type, BOOL *result) override { return store_->Compare(theirs, type, result); }
    STDMETHODIMP GetUINT32(REFGUID key, UINT32 *value) override { return store_->GetUINT32(key, value); }
    STDMETHODIMP GetUINT64(REFGUID key, UINT64 *value) override { return store_->GetUINT64(key, value); }
    STDMETHODIMP GetDouble(REFGUID key, double *value) override { return store_->GetDouble(key, value); }
    STDMETHODIMP GetGUID(REFGUID key, GUID *value) override { return store_->GetGUID(key, value); }
    STDMETHODIMP GetStringLength(REFGUID key, UINT32 *length) override { return store_->GetStringLength(key, length); }
    STDMETHODIMP GetString(REFGUID key, LPWSTR value, UINT32 size, UINT32 *length) override { return store_->GetString(key, value, size, length); }
    STDMETHODIMP GetAllocatedString(REFGUID key, LPWSTR *value, UINT32 *length) override { return store_->GetAllocatedString(key, value, length); }
    STDMETHODIMP GetBlobSize(REFGUID key, UINT32 *size) override { return store_->GetBlobSize(key, size); }
    STDMETHODIMP GetBlob(REFGUID key, UINT8 *buffer, UINT32 size, UINT32 *used) override { return store_->GetBlob(key, buffer, size, used); }
    STDMETHODIMP GetAllocatedBlob(REFGUID key, UINT8 **buffer, UINT32 *size) override { return store_->GetAllocatedBlob(key, buffer, size); }
    STDMETHODIMP GetUnknown(REFGUID key, REFIID riid, LPVOID *object) override { return store_->GetUnknown(key, riid, object); }
    STDMETHODIMP SetItem(REFGUID key, REFPROPVARIANT value) override { return store_->SetItem(key, value); }
    STDMETHODIMP DeleteItem(REFGUID key) override { return store_->DeleteItem(key); }
    STDMETHODIMP DeleteAllItems() override { return store_->DeleteAllItems(); }
    STDMETHODIMP SetUINT32(REFGUID key, UINT32 value) override { return store_->SetUINT32(key, value); }
    STDMETHODIMP SetUINT64(REFGUID key, UINT64 value) override { return store_->SetUINT64(key, value); }
    STDMETHODIMP SetDouble(REFGUID key, double value) override { return store_->SetDouble(key, value); }
    STDMETHODIMP SetGUID(REFGUID key, REFGUID value) override { return store_->SetGUID(key, value); }
    STDMETHODIMP SetString(REFGUID key, LPCWSTR value) override { return store_->SetString(key, value); }
    STDMETHODIMP SetBlob(REFGUID key, const UINT8 *buffer, UINT32 size) override { return store_->SetBlob(key, buffer, size); }
    STDMETHODIMP SetUnknown(REFGUID key, IUnknown *object) override { return store_->SetUnknown(key, object); }
    STDMETHODIMP LockStore() override { return store_->LockStore(); }
    STDMETHODIMP UnlockStore() override { return store_->UnlockStore(); }
    STDMETHODIMP GetCount(UINT32 *count) override { return store_->GetCount(count); }
    STDMETHODIMP GetItemByIndex(UINT32 index, GUID *key, PROPVARIANT *value) override { return store_->GetItemByIndex(index, key, value); }
    STDMETHODIMP CopyAllItems(IMFAttributes *destination) override { return store_->CopyAllItems(destination); }

private:
    ~Activator();

    volatile LONG refs_ = 1;
    Com<IMFAttributes> store_;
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
