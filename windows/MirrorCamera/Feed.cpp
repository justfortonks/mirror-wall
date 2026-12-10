#include "Feed.h"

#include <cstring>

namespace mw {

FrameFeed &FrameFeed::Get() {
    static FrameFeed feed;
    return feed;
}

FrameFeed::FrameFeed() {
    latest_ = new uint8_t[kFrameBytes];
    incoming_ = new uint8_t[kFrameBytes];
    FillBlackNv12(latest_, kWidth, kHeight);
    readEvent_ = CreateEventW(nullptr, TRUE, FALSE, nullptr);
}

void FrameFeed::Acquire() {
    Locked guard(lock_);
    if (users_++ > 0) return;
    stop_ = CreateEventW(nullptr, TRUE, FALSE, nullptr);
    // The thread keeps its own copy of the stop event: the members change as it is stopped and started.
    thread_ = CreateThread(nullptr, 0, ThreadMain, new ThreadArgs{this, stop_}, 0, nullptr);
    Log(L"Feed: started");
}

void FrameFeed::Release() {
    HANDLE thread = nullptr;
    HANDLE stop = nullptr;
    {
        Locked guard(lock_);
        if (users_ == 0 || --users_ > 0) return;
        thread = thread_;
        stop = stop_;
        thread_ = nullptr;
        stop_ = nullptr;
    }
    // Outside the lock: the thread takes it to hand over each picture.
    SetEvent(stop);
    WaitForSingleObject(thread, 5000);
    CloseHandle(thread);
    CloseHandle(stop);
    Locked guard(lock_);
    connected_ = false;
    hasFrame_ = false;
    Log(L"Feed: stopped");
}

bool FrameFeed::Copy(uint8_t *nv12) {
    Locked guard(lock_);
    if (connected_ && hasFrame_) {
        memcpy(nv12, latest_, kFrameBytes);
        return true;
    }
    FillBlackNv12(nv12, kWidth, kHeight);
    return false;
}

bool FrameFeed::Connected() {
    Locked guard(lock_);
    return connected_;
}

unsigned long long FrameFeed::Sequence() {
    Locked guard(lock_);
    return sequence_;
}

DWORD WINAPI FrameFeed::ThreadMain(LPVOID parameter) {
    ThreadArgs args = *static_cast<ThreadArgs *>(parameter);
    delete static_cast<ThreadArgs *>(parameter);
    args.feed->Run(args.stop);
    return 0;
}

HANDLE FrameFeed::Connect() {
    // Anonymous: the app's end of the pipe may read who connected, but never act as Local Service.
    HANDLE pipe = CreateFileW(kPipeName, GENERIC_READ, 0, nullptr, OPEN_EXISTING,
                              FILE_FLAG_OVERLAPPED | SECURITY_SQOS_PRESENT | SECURITY_ANONYMOUS, nullptr);
    if (pipe == INVALID_HANDLE_VALUE) {
        DWORD error = GetLastError();
        if (error == ERROR_PIPE_BUSY) WaitNamedPipeW(kPipeName, 200);
        return INVALID_HANDLE_VALUE;
    }
    return pipe;
}

bool FrameFeed::ReadExact(HANDLE pipe, HANDLE stop, uint8_t *destination, DWORD size) {
    DWORD done = 0;
    while (done < size) {
        OVERLAPPED overlapped = {};
        overlapped.hEvent = readEvent_;
        ResetEvent(readEvent_);
        DWORD got = 0;
        if (!ReadFile(pipe, destination + done, size - done, &got, &overlapped)) {
            if (GetLastError() != ERROR_IO_PENDING) return false;
            HANDLE waits[2] = {readEvent_, stop};
            DWORD result = WaitForMultipleObjects(2, waits, FALSE, INFINITE);
            if (result != WAIT_OBJECT_0) {
                CancelIoEx(pipe, &overlapped);
                GetOverlappedResult(pipe, &overlapped, &got, TRUE);
                return false;
            }
            if (!GetOverlappedResult(pipe, &overlapped, &got, FALSE)) return false;
        }
        if (got == 0) return false;
        done += got;
    }
    return true;
}

void FrameFeed::Run(HANDLE stop) {
    bool loggedWaiting = false;
    while (WaitForSingleObject(stop, 0) != WAIT_OBJECT_0) {
        HANDLE pipe = Connect();
        if (pipe == INVALID_HANDLE_VALUE) {
            if (!loggedWaiting) {
                Log(L"Feed: waiting for Mirror Wall's pipe (error %lu)", GetLastError());
                loggedWaiting = true;
            }
            WaitForSingleObject(stop, 250);
            continue;
        }
        loggedWaiting = false;
        Header header = {};
        if (!ReadExact(pipe, stop, reinterpret_cast<uint8_t *>(&header), sizeof(header)) || header.magic != kMagic ||
            header.version != kVersion || header.width != kWidth || header.height != kHeight) {
            Log(L"Feed: the app sent a header this camera can't use (magic %08x, version %u, %ux%u)", header.magic, header.version,
                header.width, header.height);
            CloseHandle(pipe);
            WaitForSingleObject(stop, 1000);
            continue;
        }
        {
            Locked guard(lock_);
            connected_ = true;
        }
        Log(L"Feed: connected to Mirror Wall (%ux%u)", header.width, header.height);
        while (ReadExact(pipe, stop, incoming_, kFrameBytes)) {
            Locked guard(lock_);
            uint8_t *older = latest_;
            latest_ = incoming_;
            incoming_ = older;
            hasFrame_ = true;
            frames_++;
            sequence_++;
        }
        CloseHandle(pipe);
        {
            Locked guard(lock_);
            connected_ = false;
        }
        Log(L"Feed: disconnected from Mirror Wall after %llu pictures", frames_);
    }
}

}  // namespace mw
