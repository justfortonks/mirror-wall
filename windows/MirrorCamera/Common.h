// Shared by MirrorCamera.dll's two halves: the camera Windows' Frame Server loads (Source.cpp) and
// the sender the app uses to give it the Stage's picture (Server.cpp, Camera.cpp).
#pragma once

#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#include <windows.h>
#include <unknwn.h>
#include <cstdint>

namespace mw {

// Two cameras are built from these same sources: "Mirror Wall Stage" (MirrorCamera.dll, 1280 x 720 at
// 30 pictures a second) and "Mirror Wall Stage (Small)" (MirrorCameraSmall.dll, built with MW_SMALL:
// 640 x 360 at 15, for a poor connection). Each has its own COM class, pipe, name and size.
#ifdef MW_SMALL
// The camera's COM class: HKLM\SOFTWARE\Classes\CLSID\{3C8F5A71-B2D4-4E96-8A13-6F0D9E7C4B52}.
extern const GUID kCameraClsid;
constexpr wchar_t kCameraClsidText[] = L"{3C8F5A71-B2D4-4E96-8A13-6F0D9E7C4B52}";
constexpr wchar_t kCameraName[] = L"Mirror Wall Stage (Small)";
constexpr wchar_t kCameraRegistryName[] = L"Mirror Wall Stage (Small) camera";
constexpr wchar_t kPipeName[] = L"\\\\.\\pipe\\MirrorWallStageCameraSmall";
constexpr uint32_t kWidth = 640;
constexpr uint32_t kHeight = 360;
constexpr uint32_t kFramesPerSecond = 15;
#else
// The camera's COM class: HKLM\SOFTWARE\Classes\CLSID\{7A3E9C52-4D18-4F6B-9E21-5B8C0D1F6A47}.
// Windows' Frame Server creates it by this number when an app opens the "Mirror Wall Stage" camera.
extern const GUID kCameraClsid;
constexpr wchar_t kCameraClsidText[] = L"{7A3E9C52-4D18-4F6B-9E21-5B8C0D1F6A47}";
constexpr wchar_t kCameraName[] = L"Mirror Wall Stage";
constexpr wchar_t kCameraRegistryName[] = L"Mirror Wall Stage camera";
// The app serves the Stage's pictures on this pipe and the camera (inside Frame Server, a different
// account and session) reads them. The camera is the pipe's client, so it can come and go.
constexpr wchar_t kPipeName[] = L"\\\\.\\pipe\\MirrorWallStageCamera";
constexpr uint32_t kWidth = 1280;
constexpr uint32_t kHeight = 720;
constexpr uint32_t kFramesPerSecond = 30;
#endif

// What the pipe carries: a Header, then NV12 pictures of Width x Height one after another.
constexpr uint32_t kMagic = 0x4D435753;  // "SWCM" in memory
constexpr uint32_t kVersion = 1;
constexpr uint32_t kFrameBytes = kWidth * kHeight * 3 / 2;
constexpr long long kFrameDuration = 10000000LL / kFramesPerSecond;  // 100-nanosecond units

struct Header {
    uint32_t magic;
    uint32_t version;
    uint32_t width;
    uint32_t height;
};

// Appends a line to %ProgramData%\Mirror Wall\camera.log and the debugger. The camera runs as Local
// Service where nothing else can be seen, so this is how its problems get found.
void Log(const wchar_t *format, ...);

// "{xxxxxxxx-...}" for the log; `text` takes at least 40 characters.
void GuidText(const GUID &guid, wchar_t *text);

// Pixel formats.
void BgraToNv12(const uint8_t *bgra, int stride, int width, int height, uint8_t *nv12);
void Nv12ToYuy2(const uint8_t *nv12, int width, int height, uint8_t *yuy2, int yuy2Pitch);
void FillBlackNv12(uint8_t *nv12, int width, int height);

// A COM pointer, as small as it needs to be.
template <class T>
class Com {
public:
    Com() = default;
    Com(T *pointer) : p_(pointer) { if (p_) p_->AddRef(); }
    Com(const Com &other) : p_(other.p_) { if (p_) p_->AddRef(); }
    Com(Com &&other) noexcept : p_(other.p_) { other.p_ = nullptr; }
    ~Com() { Reset(); }
    Com &operator=(const Com &other) {
        if (this != &other) {
            Reset();
            p_ = other.p_;
            if (p_) p_->AddRef();
        }
        return *this;
    }
    Com &operator=(Com &&other) noexcept {
        if (this != &other) {
            Reset();
            p_ = other.p_;
            other.p_ = nullptr;
        }
        return *this;
    }
    void Reset() {
        if (p_) {
            T *old = p_;
            p_ = nullptr;
            old->Release();
        }
    }
    T *Get() const { return p_; }
    T *operator->() const { return p_; }
    explicit operator bool() const { return p_ != nullptr; }
    // For functions that hand a new pointer back.
    T **Put() {
        Reset();
        return &p_;
    }
    void **PutVoid() { return reinterpret_cast<void **>(Put()); }
    // Hands the pointer over without releasing it.
    T *Detach() {
        T *old = p_;
        p_ = nullptr;
        return old;
    }

private:
    T *p_ = nullptr;
};

// A critical section that unlocks itself.
class Lock {
public:
    Lock() { InitializeCriticalSection(&cs_); }
    ~Lock() { DeleteCriticalSection(&cs_); }
    Lock(const Lock &) = delete;
    Lock &operator=(const Lock &) = delete;
    void Enter() { EnterCriticalSection(&cs_); }
    void Leave() { LeaveCriticalSection(&cs_); }

private:
    CRITICAL_SECTION cs_;
};

class Locked {
public:
    explicit Locked(Lock &lock) : lock_(lock) { lock_.Enter(); }
    ~Locked() { lock_.Leave(); }
    Locked(const Locked &) = delete;
    Locked &operator=(const Locked &) = delete;

private:
    Lock &lock_;
};

// How many objects and locks keep the DLL in memory (for DllCanUnloadNow).
extern volatile LONG g_objectCount;

}  // namespace mw
