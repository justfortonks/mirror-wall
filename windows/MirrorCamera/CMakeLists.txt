# Builds the two cameras Windows' Frame Server loads, and the sender the app uses to give them the
# Stage's pictures: MirrorCamera.dll ("Mirror Wall Stage", 1280 x 720 at 30) and MirrorCameraSmall.dll
# ("Mirror Wall Stage (Small)", 640 x 360 at 15, for a poor connection). Same sources; MW_SMALL picks
# the small one's name, size, pipe and COM class. The installer registers both (regsvr32 does the same).
cmake_minimum_required(VERSION 3.20)
project(MirrorCamera CXX)

set(CMAKE_CXX_STANDARD 17)
# The camera runs inside a Windows service: no dependency on a runtime installed elsewhere.
set(CMAKE_MSVC_RUNTIME_LIBRARY "MultiThreaded$<$<CONFIG:Debug>:Debug>")

set(MW_COMMON_DEFINITIONS _CRT_SECURE_NO_WARNINGS WIN32_LEAN_AND_MEAN NOMINMAX WINVER=0x0A00 _WIN32_WINNT=0x0A00 UNICODE _UNICODE)

# The camera itself, and a program that runs it without Windows' Frame Server to check the pipe and the
# pictures end to end.
function(add_mirror_camera name definition_file small)
    add_library(${name} SHARED
        Camera.cpp
        Common.cpp
        Feed.cpp
        Source.cpp
        ${definition_file}
    )
    target_compile_definitions(${name} PRIVATE ${MW_COMMON_DEFINITIONS})
    target_compile_options(${name} PRIVATE /W3 /utf-8)
    target_link_libraries(${name} PRIVATE mfplat mf mfuuid advapi32 shell32 ole32 uuid)

    add_executable(${name}Test Test.cpp)
    target_compile_definitions(${name}Test PRIVATE ${MW_COMMON_DEFINITIONS})
    target_compile_options(${name}Test PRIVATE /W3 /utf-8)
    target_link_libraries(${name}Test PRIVATE mfplat mf mfreadwrite mfuuid ole32 uuid)

    if(small)
        target_compile_definitions(${name} PRIVATE MW_SMALL)
        target_compile_definitions(${name}Test PRIVATE MW_SMALL)
    endif()
endfunction()

add_mirror_camera(MirrorCamera MirrorCamera.def FALSE)
add_mirror_camera(MirrorCameraSmall MirrorCameraSmall.def TRUE)
