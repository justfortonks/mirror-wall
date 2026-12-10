#include "Common.h"

#include <shlobj.h>
#include <cstdarg>
#include <cstdio>
#include <cstring>

namespace mw {

#ifdef MW_SMALL
const GUID kCameraClsid = {0x3c8f5a71, 0xb2d4, 0x4e96, {0x8a, 0x13, 0x6f, 0x0d, 0x9e, 0x7c, 0x4b, 0x52}};
#else
const GUID kCameraClsid = {0x7a3e9c52, 0x4d18, 0x4f6b, {0x9e, 0x21, 0x5b, 0x8c, 0x0d, 0x1f, 0x6a, 0x47}};
#endif

volatile LONG g_objectCount = 0;

// MARK: Log

static SRWLOCK g_logLock = SRWLOCK_INIT;

// Both cameras write the same log; this tells their lines apart.
#ifdef MW_SMALL
static const wchar_t kLogTag[] = L" small";
#else
static const wchar_t kLogTag[] = L"";
#endif

static bool LogPath(wchar_t *path, size_t count) {
    wchar_t base[MAX_PATH];
    if (FAILED(SHGetFolderPathW(nullptr, CSIDL_COMMON_APPDATA, nullptr, SHGFP_TYPE_CURRENT, base))) return false;
    _snwprintf(path, count, L"%s\\Mirror Wall", base);
    path[count - 1] = 0;
    CreateDirectoryW(path, nullptr);  // the installer makes it for everyone; this is for a copy run by hand
    _snwprintf(path, count, L"%s\\Mirror Wall\\camera.log", base);
    path[count - 1] = 0;
    return true;
}

void Log(const wchar_t *format, ...) {
    wchar_t text[600];
    va_list args;
    va_start(args, format);
    _vsnwprintf(text, 599, format, args);
    va_end(args);
    text[599] = 0;

    SYSTEMTIME now;
    GetLocalTime(&now);
    wchar_t exe[MAX_PATH] = L"";
    GetModuleFileNameW(nullptr, exe, MAX_PATH);
    const wchar_t *name = wcsrchr(exe, L'\\');
    name = name ? name + 1 : exe;
    wchar_t line[900];
    _snwprintf(line, 899, L"%04d-%02d-%02d %02d:%02d:%02d.%03d [%s%s %lu/%lu] %s\r\n", now.wYear, now.wMonth, now.wDay, now.wHour,
               now.wMinute, now.wSecond, now.wMilliseconds, name, kLogTag, GetCurrentProcessId(), GetCurrentThreadId(), text);
    line[899] = 0;
    OutputDebugStringW(line);

    wchar_t path[MAX_PATH + 40];
    if (!LogPath(path, _countof(path))) return;
    char utf8[2000];
    int bytes = WideCharToMultiByte(CP_UTF8, 0, line, -1, utf8, sizeof(utf8), nullptr, nullptr);
    if (bytes <= 1) return;

    AcquireSRWLockExclusive(&g_logLock);
    HANDLE file = CreateFileW(path, FILE_APPEND_DATA | FILE_READ_ATTRIBUTES, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
                              nullptr, OPEN_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
    if (file != INVALID_HANDLE_VALUE) {
        LARGE_INTEGER size;
        if (GetFileSizeEx(file, &size) && size.QuadPart > 400 * 1024) {
            // Keeps one older log beside the current one.
            CloseHandle(file);
            wchar_t old[MAX_PATH + 44];
            _snwprintf(old, _countof(old), L"%s.old", path);
            old[_countof(old) - 1] = 0;
            MoveFileExW(path, old, MOVEFILE_REPLACE_EXISTING);
            file = CreateFileW(path, FILE_APPEND_DATA, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE, nullptr, OPEN_ALWAYS,
                               FILE_ATTRIBUTE_NORMAL, nullptr);
        }
        if (file != INVALID_HANDLE_VALUE) {
            DWORD written;
            WriteFile(file, utf8, static_cast<DWORD>(bytes - 1), &written, nullptr);
            CloseHandle(file);
        }
    }
    ReleaseSRWLockExclusive(&g_logLock);
}

void GuidText(const GUID &guid, wchar_t *text) {
    _snwprintf(text, 40, L"{%08lX-%04X-%04X-%02X%02X-%02X%02X%02X%02X%02X%02X}", guid.Data1, guid.Data2, guid.Data3, guid.Data4[0], guid.Data4[1],
               guid.Data4[2], guid.Data4[3], guid.Data4[4], guid.Data4[5], guid.Data4[6], guid.Data4[7]);
    text[39] = 0;
}

// MARK: Pixel formats

static inline uint8_t Clamp(int value) { return static_cast<uint8_t>(value < 0 ? 0 : (value > 255 ? 255 : value)); }

// BT.709, limited range: what cameras send and what Teams and Zoom expect from an NV12 camera.
void BgraToNv12(const uint8_t *bgra, int stride, int width, int height, uint8_t *nv12) {
    uint8_t *yPlane = nv12;
    uint8_t *uvPlane = nv12 + static_cast<size_t>(width) * height;
    for (int y = 0; y < height; y += 2) {
        const uint8_t *row0 = bgra + static_cast<size_t>(y) * stride;
        const uint8_t *row1 = (y + 1 < height) ? row0 + stride : row0;
        uint8_t *yOut0 = yPlane + static_cast<size_t>(y) * width;
        uint8_t *yOut1 = (y + 1 < height) ? yOut0 + width : yOut0;
        uint8_t *uvOut = uvPlane + static_cast<size_t>(y / 2) * width;
        for (int x = 0; x < width; x += 2) {
            int sumR = 0, sumG = 0, sumB = 0;
            for (int dy = 0; dy < 2; dy++) {
                const uint8_t *row = dy == 0 ? row0 : row1;
                uint8_t *yOut = dy == 0 ? yOut0 : yOut1;
                for (int dx = 0; dx < 2; dx++) {
                    int px = (x + dx < width) ? x + dx : x;
                    const uint8_t *p = row + px * 4;
                    int b = p[0], g = p[1], r = p[2];
                    yOut[x + dx < width ? x + dx : x] = Clamp(((47 * r + 157 * g + 16 * b + 128) >> 8) + 16);
                    sumR += r;
                    sumG += g;
                    sumB += b;
                }
            }
            int r = (sumR + 2) >> 2, g = (sumG + 2) >> 2, b = (sumB + 2) >> 2;
            uvOut[x] = Clamp(((-26 * r - 87 * g + 112 * b + 128) >> 8) + 128);      // Cb (U)
            uvOut[x + 1] = Clamp(((112 * r - 102 * g - 10 * b + 128) >> 8) + 128);  // Cr (V)
        }
    }
}

void Nv12ToYuy2(const uint8_t *nv12, int width, int height, uint8_t *yuy2, int yuy2Pitch) {
    const uint8_t *yPlane = nv12;
    const uint8_t *uvPlane = nv12 + static_cast<size_t>(width) * height;
    for (int y = 0; y < height; y++) {
        const uint8_t *yRow = yPlane + static_cast<size_t>(y) * width;
        const uint8_t *uvRow = uvPlane + static_cast<size_t>(y / 2) * width;
        uint8_t *out = yuy2 + static_cast<size_t>(y) * yuy2Pitch;
        for (int x = 0; x < width; x += 2) {
            out[0] = yRow[x];
            out[1] = uvRow[x];
            out[2] = yRow[x + 1];
            out[3] = uvRow[x + 1];
            out += 4;
        }
    }
}

void FillBlackNv12(uint8_t *nv12, int width, int height) {
    size_t luma = static_cast<size_t>(width) * height;
    memset(nv12, 16, luma);
    memset(nv12 + luma, 128, luma / 2);
}

}  // namespace mw
