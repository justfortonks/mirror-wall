// What the app uses: sends the Stage's pictures down the pipe and puts the camera in the list.
// Plus the COM entry points Windows (and the installer's registration) call.

#include "Common.h"
#include "Source.h"

#include <mfapi.h>
#include <mfidl.h>
#include <olectl.h>
#include <sddl.h>
#include <atomic>
#include <cstring>
#include <mutex>
#include <string>
#include <vector>

#if __has_include(<mfvirtualcamera.h>)
#include <mfvirtualcamera.h>
#define MW_HAS_VIRTUAL_CAMERA 1
#else
#define MW_HAS_VIRTUAL_CAMERA 0
#endif

static HMODULE g_module = nullptr;

BOOL APIENTRY DllMain(HMODULE module, DWORD reason, LPVOID) {
    if (reason == DLL_PROCESS_ATTACH) {
        g_module = module;
        DisableThreadLibraryCalls(module);
    }
    return TRUE;
}

namespace mw {

static std::wstring ModulePath() {
    wchar_t path[MAX_PATH * 2];
    DWORD length = GetModuleFileNameW(g_module, path, _countof(path));
    return std::wstring(path, length);
}

// MARK: The pipe the app serves

// Serves the Stage's pictures to whoever connects (Frame Server's camera), one at a time.
class FrameServer {
public:
    bool Start();
    void Stop();
    bool Connected() const { return connected_.load(); }
    void Submit(const uint8_t *bgra, int width, int height, int stride);

private:
    static DWORD WINAPI ThreadMain(LPVOID self) {
        static_cast<FrameServer *>(self)->Run();
        return 0;
    }
    void Run();
    bool WriteAll(HANDLE pipe, const void *data, DWORD size);
    bool BuildSecurity(SECURITY_ATTRIBUTES *attributes, PSECURITY_DESCRIPTOR *descriptor);

    HANDLE thread_ = nullptr;
    HANDLE stop_ = nullptr;
    HANDLE frameReady_ = nullptr;
    HANDLE ioEvent_ = nullptr;
    std::mutex mutex_;
    std::vector<uint8_t> pending_;  // BGRA, kWidth x kHeight, tightly packed
    bool hasPending_ = false;
    std::atomic<bool> connected_{false};
    std::vector<uint8_t> nv12_;
};

// Frame Server runs as Local Service; the app runs as the signed-in user. Everyone else is kept out.
bool FrameServer::BuildSecurity(SECURITY_ATTRIBUTES *attributes, PSECURITY_DESCRIPTOR *descriptor) {
    wchar_t *userSid = nullptr;
    HANDLE token = nullptr;
    std::wstring sddl = L"D:(A;;GA;;;SY)(A;;GA;;;BA)(A;;GA;;;LS)";
    if (OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY, &token)) {
        DWORD size = 0;
        GetTokenInformation(token, TokenUser, nullptr, 0, &size);
        std::vector<uint8_t> buffer(size);
        if (size && GetTokenInformation(token, TokenUser, buffer.data(), size, &size)) {
            auto *user = reinterpret_cast<TOKEN_USER *>(buffer.data());
            if (ConvertSidToStringSidW(user->User.Sid, &userSid)) {
                sddl += L"(A;;GA;;;";
                sddl += userSid;
                sddl += L")";
                LocalFree(userSid);
            }
        }
        CloseHandle(token);
    }
    if (!ConvertStringSecurityDescriptorToSecurityDescriptorW(sddl.c_str(), SDDL_REVISION_1, descriptor, nullptr)) return false;
    attributes->nLength = sizeof(SECURITY_ATTRIBUTES);
    attributes->lpSecurityDescriptor = *descriptor;
    attributes->bInheritHandle = FALSE;
    return true;
}

bool FrameServer::Start() {
    if (thread_) return true;
    stop_ = CreateEventW(nullptr, TRUE, FALSE, nullptr);
    frameReady_ = CreateEventW(nullptr, FALSE, FALSE, nullptr);
    ioEvent_ = CreateEventW(nullptr, TRUE, FALSE, nullptr);
    pending_.assign(static_cast<size_t>(kWidth) * kHeight * 4, 0);
    nv12_.assign(kFrameBytes, 0);
    hasPending_ = false;
    thread_ = CreateThread(nullptr, 0, ThreadMain, this, 0, nullptr);
    return thread_ != nullptr;
}

void FrameServer::Stop() {
    if (!thread_) return;
    SetEvent(stop_);
    WaitForSingleObject(thread_, 5000);
    CloseHandle(thread_);
    CloseHandle(stop_);
    CloseHandle(frameReady_);
    CloseHandle(ioEvent_);
    thread_ = stop_ = frameReady_ = ioEvent_ = nullptr;
    connected_ = false;
}

void FrameServer::Submit(const uint8_t *bgra, int width, int height, int stride) {
    if (!thread_ || width != static_cast<int>(kWidth) || height != static_cast<int>(kHeight)) return;
    {
        std::lock_guard<std::mutex> guard(mutex_);
        for (int row = 0; row < height; row++) memcpy(pending_.data() + static_cast<size_t>(row) * width * 4, bgra + static_cast<size_t>(row) * stride, static_cast<size_t>(width) * 4);
        hasPending_ = true;
    }
    SetEvent(frameReady_);
}

bool FrameServer::WriteAll(HANDLE pipe, const void *data, DWORD size) {
    const uint8_t *bytes = static_cast<const uint8_t *>(data);
    DWORD done = 0;
    while (done < size) {
        OVERLAPPED overlapped = {};
        overlapped.hEvent = ioEvent_;
        ResetEvent(ioEvent_);
        DWORD wrote = 0;
        if (!WriteFile(pipe, bytes + done, size - done, &wrote, &overlapped)) {
            if (GetLastError() != ERROR_IO_PENDING) return false;
            HANDLE waits[2] = {ioEvent_, stop_};
            // A camera that has stopped reading for three seconds has gone away.
            DWORD result = WaitForMultipleObjects(2, waits, FALSE, 3000);
            if (result != WAIT_OBJECT_0) {
                CancelIoEx(pipe, &overlapped);
                GetOverlappedResult(pipe, &overlapped, &wrote, TRUE);
                return false;
            }
            if (!GetOverlappedResult(pipe, &overlapped, &wrote, FALSE)) return false;
        }
        if (wrote == 0) return false;
        done += wrote;
    }
    return true;
}

void FrameServer::Run() {
    SECURITY_ATTRIBUTES attributes = {};
    PSECURITY_DESCRIPTOR descriptor = nullptr;
    bool secured = BuildSecurity(&attributes, &descriptor);
    if (!secured) Log(L"Server: couldn't build the pipe's access list (error %lu)", GetLastError());
    HANDLE connectEvent = CreateEventW(nullptr, TRUE, FALSE, nullptr);
    std::vector<uint8_t> local(static_cast<size_t>(kWidth) * kHeight * 4);
    bool reportedPipeError = false;

    while (WaitForSingleObject(stop_, 0) != WAIT_OBJECT_0) {
        HANDLE pipe = CreateNamedPipeW(kPipeName, PIPE_ACCESS_OUTBOUND | FILE_FLAG_OVERLAPPED | FILE_FLAG_FIRST_PIPE_INSTANCE,
                                       PIPE_TYPE_BYTE | PIPE_WAIT | PIPE_REJECT_REMOTE_CLIENTS, 1, kFrameBytes * 2, 0, 0,
                                       secured ? &attributes : nullptr);
        if (pipe == INVALID_HANDLE_VALUE) {
            // Usually the camera hasn't yet let go of the last connection's end: a moment's wait.
            DWORD error = GetLastError();
            if (!reportedPipeError) Log(L"Server: couldn't make the pipe (error %lu)", error);
            reportedPipeError = true;
            if (WaitForSingleObject(stop_, 250) == WAIT_OBJECT_0) break;
            continue;
        }
        reportedPipeError = false;
        OVERLAPPED connecting = {};
        connecting.hEvent = connectEvent;
        ResetEvent(connectEvent);
        bool ready = false;
        if (ConnectNamedPipe(pipe, &connecting)) {
            ready = true;
        } else {
            DWORD error = GetLastError();
            if (error == ERROR_PIPE_CONNECTED) {
                ready = true;
            } else if (error == ERROR_IO_PENDING) {
                HANDLE waits[2] = {connectEvent, stop_};
                if (WaitForMultipleObjects(2, waits, FALSE, INFINITE) == WAIT_OBJECT_0) {
                    ready = true;
                } else {
                    CancelIoEx(pipe, &connecting);
                }
            }
        }
        if (!ready) {
            CloseHandle(pipe);
            continue;
        }

        Header header = {kMagic, kVersion, kWidth, kHeight};
        if (!WriteAll(pipe, &header, sizeof(header))) {
            CloseHandle(pipe);
            continue;
        }
        connected_ = true;
        Log(L"Server: the camera connected");
        unsigned long long sent = 0;
        bool haveLast = false;
        while (WaitForSingleObject(stop_, 0) != WAIT_OBJECT_0) {
            // A new picture, or after half a second the last one again, which also finds out the
            // camera has gone.
            HANDLE waits[2] = {frameReady_, stop_};
            DWORD result = WaitForMultipleObjects(2, waits, FALSE, 500);
            if (result == WAIT_OBJECT_0 + 1) break;
            bool fresh = false;
            {
                std::lock_guard<std::mutex> guard(mutex_);
                if (hasPending_) {
                    local.swap(pending_);
                    hasPending_ = false;
                    fresh = true;
                }
            }
            if (fresh) {
                BgraToNv12(local.data(), kWidth * 4, kWidth, kHeight, nv12_.data());
                haveLast = true;
            }
            if (!haveLast) continue;
            if (!WriteAll(pipe, nv12_.data(), kFrameBytes)) break;
            sent++;
        }
        connected_ = false;
        DisconnectNamedPipe(pipe);
        CloseHandle(pipe);
        Log(L"Server: the camera left after %llu pictures", sent);
    }
    CloseHandle(connectEvent);
    if (descriptor) LocalFree(descriptor);
}

static FrameServer g_server;

// MARK: The camera in Windows' list

#if MW_HAS_VIRTUAL_CAMERA
typedef HRESULT(WINAPI *CreateVirtualCameraFn)(MFVirtualCameraType, MFVirtualCameraLifetime, MFVirtualCameraAccess, LPCWSTR, LPCWSTR, const GUID *,
                                                ULONG, IMFVirtualCamera **);

static CreateVirtualCameraFn FindCreateVirtualCamera() {
    HMODULE sensorGroup = LoadLibraryW(L"mfsensorgroup.dll");
    if (!sensorGroup) return nullptr;
    return reinterpret_cast<CreateVirtualCameraFn>(GetProcAddress(sensorGroup, "MFCreateVirtualCamera"));
}

// The camera lives as long as this thread keeps it: it's removed when asked to stop (and by Windows
// if the app dies).
static HANDLE g_cameraThread = nullptr;
static HANDLE g_cameraStop = nullptr;
static HANDLE g_cameraStarted = nullptr;
static volatile HRESULT g_cameraResult = E_FAIL;

static DWORD WINAPI CameraThread(LPVOID) {
    HRESULT com = CoInitializeEx(nullptr, COINIT_MULTITHREADED);
    HRESULT started = MFStartup(MF_VERSION, MFSTARTUP_FULL);
    Com<IMFVirtualCamera> camera;
    HRESULT hr = started;
    if (SUCCEEDED(hr)) {
        CreateVirtualCameraFn create = FindCreateVirtualCamera();
        if (!create) {
            hr = HRESULT_FROM_WIN32(ERROR_PROC_NOT_FOUND);
        } else {
            hr = create(MFVirtualCameraType_SoftwareCameraSource, MFVirtualCameraLifetime_Session, MFVirtualCameraAccess_CurrentUser, kCameraName,
                        kCameraClsidText, nullptr, 0, camera.Put());
            Log(L"Camera: MFCreateVirtualCamera returned 0x%08x", static_cast<unsigned>(hr));
            if (SUCCEEDED(hr)) {
                hr = camera->Start(nullptr);
                Log(L"Camera: Start returned 0x%08x", static_cast<unsigned>(hr));
            }
        }
    }
    g_cameraResult = hr;
    SetEvent(g_cameraStarted);
    if (SUCCEEDED(hr)) {
        WaitForSingleObject(g_cameraStop, INFINITE);
        camera->Stop();
        camera->Remove();
        camera->Shutdown();
        Log(L"Camera: removed");
    }
    camera.Reset();
    if (SUCCEEDED(started)) MFShutdown();
    if (SUCCEEDED(com)) CoUninitialize();
    return 0;
}
#endif

static bool IsRegisteredHere() {
    wchar_t key[160];
    _snwprintf(key, _countof(key), L"SOFTWARE\\Classes\\CLSID\\%s\\InprocServer32", kCameraClsidText);
    wchar_t value[MAX_PATH * 2];
    DWORD size = sizeof(value);
    if (RegGetValueW(HKEY_LOCAL_MACHINE, key, nullptr, RRF_RT_REG_SZ, nullptr, value, &size) != ERROR_SUCCESS) return false;
    return _wcsicmp(value, ModulePath().c_str()) == 0;
}

}  // namespace mw

using namespace mw;

// MARK: What the app calls

extern "C" {

// Whether this Windows has virtual cameras (Windows 11).
__declspec(dllexport) int mw_camera_supported() {
#if MW_HAS_VIRTUAL_CAMERA
    return FindCreateVirtualCamera() != nullptr ? 1 : 0;
#else
    return 0;
#endif
}

// Whether Windows knows this copy of the DLL as the camera (the installer registers it).
__declspec(dllexport) int mw_camera_registered() { return IsRegisteredHere() ? 1 : 0; }

// Starts serving pictures, without adding the camera to Windows' list (for tests).
__declspec(dllexport) int mw_camera_start_server() { return g_server.Start() ? 0 : -1; }

// Starts serving pictures and puts "Mirror Wall Stage" in Windows' camera list. Returns 0 or an HRESULT.
__declspec(dllexport) int mw_camera_start() {
    if (!g_server.Start()) return static_cast<int>(E_FAIL);
#if MW_HAS_VIRTUAL_CAMERA
    if (g_cameraThread) return 0;
    if (!IsRegisteredHere()) {
        Log(L"Camera: not registered for %s", ModulePath().c_str());
        g_server.Stop();
        return static_cast<int>(REGDB_E_CLASSNOTREG);
    }
    g_cameraStop = CreateEventW(nullptr, TRUE, FALSE, nullptr);
    g_cameraStarted = CreateEventW(nullptr, TRUE, FALSE, nullptr);
    g_cameraResult = E_FAIL;
    g_cameraThread = CreateThread(nullptr, 0, CameraThread, nullptr, 0, nullptr);
    HRESULT hr = E_FAIL;
    if (g_cameraThread) {
        hr = WaitForSingleObject(g_cameraStarted, 15000) == WAIT_OBJECT_0 ? g_cameraResult : HRESULT_FROM_WIN32(WAIT_TIMEOUT);
    }
    if (FAILED(hr)) {
        if (g_cameraThread) {
            SetEvent(g_cameraStop);
            WaitForSingleObject(g_cameraThread, 5000);
            CloseHandle(g_cameraThread);
        }
        CloseHandle(g_cameraStop);
        CloseHandle(g_cameraStarted);
        g_cameraThread = g_cameraStop = g_cameraStarted = nullptr;
        g_server.Stop();
        return static_cast<int>(hr);
    }
    return 0;
#else
    g_server.Stop();
    return static_cast<int>(E_NOTIMPL);
#endif
}

__declspec(dllexport) void mw_camera_stop() {
#if MW_HAS_VIRTUAL_CAMERA
    if (g_cameraThread) {
        SetEvent(g_cameraStop);
        WaitForSingleObject(g_cameraThread, 10000);
        CloseHandle(g_cameraThread);
        CloseHandle(g_cameraStop);
        CloseHandle(g_cameraStarted);
        g_cameraThread = g_cameraStop = g_cameraStarted = nullptr;
    }
#endif
    g_server.Stop();
}

// Whether the camera is open in some app right now.
__declspec(dllexport) int mw_camera_connected() { return g_server.Connected() ? 1 : 0; }

// Gives the camera the Stage's newest picture: BGRA, 1280 x 720.
__declspec(dllexport) void mw_camera_send(const unsigned char *bgra, int width, int height, int stride) { g_server.Submit(bgra, width, height, stride); }

}  // extern "C"

// MARK: What COM calls

STDAPI DllGetClassObject(REFCLSID clsid, REFIID riid, void **object) {
    if (!object) return E_POINTER;
    *object = nullptr;
    if (!IsEqualCLSID(clsid, kCameraClsid)) return CLASS_E_CLASSNOTAVAILABLE;
    static CameraFactory factory;
    return factory.QueryInterface(riid, object);
}

STDAPI DllCanUnloadNow() { return g_objectCount == 0 ? S_OK : S_FALSE; }

STDAPI DllRegisterServer() {
    wchar_t key[160];
    _snwprintf(key, _countof(key), L"SOFTWARE\\Classes\\CLSID\\%s", kCameraClsidText);
    std::wstring path = ModulePath();
    std::wstring inproc = std::wstring(key) + L"\\InprocServer32";
    const wchar_t name[] = L"Mirror Wall Stage camera";
    LONG result = RegSetKeyValueW(HKEY_LOCAL_MACHINE, key, nullptr, REG_SZ, name, sizeof(name));
    if (result == ERROR_SUCCESS) result = RegSetKeyValueW(HKEY_LOCAL_MACHINE, inproc.c_str(), nullptr, REG_SZ, path.c_str(), static_cast<DWORD>((path.size() + 1) * sizeof(wchar_t)));
    const wchar_t both[] = L"Both";
    if (result == ERROR_SUCCESS) result = RegSetKeyValueW(HKEY_LOCAL_MACHINE, inproc.c_str(), L"ThreadingModel", REG_SZ, both, sizeof(both));
    Log(L"Registered %s as the camera (%ld)", path.c_str(), result);
    return result == ERROR_SUCCESS ? S_OK : SELFREG_E_CLASS;
}

STDAPI DllUnregisterServer() {
    wchar_t key[160];
    _snwprintf(key, _countof(key), L"SOFTWARE\\Classes\\CLSID\\%s", kCameraClsidText);
    LONG result = RegDeleteTreeW(HKEY_LOCAL_MACHINE, key);
    Log(L"Unregistered the camera (%ld)", result);
    return (result == ERROR_SUCCESS || result == ERROR_FILE_NOT_FOUND) ? S_OK : SELFREG_E_CLASS;
}
