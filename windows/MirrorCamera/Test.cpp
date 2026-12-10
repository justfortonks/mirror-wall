// Checks MirrorCamera.dll without Windows' Frame Server: acts as the app (sends red pictures down
// the pipe) and as Frame Server (opens the camera, starts it, asks for pictures), then looks at what
// comes out. Run by the Windows workflow after the installer has put the DLL in place.
//
//   MirrorCameraTest.exe <path to MirrorCamera.dll>
//
// Prints OK and exits 0 when it works; "SKIP" and 0 where this Windows has no Media Foundation.

#include <windows.h>
#include <mfapi.h>
#include <mferror.h>
#include <mfidl.h>
#include <mfreadwrite.h>
#include <propidl.h>
#include <atomic>
#include <cstdio>
#include <cstdlib>
#include <vector>

// Built twice: MirrorCameraTest checks "Mirror Wall Stage" (1280 x 720), MirrorCameraSmallTest (built
// with MW_SMALL) checks "Mirror Wall Stage (Small)" (640 x 360).
#ifdef MW_SMALL
static const GUID kClsid = {0x3c8f5a71, 0xb2d4, 0x4e96, {0x8a, 0x13, 0x6f, 0x0d, 0x9e, 0x7c, 0x4b, 0x52}};
constexpr int kWidth = 640;
constexpr int kHeight = 360;
static const wchar_t kWanted[] = L"Mirror Wall Stage (Small)";
constexpr LONGLONG kExpectedDuration = 666666;  // 15 pictures a second, in 100-nanosecond units
#else
static const GUID kClsid = {0x7a3e9c52, 0x4d18, 0x4f6b, {0x9e, 0x21, 0x5b, 0x8c, 0x0d, 0x1f, 0x6a, 0x47}};
constexpr int kWidth = 1280;
constexpr int kHeight = 720;
static const wchar_t kWanted[] = L"Mirror Wall Stage";
constexpr LONGLONG kExpectedDuration = 333333;  // 30 pictures a second
#endif

// Whether a camera name from Windows' list is the one under test. Windows adds " (Windows Virtual
// Camera)", and the small camera's name starts with the other's, so the other is told apart here.
static bool IsWanted(const wchar_t *name) {
    if (wcsstr(name, kWanted) == nullptr) return false;
#ifndef MW_SMALL
    if (wcsstr(name, L"(Small)") != nullptr) return false;
#endif
    return true;
}

static int g_failures = 0;

#define CHECK(condition, ...)                          \
    do {                                               \
        if (!(condition)) {                            \
            printf("FAIL line %d: ", __LINE__);        \
            printf(__VA_ARGS__);                       \
            printf("\n");                              \
            return 1;                                  \
        }                                              \
    } while (0)

typedef int (*StartServerFn)();
typedef void (*StopFn)();
typedef int (*ConnectedFn)();
typedef void (*SendFn)(const unsigned char *, int, int, int);
typedef HRESULT(STDAPICALLTYPE *GetClassObjectFn)(REFCLSID, REFIID, void **);

static std::atomic<bool> g_sending{true};

// Red, like a Stage with one red picture on it.
static DWORD WINAPI SendRed(LPVOID parameter) {
    SendFn send = reinterpret_cast<SendFn>(parameter);
    std::vector<unsigned char> bgra(static_cast<size_t>(kWidth) * kHeight * 4);
    for (size_t i = 0; i < bgra.size(); i += 4) {
        bgra[i] = 0;
        bgra[i + 1] = 0;
        bgra[i + 2] = 255;
        bgra[i + 3] = 255;
    }
    while (g_sending) {
        send(bgra.data(), kWidth, kHeight, kWidth * 4);
        Sleep(33);
    }
    return 0;
}

template <class T>
static void Release(T *&pointer) {
    if (pointer) pointer->Release();
    pointer = nullptr;
}

// Waits for an event of `type` on `generator`, up to `milliseconds`; its value (if an object) goes to `value`.
static bool WaitForEvent(IMFMediaEventGenerator *generator, MediaEventType type, DWORD milliseconds, IUnknown **value) {
    DWORD start = GetTickCount();
    while (GetTickCount() - start < milliseconds) {
        IMFMediaEvent *event = nullptr;
        HRESULT hr = generator->GetEvent(MF_EVENT_FLAG_NO_WAIT, &event);
        if (hr == MF_E_NO_EVENTS_AVAILABLE) {
            Sleep(5);
            continue;
        }
        if (FAILED(hr)) return false;
        MediaEventType got = MEUnknown;
        event->GetType(&got);
        bool match = got == type;
        if (match && value) {
            PROPVARIANT var;
            PropVariantInit(&var);
            if (SUCCEEDED(event->GetValue(&var)) && var.vt == VT_UNKNOWN && var.punkVal) {
                *value = var.punkVal;
                (*value)->AddRef();
            }
            PropVariantClear(&var);
        }
        event->Release();
        if (match) return true;
    }
    return false;
}

// Asks for pictures until one has the app's red in it (the pipe connects a moment after the start).
static int ExpectRedSample(IMFMediaStream *stream, bool yuy2) {
    IMFMediaEventGenerator *events = nullptr;
    stream->QueryInterface(__uuidof(IMFMediaEventGenerator), reinterpret_cast<void **>(&events));
    DWORD start = GetTickCount();
    bool sawBlack = false;
    while (GetTickCount() - start < 15000) {
        CHECK(SUCCEEDED(stream->RequestSample(nullptr)), "RequestSample failed");
        IUnknown *value = nullptr;
        if (!WaitForEvent(events, MEMediaSample, 2000, &value)) continue;
        IMFSample *sample = nullptr;
        value->QueryInterface(__uuidof(IMFSample), reinterpret_cast<void **>(&sample));
        Release(value);
        CHECK(sample != nullptr, "the sample event had no sample");
        LONGLONG time = 0, duration = 0;
        sample->GetSampleTime(&time);
        sample->GetSampleDuration(&duration);
        CHECK(time > 0 && duration == kExpectedDuration, "bad time %lld / duration %lld (expected %lld)", time, duration, kExpectedDuration);
        IMFMediaBuffer *buffer = nullptr;
        sample->ConvertToContiguousBuffer(&buffer);
        BYTE *data = nullptr;
        DWORD maximum = 0, length = 0;
        CHECK(buffer && SUCCEEDED(buffer->Lock(&data, &maximum, &length)), "couldn't lock the buffer");
        DWORD expected = yuy2 ? kWidth * kHeight * 2 : kWidth * kHeight * 3 / 2;
        CHECK(length >= expected, "buffer is %lu bytes, expected %lu", length, expected);
        int y, u, v;
        if (yuy2) {
            y = data[0];
            u = data[1];
            v = data[3];
        } else {
            y = data[0];
            u = data[kWidth * kHeight];
            v = data[kWidth * kHeight + 1];
        }
        buffer->Unlock();
        Release(buffer);
        Release(sample);
        if (y == 16 && u == 128 && v == 128) {
            sawBlack = true;  // before the app's picture arrives
            continue;
        }
        printf("  first pixel Y=%d U=%d V=%d (%s), black before the app connected: %s\n", y, u, v, yuy2 ? "YUY2" : "NV12", sawBlack ? "yes" : "no");
        CHECK(abs(y - 63) <= 2 && abs(u - 102) <= 3 && abs(v - 240) <= 3, "red should be about 63/102/240");
        Release(events);
        return 0;
    }
    Release(events);
    CHECK(false, "no red picture within 15 seconds");
    return 1;
}


// Phase two, which only says what happened (a Windows without virtual cameras can't do it, and even one
// with them may not let a build agent use them): adds the camera to Windows' list for real, finds it
// the way Teams does, opens it through Frame Server and looks at a picture.
static DWORD WINAPI Watchdog(LPVOID) {
    Sleep(90000);
    printf("VIRTUAL: gave up after 90 seconds\n");
    fflush(stdout);
    ExitProcess(0);
}

static void RunVirtualPhase(HMODULE dll) {
    typedef int (*IntFn)();
    auto supported = reinterpret_cast<IntFn>(GetProcAddress(dll, "mw_camera_supported"));
    auto registered = reinterpret_cast<IntFn>(GetProcAddress(dll, "mw_camera_registered"));
    auto start = reinterpret_cast<IntFn>(GetProcAddress(dll, "mw_camera_start"));
    auto stop = reinterpret_cast<StopFn>(GetProcAddress(dll, "mw_camera_stop"));
    auto send = reinterpret_cast<SendFn>(GetProcAddress(dll, "mw_camera_send"));
    printf("VIRTUAL: supported=%d registered=%d\n", supported(), registered());
    if (!supported()) {
        printf("VIRTUAL: this Windows has no virtual cameras\n");
        return;
    }
    CreateThread(nullptr, 0, Watchdog, nullptr, 0, nullptr);
    int hr = start();
    printf("VIRTUAL: mw_camera_start returned 0x%08x\n", static_cast<unsigned>(hr));
    fflush(stdout);
    if (hr != 0) return;

    g_sending = true;
    HANDLE sender = CreateThread(nullptr, 0, SendRed, reinterpret_cast<LPVOID>(send), 0, nullptr);

    IMFActivate *found = nullptr;
    for (int attempt = 0; attempt < 20 && !found; attempt++) {
        IMFAttributes *query = nullptr;
        MFCreateAttributes(&query, 1);
        query->SetGUID(MF_DEVSOURCE_ATTRIBUTE_SOURCE_TYPE, MF_DEVSOURCE_ATTRIBUTE_SOURCE_TYPE_VIDCAP_GUID);
        IMFActivate **devices = nullptr;
        UINT32 count = 0;
        HRESULT enumerated = MFEnumDeviceSources(query, &devices, &count);
        if (attempt == 0) printf("VIRTUAL: %u cameras listed (0x%08lx)\n", count, static_cast<unsigned long>(enumerated));
        for (UINT32 i = 0; SUCCEEDED(enumerated) && i < count; i++) {
            WCHAR *name = nullptr;
            UINT32 length = 0;
            if (SUCCEEDED(devices[i]->GetAllocatedString(MF_DEVSOURCE_ATTRIBUTE_FRIENDLY_NAME, &name, &length))) {
                if (attempt == 0) printf("VIRTUAL:   %ls\n", name);
                if (!found && IsWanted(name)) {
                    found = devices[i];
                    found->AddRef();
                }
                CoTaskMemFree(name);
            }
            devices[i]->Release();
        }
        CoTaskMemFree(devices);
        query->Release();
        if (!found) Sleep(500);
    }
    if (!found) {
        printf("VIRTUAL: the camera never appeared in the list\n");
    } else {
        printf("VIRTUAL: found %ls in the camera list\n", kWanted);
        fflush(stdout);
        IMFMediaSource *source = nullptr;
        HRESULT hr2 = found->ActivateObject(__uuidof(IMFMediaSource), reinterpret_cast<void **>(&source));
        printf("VIRTUAL: opening it returned 0x%08lx\n", static_cast<unsigned long>(hr2));
        fflush(stdout);
        if (SUCCEEDED(hr2)) {
            IMFAttributes *options = nullptr;
            MFCreateAttributes(&options, 1);
            options->SetUINT32(MF_SOURCE_READER_ENABLE_VIDEO_PROCESSING, TRUE);
            IMFSourceReader *reader = nullptr;
            HRESULT hr3 = MFCreateSourceReaderFromMediaSource(source, options, &reader);
            printf("VIRTUAL: source reader 0x%08lx\n", static_cast<unsigned long>(hr3));
            if (SUCCEEDED(hr3)) {
                IMFMediaType *rgb = nullptr;
                MFCreateMediaType(&rgb);
                rgb->SetGUID(MF_MT_MAJOR_TYPE, MFMediaType_Video);
                rgb->SetGUID(MF_MT_SUBTYPE, MFVideoFormat_RGB32);
                HRESULT hr4 = reader->SetCurrentMediaType(MF_SOURCE_READER_FIRST_VIDEO_STREAM, nullptr, rgb);
                printf("VIRTUAL: asked for RGB32: 0x%08lx\n", static_cast<unsigned long>(hr4));
                rgb->Release();
                bool sawRed = false;
                DWORD start = GetTickCount();
                int samples = 0;
                while (GetTickCount() - start < 20000 && !sawRed) {
                    DWORD flags = 0;
                    IMFSample *sample = nullptr;
                    HRESULT hr5 = reader->ReadSample(MF_SOURCE_READER_FIRST_VIDEO_STREAM, 0, nullptr, &flags, nullptr, &sample);
                    if (FAILED(hr5)) {
                        printf("VIRTUAL: ReadSample failed 0x%08lx\n", static_cast<unsigned long>(hr5));
                        break;
                    }
                    if (!sample) continue;
                    samples++;
                    IMFMediaBuffer *buffer = nullptr;
                    sample->ConvertToContiguousBuffer(&buffer);
                    BYTE *data = nullptr;
                    DWORD length = 0;
                    if (buffer && SUCCEEDED(buffer->Lock(&data, nullptr, &length)) && length >= 4) {
                        // Bottom-up or top-down, the middle of the picture is red.
                        size_t middle = (static_cast<size_t>(length) / 2 / 4) * 4;
                        printf("VIRTUAL: sample %d: pixel B=%d G=%d R=%d\n", samples, data[middle], data[middle + 1], data[middle + 2]);
                        if (data[middle + 2] > 200 && data[middle] < 60) sawRed = true;
                        buffer->Unlock();
                    }
                    if (buffer) buffer->Release();
                    sample->Release();
                }
                printf(sawRed ? "VIRTUAL: Frame Server gave a red picture: the camera works\n" : "VIRTUAL: no red picture came through\n");
                reader->Release();
            }
            if (options) options->Release();
            found->ShutdownObject();
            source->Shutdown();
            source->Release();
        }
        found->Release();
    }
    g_sending = false;
    WaitForSingleObject(sender, 3000);
    stop();
    printf("VIRTUAL: done\n");
}

int wmain(int argc, wchar_t **argv) {
    if (argc < 2) {
        printf("usage: MirrorCameraTest <MirrorCamera.dll>\n");
        return 2;
    }
    HMODULE dll = LoadLibraryW(argv[1]);
    CHECK(dll != nullptr, "couldn't load %ls (error %lu)", argv[1], GetLastError());
    auto startServer = reinterpret_cast<StartServerFn>(GetProcAddress(dll, "mw_camera_start_server"));
    auto stopAll = reinterpret_cast<StopFn>(GetProcAddress(dll, "mw_camera_stop"));
    auto connected = reinterpret_cast<ConnectedFn>(GetProcAddress(dll, "mw_camera_connected"));
    auto send = reinterpret_cast<SendFn>(GetProcAddress(dll, "mw_camera_send"));
    auto getClassObject = reinterpret_cast<GetClassObjectFn>(GetProcAddress(dll, "DllGetClassObject"));
    CHECK(startServer && stopAll && connected && send && getClassObject, "the DLL lacks an export");

    CoInitializeEx(nullptr, COINIT_MULTITHREADED);
    HRESULT hr = MFStartup(MF_VERSION, MFSTARTUP_FULL);
    if (FAILED(hr)) {
        printf("SKIP: Media Foundation isn't available here (0x%08lx)\n", static_cast<unsigned long>(hr));
        return 0;
    }

    CHECK(startServer() == 0, "couldn't start the pipe");
    HANDLE sender = CreateThread(nullptr, 0, SendRed, reinterpret_cast<LPVOID>(send), 0, nullptr);

    IClassFactory *factory = nullptr;
    CHECK(SUCCEEDED(getClassObject(kClsid, IID_IClassFactory, reinterpret_cast<void **>(&factory))), "no class factory");
    // As Windows' Start() does: asks the class for an activator, which makes the camera.
    static const GUID kTestKey = {0x5d6b1f3a, 0x2c47, 0x4a0e, {0x9b, 0x11, 0x77, 0x0a, 0x13, 0x5e, 0x9c, 0x42}};
    IMFActivate *activate = nullptr;
    hr = factory->CreateInstance(nullptr, __uuidof(IMFActivate), reinterpret_cast<void **>(&activate));
    CHECK(SUCCEEDED(hr), "no activator: 0x%08lx", static_cast<unsigned long>(hr));
    activate->SetUINT32(kTestKey, 42);
    IMFMediaSource *source = nullptr;
    hr = activate->ActivateObject(__uuidof(IMFMediaSource), reinterpret_cast<void **>(&source));
    CHECK(SUCCEEDED(hr), "ActivateObject failed: 0x%08lx", static_cast<unsigned long>(hr));
    CHECK(activate->ShutdownObject() == E_NOTIMPL && activate->DetachObject() == E_NOTIMPL, "ShutdownObject and DetachObject must say E_NOTIMPL");
    Release(activate);
    printf("camera created\n");

    // A caller that asks for the source itself gets it too.
    IMFMediaSource *direct = nullptr;
    hr = factory->CreateInstance(nullptr, __uuidof(IMFMediaSource), reinterpret_cast<void **>(&direct));
    CHECK(SUCCEEDED(hr), "no direct source: 0x%08lx", static_cast<unsigned long>(hr));
    direct->Shutdown();
    Release(direct);

    IMFMediaSourceEx *sourceEx = nullptr;
    IUnknown *ks = nullptr;
    IMFGetService *service = nullptr;
    CHECK(SUCCEEDED(source->QueryInterface(__uuidof(IMFMediaSourceEx), reinterpret_cast<void **>(&sourceEx))), "no IMFMediaSourceEx");
    CHECK(SUCCEEDED(source->QueryInterface(__uuidof(IMFGetService), reinterpret_cast<void **>(&service))), "no IMFGetService");
    Release(service);
    // IKsControl, by its IID (ksproxy.h isn't needed here).
    static const GUID kIKsControl = {0x28f54685, 0x06fd, 0x11d2, {0xb2, 0x7a, 0x00, 0xa0, 0xc9, 0x22, 0x31, 0x96}};
    CHECK(SUCCEEDED(source->QueryInterface(kIKsControl, reinterpret_cast<void **>(&ks))), "no IKsControl");
    Release(ks);

    DWORD characteristics = 0;
    source->GetCharacteristics(&characteristics);
    CHECK(characteristics & MFMEDIASOURCE_IS_LIVE, "not a live source");

    IMFAttributes *attributes = nullptr;
    CHECK(SUCCEEDED(sourceEx->GetSourceAttributes(&attributes)), "no source attributes");
    UINT32 passedOn = 0;
    CHECK(SUCCEEDED(attributes->GetUINT32(kTestKey, &passedOn)) && passedOn == 42, "what was set on the activator didn't reach the source");
    Release(attributes);

    for (int round = 0; round < 2; round++) {
        bool yuy2 = round == 1;
        IMFPresentationDescriptor *presentation = nullptr;
        CHECK(SUCCEEDED(source->CreatePresentationDescriptor(&presentation)), "no presentation descriptor");
        DWORD streams = 0;
        presentation->GetStreamDescriptorCount(&streams);
        CHECK(streams == 1, "%lu streams", streams);
        BOOL selected = FALSE;
        IMFStreamDescriptor *descriptor = nullptr;
        presentation->GetStreamDescriptorByIndex(0, &selected, &descriptor);
        CHECK(selected, "the stream isn't selected");
        IMFMediaTypeHandler *handler = nullptr;
        descriptor->GetMediaTypeHandler(&handler);
        DWORD types = 0;
        handler->GetMediaTypeCount(&types);
        CHECK(types == 2, "%lu media types", types);
        IMFMediaType *type = nullptr;
        handler->GetMediaTypeByIndex(yuy2 ? 1 : 0, &type);
        GUID subtype = {};
        type->GetGUID(MF_MT_SUBTYPE, &subtype);
        CHECK(IsEqualGUID(subtype, yuy2 ? MFVideoFormat_YUY2 : MFVideoFormat_NV12), "wrong format");
        UINT32 width = 0, height = 0;
        MFGetAttributeSize(type, MF_MT_FRAME_SIZE, &width, &height);
        CHECK(width == kWidth && height == kHeight, "size %ux%u", width, height);
        CHECK(SUCCEEDED(handler->SetCurrentMediaType(type)), "couldn't choose the format");
        Release(type);
        Release(handler);
        Release(descriptor);

        PROPVARIANT start;
        PropVariantInit(&start);
        hr = source->Start(presentation, nullptr, &start);
        CHECK(SUCCEEDED(hr), "Start failed: 0x%08lx", static_cast<unsigned long>(hr));
        Release(presentation);

        IMFMediaEventGenerator *sourceEvents = nullptr;
        source->QueryInterface(__uuidof(IMFMediaEventGenerator), reinterpret_cast<void **>(&sourceEvents));
        IUnknown *newStream = nullptr;
        CHECK(WaitForEvent(sourceEvents, round == 0 ? MENewStream : MEUpdatedStream, 5000, &newStream) && newStream, "no new-stream event");
        CHECK(WaitForEvent(sourceEvents, MESourceStarted, 5000, nullptr), "no started event");
        Release(sourceEvents);
        IMFMediaStream *stream = nullptr;
        CHECK(SUCCEEDED(newStream->QueryInterface(__uuidof(IMFMediaStream), reinterpret_cast<void **>(&stream))), "the stream isn't a media stream");
        Release(newStream);

        int result = ExpectRedSample(stream, yuy2);
        if (result != 0) return result;
        CHECK(connected() == 1, "the app's end doesn't see the camera connected");

        Release(stream);
        CHECK(SUCCEEDED(source->Stop()), "Stop failed");
        Sleep(300);
        CHECK(connected() == 0, "the app's end still sees the camera connected after Stop");
    }

    CHECK(SUCCEEDED(source->Shutdown()), "Shutdown failed");
    Release(sourceEx);
    Release(source);
    Release(factory);
    g_sending = false;
    WaitForSingleObject(sender, 3000);
    stopAll();
    printf("OK\n");
    fflush(stdout);
    RunVirtualPhase(dll);
    MFShutdown();
    return g_failures;
}
