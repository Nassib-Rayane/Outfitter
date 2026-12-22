cmake_minimum_required(VERSION 3.24)

project(OutfitterProbe VERSION 1.0.0 LANGUAGES CXX)

set(CMAKE_CXX_STANDARD 23)
set(CMAKE_CXX_STANDARD_REQUIRED ON)

# Downloaded on the first build; build.ps1 -Checkouts uses copies already on the PC instead.
include(FetchContent)
set(BUILD_TESTING OFF CACHE BOOL "" FORCE)
set(BUILD_TOOLS OFF CACHE BOOL "" FORCE)
set(CMAKE_SKIP_INSTALL_RULES ON)
FetchContent_Declare(spdlog GIT_REPOSITORY https://github.com/gabime/spdlog.git GIT_TAG v1.17.0 OVERRIDE_FIND_PACKAGE)
FetchContent_Declare(directxtk GIT_REPOSITORY https://github.com/microsoft/DirectXTK.git GIT_TAG may2026 SOURCE_SUBDIR no-build OVERRIDE_FIND_PACKAGE)
FetchContent_Declare(rapidcsv GIT_REPOSITORY https://github.com/d99kris/rapidcsv.git GIT_TAG v8.90 SOURCE_SUBDIR no-build)
FetchContent_MakeAvailable(spdlog directxtk rapidcsv)
add_library(DirectXTK STATIC "${directxtk_SOURCE_DIR}/Src/SimpleMath.cpp")
target_include_directories(DirectXTK PUBLIC "${directxtk_SOURCE_DIR}/Inc" PRIVATE "${directxtk_SOURCE_DIR}/Src")
add_library(Microsoft::DirectXTK ALIAS DirectXTK)
set(RAPIDCSV_INCLUDE_DIRS "${rapidcsv_SOURCE_DIR}/src" CACHE PATH "rapidcsv include directory" FORCE)

set(BUILD_TESTS OFF CACHE BOOL "" FORCE)
set(ENABLE_SKYRIM_VR OFF CACHE BOOL "" FORCE)
# CommonLibSSE-NG v12.1.0
FetchContent_Declare(commonlibsse GIT_REPOSITORY https://github.com/alandtse/CommonLibVR.git GIT_TAG 8ffc2b74af015f837de53cc02b0cb470a15678e4)
FetchContent_MakeAvailable(commonlibsse)
include("${commonlibsse_SOURCE_DIR}/cmake/CommonLibSSE.cmake")

add_commonlibsse_plugin(${PROJECT_NAME}
	NAME "OutfitterProbe"
	AUTHOR "Outfitter"
	SOURCES src/main.cpp
)

target_compile_features(${PROJECT_NAME} PRIVATE cxx_std_23)
target_precompile_headers(${PROJECT_NAME} PRIVATE src/PCH.h)

if(MSVC)
	target_compile_options(${PROJECT_NAME} PRIVATE /W4 /permissive- /Zc:preprocessor /utf-8)
endif()
