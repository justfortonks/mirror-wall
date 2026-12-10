#include "Source.h"

#include "Feed.h"

#include <objbase.h>
#include <propidl.h>
#include <new>

#ifndef CREATE_WAITABLE_TIMER_HIGH_RESOLUTION
#define CREATE_WAITABLE_TIMER_HIGH_RESOLUTION 0x00000002
#endif

namespace mw {

// MARK: Pieces of Media Foundation that only exist on newer Windows, found when needed so that the
// DLL still loads on Windows 10 (where the app then offers no camera).

typedef HRESULT(WINAPI *CreateSensorProfileCollectionFn)(IMFSensorProfileCollection **);
typedef HRESULT(WINAPI *CreateSensorProfileFn)(REFGUID, UINT32, LPCWSTR, IMFSensorProfile **);

static const GUID kPinNameVideoCapture = {0xfb6c4281, 0x0353, 0x11d1, {0x90, 0x5f, 0x00, 0x00, 0xc0, 0xcc, 0x16, 0xba}};

static HRESULT MakeType(const GUID &subtype, UINT32 stride, UINT32 sampleSize, IMFMediaType **result) {
    Com<IMFMediaType> type;
    HRESULT hr = MFCreateMediaType(type.Put());
    if (FAILED(hr)) return hr;
    type->SetGUID(MF_MT_MAJOR_TYPE, MFMediaType_Video);
    type->SetGUID(MF_MT_SUBTYPE, subtype);
    MFSetAttributeSize(type.Get(), MF_MT_FRAME_SIZE, kWidth, kHeight);
    MFSetAttributeRatio(type.Get(), MF_MT_FRAME_RATE, kFramesPerSecond, 1);
    MFSetAttributeRatio(type.Get(), MF_MT_FRAME_RATE_RANGE_MAX, kFramesPerSecond, 1);
    MFSetAttributeRatio(type.Get(), MF_MT_FRAME_RATE_RANGE_MIN, kFramesPerSecond, 1);
    MFSetAttributeRatio(type.Get(), MF_MT_PIXEL_ASPECT_RATIO, 1, 1);
    type->SetUINT32(MF_MT_INTERLACE_MODE, MFVideoInterlace_Progressive);
    type->SetUINT32(MF_MT_ALL_SAMPLES_INDEPENDENT, TRUE);
    type->SetUINT32(MF_MT_DEFAULT_STRIDE, stride);
    type->SetUINT32(MF_MT_SAMPLE_SIZE, sampleSize);
    type->SetUINT32(MF_MT_VIDEO_NOMINAL_RANGE, MFNominalRange_16_235);
    type->SetUINT32(MF_MT_YUV_MATRIX, MFVideoTransferMatrix_BT709);
    type->SetUINT32(MF_MT_VIDEO_PRIMARIES, MFVideoPrimaries_BT709);
    type->SetUINT32(MF_MT_TRANSFER_FUNCTION, MFVideoTransFunc_709);
    *result = type.Detach();
    return S_OK;
}

// MARK: MediaStream

MediaStream::MediaStream(MediaSource *owner) : owner_(owner) {
    InterlockedIncrement(&g_objectCount);
}

MediaStream::~MediaStream() {
    StopStreaming();
    delete[] frame_;
    InterlockedDecrement(&g_objectCount);
}

HRESULT MediaStream::Initialize(IMFMediaType *const *types, DWORD typeCount) {
    HRESULT hr = MFCreateEventQueue(queue_.Put());
    if (FAILED(hr)) return hr;
    hr = MFCreateStreamDescriptor(0, typeCount, const_cast<IMFMediaType **>(types), descriptor_.Put());
    if (FAILED(hr)) return hr;

    Com<IMFMediaTypeHandler> handler;
    hr = descriptor_->GetMediaTypeHandler(handler.Put());
    if (FAILED(hr)) return hr;
    hr = handler->SetCurrentMediaType(types[0]);
    if (FAILED(hr)) return hr;

    descriptor_->SetGUID(MF_DEVICESTREAM_STREAM_CATEGORY, kPinNameVideoCapture);
    descriptor_->SetUINT32(MF_DEVICESTREAM_STREAM_ID, 0);
    descriptor_->SetUINT32(MF_DEVICESTREAM_FRAMESERVER_SHARED, 1);
    descriptor_->SetUINT32(MF_DEVICESTREAM_ATTRIBUTE_FRAMESOURCE_TYPES, MFFrameSourceTypes_Color);
    frame_ = new (std::nothrow) uint8_t[kFrameBytes];
    return frame_ ? S_OK : E_OUTOFMEMORY;
}

void MediaStream::Detach() {
    Locked guard(lock_);
    owner_ = nullptr;
}

STDMETHODIMP MediaStream::QueryInterface(REFIID riid, void **object) {
    if (!object) return E_POINTER;
    *object = nullptr;
    if (IsEqualIID(riid, IID_IUnknown) || IsEqualIID(riid, __uuidof(IMFMediaEventGenerator)) || IsEqualIID(riid, __uuidof(IMFMediaStream)) ||
        IsEqualIID(riid, __uuidof(IMFMediaStream2))) {
        *object = static_cast<IMFMediaStream2 *>(this);
        AddRef();
        return S_OK;
    }
    wchar_t text[40];
    GuidText(riid, text);
    Log(L"Stream: asked for %s, which it doesn't have", text);
    return E_NOINTERFACE;
}

STDMETHODIMP_(ULONG) MediaStream::AddRef() { return static_cast<ULONG>(InterlockedIncrement(&refs_)); }

STDMETHODIMP_(ULONG) MediaStream::Release() {
    LONG count = InterlockedDecrement(&refs_);
    if (count == 0) delete this;
    return static_cast<ULONG>(count);
}

STDMETHODIMP MediaStream::GetEvent(DWORD flags, IMFMediaEvent **event) {
    // Not under the lock: it can wait for as long as there's no event.
    Com<IMFMediaEventQueue> queue;
    {
        Locked guard(lock_);
        queue = queue_;
    }
    if (!queue) return MF_E_SHUTDOWN;
    return queue->GetEvent(flags, event);
}

STDMETHODIMP MediaStream::BeginGetEvent(IMFAsyncCallback *callback, IUnknown *state) {
    Locked guard(lock_);
    if (!queue_) return MF_E_SHUTDOWN;
    return queue_->BeginGetEvent(callback, state);
}

STDMETHODIMP MediaStream::EndGetEvent(IMFAsyncResult *result, IMFMediaEvent **event) {
    Locked guard(lock_);
    if (!queue_) return MF_E_SHUTDOWN;
    return queue_->EndGetEvent(result, event);
}

STDMETHODIMP MediaStream::QueueEvent(MediaEventType type, REFGUID extendedType, HRESULT status, const PROPVARIANT *value) {
    Locked guard(lock_);
    if (!queue_) return MF_E_SHUTDOWN;
    return queue_->QueueEventParamVar(type, extendedType, status, value);
}

STDMETHODIMP MediaStream::GetMediaSource(IMFMediaSource **source) {
    if (!source) return E_POINTER;
    *source = nullptr;
    Locked guard(lock_);
    if (!owner_) return MF_E_SHUTDOWN;
    return owner_->QueryInterface(__uuidof(IMFMediaSource), reinterpret_cast<void **>(source));
}

STDMETHODIMP MediaStream::GetStreamDescriptor(IMFStreamDescriptor **descriptor) {
    if (!descriptor) return E_POINTER;
    Locked guard(lock_);
    if (!descriptor_) return MF_E_SHUTDOWN;
    *descriptor = descriptor_.Get();
    (*descriptor)->AddRef();
    return S_OK;
}

STDMETHODIMP MediaStream::RequestSample(IUnknown *token) {
    Locked guard(lock_);
    if (!queue_) return MF_E_SHUTDOWN;
    if (state_ != MF_STREAM_STATE_RUNNING) return MF_E_INVALIDREQUEST;
    // Bounded: a client that never takes its pictures can't make this grow.
    if (tokens_.size() < 64) {
        tokens_.push_back(Com<IUnknown>(token));
        requests_++;
    }
    return S_OK;
}

STDMETHODIMP MediaStream::SetStreamState(MF_STREAM_STATE state) {
    Locked guard(lock_);
    if (!queue_) return MF_E_SHUTDOWN;
    switch (state) {
    case MF_STREAM_STATE_RUNNING:
    case MF_STREAM_STATE_PAUSED:
    case MF_STREAM_STATE_STOPPED:
        // Paused and stopped both stop the pictures; the thread and the pipe stay until the source stops.
        state_ = state;
        if (state != MF_STREAM_STATE_RUNNING) tokens_.clear();
        Log(L"Stream: state set to %d", static_cast<int>(state));
        return S_OK;
    default:
        return MF_E_INVALID_STATE_TRANSITION;
    }
}

STDMETHODIMP MediaStream::GetStreamState(MF_STREAM_STATE *state) {
    if (!state) return E_POINTER;
    Locked guard(lock_);
    *state = state_;
    return S_OK;
}

HRESULT MediaStream::StartStreaming(IMFMediaType *type) {
    PixelFormat format = PixelFormat::Nv12;
    if (type) {
        GUID subtype = {};
        if (SUCCEEDED(type->GetGUID(MF_MT_SUBTYPE, &subtype)) && IsEqualGUID(subtype, MFVideoFormat_YUY2)) format = PixelFormat::Yuy2;
    }
    {
        Locked guard(lock_);
        if (!queue_) return MF_E_SHUTDOWN;
        format_ = format;
        state_ = MF_STREAM_STATE_RUNNING;
        tokens_.clear();
        if (!streaming_) {
            streaming_ = true;
            paceStop_ = CreateEventW(nullptr, TRUE, FALSE, nullptr);
            FrameFeed::Get().Acquire();
            pace_ = CreateThread(nullptr, 0, PaceMain, this, 0, nullptr);
        }
        queue_->QueueEventParamVar(MEStreamStarted, GUID_NULL, S_OK, nullptr);
    }
    Log(L"Stream: started as %s", format == PixelFormat::Yuy2 ? L"YUY2" : L"NV12");
    return S_OK;
}

void MediaStream::StopStreaming() {
    HANDLE thread = nullptr;
    HANDLE stop = nullptr;
    {
        Locked guard(lock_);
        if (!streaming_) return;
        streaming_ = false;
        state_ = MF_STREAM_STATE_STOPPED;
        tokens_.clear();
        thread = pace_;
        stop = paceStop_;
        pace_ = nullptr;
        paceStop_ = nullptr;
        if (queue_) queue_->QueueEventParamVar(MEStreamStopped, GUID_NULL, S_OK, nullptr);
    }
    // Outside the lock: the pacing thread takes it to deliver.
    SetEvent(stop);
    WaitForSingleObject(thread, 5000);
    CloseHandle(thread);
    CloseHandle(stop);
    FrameFeed::Get().Release();
    Log(L"Stream: stopped after %llu pictures", delivered_);
}

void MediaStream::Shutdown() {
    StopStreaming();
    Com<IMFMediaEventQueue> queue;
    {
        Locked guard(lock_);
        queue = queue_;
        queue_.Reset();
        descriptor_.Reset();
        owner_ = nullptr;
    }
    if (queue) queue->Shutdown();
}

DWORD WINAPI MediaStream::PaceMain(LPVOID self) {
    static_cast<MediaStream *>(self)->Pace();
    return 0;
}

// One picture per tick for as many pictures as the client has asked for.
void MediaStream::Pace() {
    HANDLE timer = CreateWaitableTimerExW(nullptr, nullptr, CREATE_WAITABLE_TIMER_HIGH_RESOLUTION, TIMER_ALL_ACCESS);
    if (!timer) timer = CreateWaitableTimerW(nullptr, FALSE, nullptr);
    HANDLE stop;
    {
        Locked guard(lock_);
        stop = paceStop_;
    }
    MFTIME next = MFGetSystemTime() + kFrameDuration;
    for (;;) {
        MFTIME now = MFGetSystemTime();
        LONGLONG wait = next - now;
        if (wait < -5 * kFrameDuration) {
            // Far behind (the PC slept, or this thread was starved): don't rush to catch up.
            next = now + kFrameDuration;
            wait = kFrameDuration;
        }
        if (wait < 1) wait = 1;
        LARGE_INTEGER due;
        due.QuadPart = -wait;
        SetWaitableTimer(timer, &due, 0, nullptr, nullptr, FALSE);
        HANDLE handles[2] = {stop, timer};
        if (WaitForMultipleObjects(2, handles, FALSE, INFINITE) != WAIT_OBJECT_0 + 1) break;
        next += kFrameDuration;
        DeliverOne();
    }
    CloseHandle(timer);
}

void MediaStream::DeliverOne() {
    // The app draws as many pictures a second as Settings > Wall & Stage > Stage as Camera says (30 or 15).
    // One that hasn't changed since the last one went out isn't sent again, so the camera's frame rate
    // follows the app's. A second with nothing new sends the old picture anyway, to keep the camera alive.
    FrameFeed &feed = FrameFeed::Get();
    unsigned long long sequence = feed.Sequence();
    MFTIME arrived = MFGetSystemTime();
    if (feed.Connected() && sequence == lastSequence_ && arrived - lastDelivered_ < 10000000LL) return;
    Com<IUnknown> token;
    Com<IMFMediaEventQueue> queue;
    {
        Locked guard(lock_);
        if (state_ != MF_STREAM_STATE_RUNNING || tokens_.empty() || !queue_) return;
        token = tokens_.front();
        tokens_.pop_front();
        queue = queue_;
    }
    Com<IMFSample> sample;
    if (FAILED(MakeSample(token.Get(), sample.Put()))) return;
    queue->QueueEventParamUnk(MEMediaSample, GUID_NULL, S_OK, sample.Get());
    lastSequence_ = sequence;
    lastDelivered_ = arrived;
    delivered_++;
    if (delivered_ == 1 || delivered_ % 900 == 0) {
        Log(L"Stream: %llu pictures delivered (%s)", delivered_, FrameFeed::Get().Connected() ? L"Mirror Wall connected" : L"no picture from Mirror Wall");
    }
}

HRESULT MediaStream::MakeSample(IUnknown *token, IMFSample **result) {
    PixelFormat format;
    {
        Locked guard(lock_);
        format = format_;
    }
    FrameFeed::Get().Copy(frame_);

    DWORD fourcc = format == PixelFormat::Yuy2 ? MFVideoFormat_YUY2.Data1 : MFVideoFormat_NV12.Data1;
    Com<IMFMediaBuffer> buffer;
    HRESULT hr = MFCreate2DMediaBuffer(kWidth, kHeight, fourcc, FALSE, buffer.Put());
    if (FAILED(hr)) return hr;
    Com<IMF2DBuffer> flat;
    hr = buffer->QueryInterface(__uuidof(IMF2DBuffer), flat.PutVoid());
    if (FAILED(hr)) return hr;

    BYTE *scan0 = nullptr;
    LONG pitch = 0;
    hr = flat->Lock2D(&scan0, &pitch);
    if (FAILED(hr)) return hr;
    if (format == PixelFormat::Yuy2) {
        Nv12ToYuy2(frame_, kWidth, kHeight, scan0, pitch);
    } else {
        for (UINT32 row = 0; row < kHeight; row++) memcpy(scan0 + static_cast<size_t>(row) * pitch, frame_ + static_cast<size_t>(row) * kWidth, kWidth);
        BYTE *chroma = scan0 + static_cast<size_t>(pitch) * kHeight;
        const uint8_t *source = frame_ + static_cast<size_t>(kWidth) * kHeight;
        for (UINT32 row = 0; row < kHeight / 2; row++) memcpy(chroma + static_cast<size_t>(row) * pitch, source + static_cast<size_t>(row) * kWidth, kWidth);
    }
    flat->Unlock2D();
    DWORD length = 0;
    if (SUCCEEDED(flat->GetContiguousLength(&length))) buffer->SetCurrentLength(length);

    Com<IMFSample> sample;
    hr = MFCreateSample(sample.Put());
    if (FAILED(hr)) return hr;
    sample->AddBuffer(buffer.Get());
    sample->SetSampleTime(MFGetSystemTime());
    sample->SetSampleDuration(kFrameDuration);
    sample->SetUINT32(MFSampleExtension_CleanPoint, TRUE);
    if (token) sample->SetUnknown(MFSampleExtension_Token, token);
    *result = sample.Detach();
    return S_OK;
}

// MARK: MediaSource

MediaSource::MediaSource() {
    InterlockedIncrement(&g_objectCount);
}

MediaSource::~MediaSource() {
    if (stream_) {
        stream_->Detach();
        stream_->Shutdown();
        stream_->Release();
        stream_ = nullptr;
    }
    InterlockedDecrement(&g_objectCount);
}

HRESULT MediaSource::Initialize() {
    HRESULT hr = MFCreateEventQueue(queue_.Put());
    if (FAILED(hr)) return hr;
    hr = MFCreateAttributes(attributes_.Put(), 2);
    if (FAILED(hr)) return hr;

    Com<IMFMediaType> nv12;
    Com<IMFMediaType> yuy2;
    hr = MakeType(MFVideoFormat_NV12, kWidth, kFrameBytes, nv12.Put());
    if (FAILED(hr)) return hr;
    hr = MakeType(MFVideoFormat_YUY2, kWidth * 2, kWidth * kHeight * 2, yuy2.Put());
    if (FAILED(hr)) return hr;
    IMFMediaType *types[2] = {nv12.Get(), yuy2.Get()};

    stream_ = new (std::nothrow) MediaStream(this);
    if (!stream_) return E_OUTOFMEMORY;
    hr = stream_->Initialize(types, 2);
    if (FAILED(hr)) return hr;

    IMFStreamDescriptor *descriptors[1] = {stream_->Descriptor()};
    hr = MFCreatePresentationDescriptor(1, descriptors, presentation_.Put());
    if (FAILED(hr)) return hr;
    presentation_->SelectStream(0);

    // The "legacy" camera profile: up to 30 pictures a second, any size. Windows wants one for apps
    // that ask for profiles; the camera works without it, so a failure here isn't one.
#if defined(KSCAMERAPROFILE_Legacy)
    HMODULE sensorGroup = LoadLibraryW(L"mfsensorgroup.dll");
    if (sensorGroup) {
        auto createCollection = reinterpret_cast<CreateSensorProfileCollectionFn>(GetProcAddress(sensorGroup, "MFCreateSensorProfileCollection"));
        auto createProfile = reinterpret_cast<CreateSensorProfileFn>(GetProcAddress(sensorGroup, "MFCreateSensorProfile"));
        Com<IMFSensorProfileCollection> collection;
        Com<IMFSensorProfile> profile;
        if (createCollection && createProfile && SUCCEEDED(createCollection(collection.Put())) &&
            SUCCEEDED(createProfile(KSCAMERAPROFILE_Legacy, 0, nullptr, profile.Put())) &&
            SUCCEEDED(profile->AddProfileFilter(0, L"((RES==;FRT<=30,1;SUT==))")) && SUCCEEDED(collection->AddProfile(profile.Get()))) {
            attributes_->SetUnknown(MF_DEVICEMFT_SENSORPROFILE_COLLECTION, collection.Get());
        } else {
            Log(L"Source: no camera profile (that's fine)");
        }
    }
#endif
    Log(L"Source: ready");
    return S_OK;
}

STDMETHODIMP MediaSource::QueryInterface(REFIID riid, void **object) {
    if (!object) return E_POINTER;
    *object = nullptr;
    if (IsEqualIID(riid, IID_IUnknown) || IsEqualIID(riid, __uuidof(IMFMediaEventGenerator)) || IsEqualIID(riid, __uuidof(IMFMediaSource)) ||
        IsEqualIID(riid, __uuidof(IMFMediaSourceEx))) {
        *object = static_cast<IMFMediaSourceEx *>(this);
    } else if (IsEqualIID(riid, __uuidof(IKsControl))) {
        *object = static_cast<IKsControl *>(this);
    } else if (IsEqualIID(riid, __uuidof(IMFGetService))) {
        *object = static_cast<IMFGetService *>(this);
    } else {
        wchar_t text[40];
        GuidText(riid, text);
        Log(L"Source: asked for %s, which it doesn't have", text);
        return E_NOINTERFACE;
    }
    AddRef();
    return S_OK;
}

STDMETHODIMP_(ULONG) MediaSource::AddRef() { return static_cast<ULONG>(InterlockedIncrement(&refs_)); }

STDMETHODIMP_(ULONG) MediaSource::Release() {
    LONG count = InterlockedDecrement(&refs_);
    if (count == 0) delete this;
    return static_cast<ULONG>(count);
}

STDMETHODIMP MediaSource::GetEvent(DWORD flags, IMFMediaEvent **event) {
    Com<IMFMediaEventQueue> queue;
    {
        Locked guard(lock_);
        HRESULT hr = CheckShutdown();
        if (FAILED(hr)) return hr;
        queue = queue_;
    }
    return queue->GetEvent(flags, event);
}

STDMETHODIMP MediaSource::BeginGetEvent(IMFAsyncCallback *callback, IUnknown *state) {
    Locked guard(lock_);
    HRESULT hr = CheckShutdown();
    if (FAILED(hr)) return hr;
    return queue_->BeginGetEvent(callback, state);
}

STDMETHODIMP MediaSource::EndGetEvent(IMFAsyncResult *result, IMFMediaEvent **event) {
    Locked guard(lock_);
    HRESULT hr = CheckShutdown();
    if (FAILED(hr)) return hr;
    return queue_->EndGetEvent(result, event);
}

STDMETHODIMP MediaSource::QueueEvent(MediaEventType type, REFGUID extendedType, HRESULT status, const PROPVARIANT *value) {
    Locked guard(lock_);
    HRESULT hr = CheckShutdown();
    if (FAILED(hr)) return hr;
    return queue_->QueueEventParamVar(type, extendedType, status, value);
}

STDMETHODIMP MediaSource::GetCharacteristics(DWORD *characteristics) {
    if (!characteristics) return E_POINTER;
    Locked guard(lock_);
    HRESULT hr = CheckShutdown();
    if (FAILED(hr)) return hr;
    *characteristics = MFMEDIASOURCE_IS_LIVE;
    return S_OK;
}

STDMETHODIMP MediaSource::CreatePresentationDescriptor(IMFPresentationDescriptor **descriptor) {
    if (!descriptor) return E_POINTER;
    Locked guard(lock_);
    HRESULT hr = CheckShutdown();
    if (FAILED(hr)) return hr;
    return presentation_->Clone(descriptor);
}

STDMETHODIMP MediaSource::Start(IMFPresentationDescriptor *descriptor, const GUID *timeFormat, const PROPVARIANT *startPosition) {
    if (!descriptor || !startPosition) return E_INVALIDARG;
    if (timeFormat && !IsEqualGUID(*timeFormat, GUID_NULL)) return MF_E_UNSUPPORTED_TIME_FORMAT;
    Locked guard(lock_);
    HRESULT hr = CheckShutdown();
    if (FAILED(hr)) return hr;
    if (started_) return MF_E_INVALID_STATE_TRANSITION;

    DWORD count = 0;
    hr = descriptor->GetStreamDescriptorCount(&count);
    if (FAILED(hr)) return hr;
    bool selectedStream = false;
    for (DWORD index = 0; index < count; index++) {
        BOOL selected = FALSE;
        Com<IMFStreamDescriptor> streamDescriptor;
        hr = descriptor->GetStreamDescriptorByIndex(index, &selected, streamDescriptor.Put());
        if (FAILED(hr)) return hr;
        DWORD id = 0;
        streamDescriptor->GetStreamIdentifier(&id);
        if (id != 0) return MF_E_INVALIDSTREAMNUMBER;
        if (!selected) {
            presentation_->DeselectStream(0);
            continue;
        }
        presentation_->SelectStream(0);
        Com<IMFMediaTypeHandler> handler;
        Com<IMFMediaType> type;
        if (SUCCEEDED(streamDescriptor->GetMediaTypeHandler(handler.Put()))) handler->GetCurrentMediaType(type.Put());
        // The client's choice of format applies to the stream's own descriptor too.
        if (type) {
            Com<IMFMediaTypeHandler> own;
            if (SUCCEEDED(stream_->Descriptor()->GetMediaTypeHandler(own.Put()))) own->SetCurrentMediaType(type.Get());
        }
        hr = stream_->StartStreaming(type.Get());
        if (FAILED(hr)) return hr;
        queue_->QueueEventParamUnk(streamSelectedBefore_ ? MEUpdatedStream : MENewStream, GUID_NULL, S_OK, static_cast<IMFMediaStream2 *>(stream_));
        streamSelectedBefore_ = true;
        selectedStream = true;
    }

    PROPVARIANT position;
    PropVariantInit(&position);
    position.vt = VT_I8;
    position.hVal.QuadPart = MFGetSystemTime();
    queue_->QueueEventParamVar(MESourceStarted, GUID_NULL, S_OK, &position);
    started_ = true;
    Log(L"Source: started (%s)", selectedStream ? L"stream selected" : L"no stream selected");
    return S_OK;
}

STDMETHODIMP MediaSource::Stop() {
    Locked guard(lock_);
    HRESULT hr = CheckShutdown();
    if (FAILED(hr)) return hr;
    if (!started_) return S_OK;
    stream_->StopStreaming();
    queue_->QueueEventParamVar(MESourceStopped, GUID_NULL, S_OK, nullptr);
    started_ = false;
    Log(L"Source: stopped");
    return S_OK;
}

STDMETHODIMP MediaSource::Pause() {
    Locked guard(lock_);
    HRESULT hr = CheckShutdown();
    if (FAILED(hr)) return hr;
    return MF_E_INVALID_STATE_TRANSITION;
}

STDMETHODIMP MediaSource::Shutdown() {
    Com<IMFMediaEventQueue> queue;
    {
        Locked guard(lock_);
        if (shutdown_) return MF_E_SHUTDOWN;
        shutdown_ = true;
        started_ = false;
        queue = queue_;
        queue_.Reset();
        presentation_.Reset();
        attributes_.Reset();
    }
    if (stream_) {
        stream_->Shutdown();
        stream_->Detach();
    }
    if (queue) queue->Shutdown();
    Log(L"Source: shut down");
    return S_OK;
}

STDMETHODIMP MediaSource::GetSourceAttributes(IMFAttributes **attributes) {
    if (!attributes) return E_POINTER;
    Locked guard(lock_);
    HRESULT hr = CheckShutdown();
    if (FAILED(hr)) return hr;
    *attributes = attributes_.Get();
    (*attributes)->AddRef();
    return S_OK;
}

STDMETHODIMP MediaSource::GetStreamAttributes(DWORD streamId, IMFAttributes **attributes) {
    if (!attributes) return E_POINTER;
    Locked guard(lock_);
    HRESULT hr = CheckShutdown();
    if (FAILED(hr)) return hr;
    if (streamId != 0) return MF_E_INVALIDSTREAMNUMBER;
    *attributes = stream_->Descriptor();
    (*attributes)->AddRef();
    return S_OK;
}

STDMETHODIMP MediaSource::SetD3DManager(IUnknown *) {
    // Pictures are made in system memory.
    return S_OK;
}

STDMETHODIMP MediaSource::KsProperty(PKSPROPERTY, ULONG, LPVOID, ULONG, ULONG *bytesReturned) {
    if (bytesReturned) *bytesReturned = 0;
    return HRESULT_FROM_WIN32(ERROR_SET_NOT_FOUND);
}

STDMETHODIMP MediaSource::KsMethod(PKSMETHOD, ULONG, LPVOID, ULONG, ULONG *bytesReturned) {
    if (bytesReturned) *bytesReturned = 0;
    return HRESULT_FROM_WIN32(ERROR_SET_NOT_FOUND);
}

STDMETHODIMP MediaSource::KsEvent(PKSEVENT, ULONG, LPVOID, ULONG, ULONG *bytesReturned) {
    if (bytesReturned) *bytesReturned = 0;
    return HRESULT_FROM_WIN32(ERROR_SET_NOT_FOUND);
}

STDMETHODIMP MediaSource::GetService(REFGUID, REFIID, LPVOID *object) {
    if (object) *object = nullptr;
    return MF_E_UNSUPPORTED_SERVICE;
}

// MARK: Activator

Activator::Activator() {
    InterlockedIncrement(&g_objectCount);
}

Activator::~Activator() {
    InterlockedDecrement(&g_objectCount);
}

HRESULT Activator::Initialize() { return MFCreateAttributes(store_.Put(), 8); }

STDMETHODIMP Activator::QueryInterface(REFIID riid, void **object) {
    if (!object) return E_POINTER;
    *object = nullptr;
    if (IsEqualIID(riid, IID_IUnknown) || IsEqualIID(riid, __uuidof(IMFAttributes)) || IsEqualIID(riid, __uuidof(IMFActivate))) {
        *object = static_cast<IMFActivate *>(this);
        AddRef();
        return S_OK;
    }
    wchar_t text[40];
    GuidText(riid, text);
    Log(L"Activator: asked for %s, which it doesn't have", text);
    return E_NOINTERFACE;
}

STDMETHODIMP_(ULONG) Activator::AddRef() { return static_cast<ULONG>(InterlockedIncrement(&refs_)); }

STDMETHODIMP_(ULONG) Activator::Release() {
    LONG count = InterlockedDecrement(&refs_);
    if (count == 0) delete this;
    return static_cast<ULONG>(count);
}

// A new source each time. What Windows set on the activator (the camera's symbolic link and so on)
// is added to the source's own attributes, as Microsoft's notes for custom media sources say.
STDMETHODIMP Activator::ActivateObject(REFIID riid, void **object) {
    if (!object) return E_POINTER;
    *object = nullptr;
    MediaSource *source = new (std::nothrow) MediaSource();
    if (!source) return E_OUTOFMEMORY;
    HRESULT hr = source->Initialize();
    if (SUCCEEDED(hr)) {
        Com<IMFAttributes> sourceAttributes;
        if (SUCCEEDED(source->GetSourceAttributes(sourceAttributes.Put()))) {
            UINT32 count = 0;
            store_->GetCount(&count);
            for (UINT32 index = 0; index < count; index++) {
                GUID key = {};
                PROPVARIANT value;
                PropVariantInit(&value);
                if (SUCCEEDED(store_->GetItemByIndex(index, &key, &value))) sourceAttributes->SetItem(key, value);
                PropVariantClear(&value);
            }
        }
        hr = source->QueryInterface(riid, object);
    }
    source->Release();
    wchar_t text[40];
    GuidText(riid, text);
    Log(L"Activator: made the camera for %s (0x%08x)", text, static_cast<unsigned>(hr));
    return hr;
}

// MARK: Class factory

STDMETHODIMP CameraFactory::QueryInterface(REFIID riid, void **object) {
    if (!object) return E_POINTER;
    if (IsEqualIID(riid, IID_IUnknown) || IsEqualIID(riid, IID_IClassFactory)) {
        *object = static_cast<IClassFactory *>(this);
        return S_OK;
    }
    *object = nullptr;
    return E_NOINTERFACE;
}

STDMETHODIMP CameraFactory::CreateInstance(IUnknown *outer, REFIID riid, void **object) {
    if (!object) return E_POINTER;
    *object = nullptr;
    if (outer) return CLASS_E_NOAGGREGATION;
    // Media Foundation has to be running for the event queues; Frame Server starts it, a test may not.
    static bool started = false;
    if (!started) {
        started = SUCCEEDED(MFStartup(MF_VERSION, MFSTARTUP_LITE));
    }
    wchar_t text[40];
    GuidText(riid, text);
    // Windows asks for the activator, which makes the source when it wants it. A caller that already
    // knows it wants the source itself can have that.
    if (IsEqualIID(riid, __uuidof(IMFActivate)) || IsEqualIID(riid, __uuidof(IMFAttributes)) || IsEqualIID(riid, IID_IUnknown)) {
        Activator *activator = new (std::nothrow) Activator();
        if (!activator) return E_OUTOFMEMORY;
        HRESULT hr = activator->Initialize();
        if (SUCCEEDED(hr)) hr = activator->QueryInterface(riid, object);
        activator->Release();
        Log(L"Factory: created the activator for %s (0x%08x)", text, static_cast<unsigned>(hr));
        return hr;
    }
    MediaSource *source = new (std::nothrow) MediaSource();
    if (!source) return E_OUTOFMEMORY;
    HRESULT hr = source->Initialize();
    if (SUCCEEDED(hr)) hr = source->QueryInterface(riid, object);
    source->Release();
    Log(L"Factory: created the camera for %s (0x%08x)", text, static_cast<unsigned>(hr));
    return hr;
}

STDMETHODIMP CameraFactory::LockServer(BOOL lock) {
    if (lock) InterlockedIncrement(&g_objectCount);
    else InterlockedDecrement(&g_objectCount);
    return S_OK;
}

}  // namespace mw
