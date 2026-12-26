// Reads the log of the recorder, and the names of the types from the symbols of the program.
#pragma once
#include "format.h"
#include <algorithm>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <fcntl.h>
#include <map>
#include <string>
#include <sys/mman.h>
#include <sys/stat.h>
#include <vector>

constexpr double MB = 1 << 20;

struct Log
{
    LogHeader header;
    const Obj* objects;
    const Chunk* chunks;
    const TraceInfo* traces; // the last one has no trace: it is the end of the process
    const TypeInfo* types;
    std::vector<std::string> names;
    int last; // number of traces

    Log(const char* path, const char* symbols)
    {
        int file = open(path, O_RDONLY);
        struct stat info;
        if (file < 0 || fstat(file, &info)) { perror(path); exit(1); }
        const char* data = (const char*)mmap(nullptr, info.st_size, PROT_READ, MAP_PRIVATE, file, 0);
        memcpy(&header, data, sizeof header);
        if (memcmp(header.magic, "GCSTUDY1", 8)) { fprintf(stderr, "%s: not a log\n", path); exit(1); }
        objects = (const Obj*)(data + sizeof header);
        chunks = (const Chunk*)(objects + header.objects);
        traces = (const TraceInfo*)(chunks + header.chunks);
        types = (const TypeInfo*)(traces + header.traces);
        last = (int)header.traces - 1;
        names.resize(header.types, "?");
        if (!symbols) return;
        std::map<uint64_t, std::string> all;
        FILE* nm = popen(("nm '" + std::string(symbols) + "'").c_str(), "r");
        char line[65536];
        while (fgets(line, sizeof line, nm))
            if (const char* name = strstr(line, " _ZTV")) all[strtoull(line, nullptr, 16)] = Name(name + 5);
        pclose(nm);
        for (uint64_t i = 0; i < header.types; i++)
            if (auto it = all.find(types[i].address); it != all.end()) names[i] = it->second;
    }

    static std::string Name(std::string s)
    {
        s.erase(0, s.find_first_not_of("0123456789"));
        while (!s.empty() && s.back() == '\n') s.pop_back();
        for (const char* prefix : {"TsSharp_Compiler_TsSharp_", "S_P_CoreLib_System_Collections_Generic_", "S_P_CoreLib_System_", "S_P_CoreLib_"})
            for (size_t at; (at = s.find(prefix)) != std::string::npos;) s.erase(at, strlen(prefix));
        return s;
    }

    bool HasPointers(uint16_t type) const { return types[type].flags & 0x01000000; }
    // The trace with the largest heap.
    int Peak() const
    {
        return (int)(std::max_element(traces, traces + last, [](auto& a, auto& b) { return a.liveBytes < b.liveBytes; }) - traces);
    }
    template <typename F> void ForEach(F f) const // (chunk, object)
    {
        for (uint64_t c = 0; c < header.chunks; c++)
            for (uint32_t i = 0; i < chunks[c].count; i++) f(chunks[c], objects[chunks[c].firstObj + i]);
    }
};

inline const char* PhaseNames[] = {"other", "parse", "bind", "check", "emit", "server"};

// The size classes of Go (internal/runtime/gc/sizeclasses.go), and the pages of 8 KB in one span of each.
inline const int GoClasses[] = {8, 16, 24, 32, 48, 64, 80, 96, 112, 128, 144, 160, 176, 192, 208, 224, 240, 256, 288, 320, 352, 384, 416, 448, 480, 512, 576, 640, 704,
    768, 896, 1024, 1152, 1280, 1408, 1536, 1792, 2048, 2304, 2688, 3072, 3200, 3456, 4096, 4864, 5376, 6144, 6528, 6784, 6912, 8192, 9472, 9728, 10240, 10880, 12288,
    13568, 14336, 16384, 18432, 19072, 20480, 21760, 24576, 27264, 28672, 32768};
inline const int GoPages[] = {1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 2, 1, 2, 1, 2, 1, 3, 2, 3, 1, 3, 2, 3, 4,
    5, 6, 1, 7, 6, 5, 4, 3, 5, 7, 2, 9, 7, 5, 8, 3, 10, 7, 4};
constexpr int GoClassCount = sizeof GoClasses / sizeof *GoClasses;

inline uint64_t GoSize(uint64_t size)
{
    if (size > 32768) return (size + 8191) / 8192 * 8192;
    return *std::lower_bound(GoClasses, GoClasses + GoClassCount, (int)size);
}
