// The camera's side of the pipe: reads the Stage's pictures the app sends and keeps the newest one.
#pragma once

#include "Common.h"

namespace mw {

// One per process (Frame Server may hold several cameras' worth of streams, but there is one Stage).
// Streams call Acquire when they start and Release when they stop; while any is running, a thread
// keeps a connection to the app's pipe, reconnecting if the app comes and goes.
class FrameFeed {
public:
    static FrameFeed &Get();

    void Acquire();
    void Release();

    // Copies the newest picture (NV12, kWidth x kHeight) to `nv12`. Black when the app isn't sending.
    // Returns whether a picture from the app was used.
    bool Copy(uint8_t *nv12);

    // Whether the app is connected, for the log.
    bool Connected();

    // Counts the pictures the app has sent (it only grows), so a stream can tell a new picture from
    // the one it already delivered.
    unsigned long long Sequence();

private:
    FrameFeed();
    struct ThreadArgs {
        FrameFeed *feed;
        HANDLE stop;
    };
    static DWORD WINAPI ThreadMain(LPVOID args);
    void Run(HANDLE stop);
    HANDLE Connect();
    bool ReadExact(HANDLE pipe, HANDLE stop, uint8_t *destination, DWORD size);

    Lock lock_;
    int users_ = 0;
    HANDLE thread_ = nullptr;
    HANDLE stop_ = nullptr;
    HANDLE readEvent_ = nullptr;
    uint8_t *latest_ = nullptr;
    uint8_t *incoming_ = nullptr;
    bool hasFrame_ = false;
    bool connected_ = false;
    unsigned long long frames_ = 0;
    unsigned long long sequence_ = 0;
};

}  // namespace mw
