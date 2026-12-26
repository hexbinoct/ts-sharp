# Builds .NET's own collector, with the faults of gcfaults.patch in it, as a stand-alone library.
# scripts/build_faulty_gc.py makes the patched copy of the sources and calls this.
cmake_minimum_required(VERSION 3.20)
project(gcfaults C CXX)
set(CMAKE_C_STANDARD 11)
set(CMAKE_CXX_STANDARD 17)
set(CMAKE_POSITION_INDEPENDENT_CODE ON)
set(CMAKE_CXX_VISIBILITY_PRESET hidden)

set(GC ${GC_SOURCE}/coreclr/gc)
set(MINIPAL ${GC_SOURCE}/native/minipal)
set(CLR_CMAKE_TARGET_LINUX 1)

include(${GC}/unix/configure.cmake) # writes config.gc.h
include(${MINIPAL}/configure.cmake) # writes minipalconfig.h

file(GLOB MINIPAL_SOURCES ${MINIPAL}/*.c)
list(FILTER MINIPAL_SOURCES EXCLUDE REGEX "sansupport|unicodedata_tool")

set(COMMON gceventstatus gcconfig gccommon gcscan handletable handletablecore handletablescan objecthandle softwarewritewatch
    gchandletable gcload gcbridge handletablecache
    unix/gcenv.unix unix/numasupport unix/events unix/cgroup)
set(HEAP gcee gc init no_gc finalization dynamic_tuning region_free_list region_allocator memory sweep collect diagnostics
    dynamic_heap_count card_table relocate_compact mark_phase background interface allocation plan_phase regions_segments)
list(TRANSFORM COMMON REPLACE "(.+)" "${GC}/\\1.cpp")
list(TRANSFORM HEAP REPLACE "(.+)" "${GC}/\\1.cpp")
file(GLOB VXSORT ${GC}/vxsort/*.cpp ${GC}/vxsort/smallsort/*.cpp)
list(FILTER VXSORT EXCLUDE REGEX "dummy|neon|NEON|scalar")
set_source_files_properties(${VXSORT} PROPERTIES COMPILE_OPTIONS -mavx2)

add_library(gcfaults SHARED ${COMMON} ${HEAP} ${VXSORT} ${MINIPAL_SOURCES})
target_include_directories(gcfaults PRIVATE ${GC} ${GC}/env ${GC}/unix ${GC_SOURCE}/native ${CMAKE_CURRENT_BINARY_DIR})
target_compile_definitions(gcfaults PRIVATE HOST_64BIT TARGET_64BIT HOST_AMD64 TARGET_AMD64 HOST_UNIX TARGET_UNIX
    HOST_LINUX TARGET_LINUX BUILD_AS_STANDALONE FEATURE_STANDALONE_GC VERIFY_HEAP GC_CONFIG_DRIVEN NDEBUG _GNU_SOURCE
    FEATURE_MANUALLY_MANAGED_CARD_BUNDLES FEATURE_USE_SOFTWARE_WRITE_WATCH_FOR_GC_HEAP)
target_compile_options(gcfaults PRIVATE -O2 -g1 -w -fno-strict-aliasing -mcx16 $<$<COMPILE_LANGUAGE:CXX>:-fno-exceptions -fno-rtti -fms-extensions>)
target_link_libraries(gcfaults PRIVATE pthread dl -Wl,--no-undefined)
