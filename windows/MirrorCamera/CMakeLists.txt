# Builds MirrorCamera.dll: the "Mirror Wall Stage" camera Windows' Frame Server loads, and the sender
# the app uses to give it the Stage's pictures. The installer registers it (regsvr32 does the same).
cmake_minimum_required(VERSION 3.20)
project(MirrorCamera CXX)

set(CMAKE_CXX_STANDARD 17)
# The camera runs inside a Windows service: no dependency on a runtime installed elsewhere.
set(CMAKE_MSVC_RUNTIME_LIBRARY "MultiThreaded$<$<CONFIG:Debug>:Debug>")

add_library(MirrorCamera SHARED
    Camera.cpp
    Common.cpp
    Feed.cpp
    Source.cpp
    MirrorCamera.def
)
target_compile_definitions(MirrorCamera PRIVATE _CRT_SECURE_NO_WARNINGS WIN32_LEAN_AND_MEAN NOMINMAX WINVER=0x0A00 _WIN32_WINNT=0x0A00 UNICODE _UNICODE)
target_compile_options(MirrorCamera PRIVATE /W3 /utf-8)
target_link_libraries(MirrorCamera PRIVATE mfplat mf mfuuid advapi32 shell32 ole32 uuid)

# Runs the camera without Windows' Frame Server, to check the pipe and the pictures end to end.
add_executable(MirrorCameraTest Test.cpp)
target_compile_definitions(MirrorCameraTest PRIVATE _CRT_SECURE_NO_WARNINGS WIN32_LEAN_AND_MEAN NOMINMAX WINVER=0x0A00 _WIN32_WINNT=0x0A00 UNICODE _UNICODE)
target_compile_options(MirrorCameraTest PRIVATE /W3 /utf-8)
target_link_libraries(MirrorCameraTest PRIVATE mfplat mf mfreadwrite mfuuid ole32 uuid)
