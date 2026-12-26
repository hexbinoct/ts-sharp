// The shape of the graph of objects in an image of the recorder, and the time it takes to mark it: markbench IMAGE [REPEATS [small]]
// The image is loaded at its original address, so that the distances, and the misses of cache and TLB, are those of the program. "small": no pages of 2 MB.
#include "format.h"
#include <algorithm>
#include <atomic>
#include <chrono>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <errno.h>
#include <fcntl.h>
#include <sys/mman.h>
#include <thread>
#include <unistd.h>
#include <vector>

struct MethodTable
{
    union { uint16_t componentSize; uint32_t flags; };
    uint32_t baseSize;
};
struct Object
{
    MethodTable* mt;
    uint32_t length;
    size_t Size() const
    {
        size_t size = mt->baseSize;
        if (mt->flags & 0x80000000) size += (size_t)mt->componentSize * length;
        return (size + 7) & ~(size_t)7;
    }
    bool HasPointers() const { return mt->flags & 0x01000000; }
};

template <typename F> inline __attribute__((always_inline)) void ForEachSlot(Object* o, F f)
{
    MethodTable* mt = o->mt;
    intptr_t count = ((intptr_t*)mt)[-1];
    size_t size = o->Size();
    if (count > 0)
    {
        intptr_t* series = (intptr_t*)mt - 1;
        do
        {
            Object** p = (Object**)((char*)o + *--series);
            Object** end = (Object**)((char*)p + (size_t)*--series + size);
            for (; p < end; p++) f(p);
        } while (--count);
    }
    else
    {
        uint32_t* items = (uint32_t*)((intptr_t*)mt - 3);
        char* p = (char*)o + ((intptr_t*)mt)[-2];
        char* end = (char*)o + size - 8;
        while (p < end)
            for (intptr_t i = 0; i > count; i--)
            {
                for (uint32_t k = items[2 * i]; k > 0; k--, p += 8) f((Object**)p);
                p += items[2 * i + 1];
            }
    }
}

ImageHeader image;
Object** roots;
uint64_t *liveBits, *marks, heapBytes;
uint8_t* lines; // one byte per 128 B

template <typename T> T* Reserve(uint64_t bytes, uint64_t at = 0, bool huge = false)
{
    void* p = mmap((void*)at, bytes, PROT_READ | PROT_WRITE, MAP_PRIVATE | MAP_ANONYMOUS | MAP_NORESERVE | (at ? MAP_FIXED_NOREPLACE : 0), -1, 0);
    if (p == MAP_FAILED) { fprintf(stderr, "no memory at %llx: %s\n", (unsigned long long)at, strerror(errno)); exit(1); }
    if (huge) madvise(p, bytes, MADV_HUGEPAGE);
    return (T*)p;
}

void ReadAll(int file, void* to, uint64_t bytes, uint64_t offset)
{
    for (uint64_t done = 0; done < bytes;)
    {
        ssize_t n = pread(file, (char*)to + done, std::min<uint64_t>(bytes - done, 1 << 30), offset + done);
        if (n <= 0) { perror("read"); exit(1); }
        done += n;
    }
}

void Load(const char* path, bool huge)
{
    int file = open(path, O_RDONLY);
    if (file < 0 || pread(file, &image, sizeof image, 0) != sizeof image || memcmp(image.magic, "GCIMAGE1", 8)) { perror(path); exit(1); }
    heapBytes = image.heapEnd - image.heapStart;
    Reserve<char>(image.typesEnd - image.typesStart, image.typesStart);
    ReadAll(file, (void*)image.typesStart, image.typesEnd - image.typesStart, image.typesOffset);
    Reserve<char>(heapBytes, image.heapStart, huge);
    for (off_t at = image.heapOffset, end; (at = lseek(file, at, SEEK_DATA)) >= 0; at = end)
    {
        end = lseek(file, at, SEEK_HOLE);
        ReadAll(file, (void*)(image.heapStart + at - image.heapOffset), end - at, at);
    }
    roots = (Object**)malloc(image.roots * 8 + 8);
    ReadAll(file, roots, image.roots * 8, image.rootsOffset);
    liveBits = Reserve<uint64_t>(heapBytes / 64 + 8);
    ReadAll(file, liveBits, heapBytes / 64, image.bitmapOffset);
    marks = Reserve<uint64_t>(heapBytes / 64 + 8, 0, huge);
    lines = Reserve<uint8_t>(heapBytes / 128 + 8, 0, huge);
    close(file);
}

inline uint64_t Bit(const void* p) { return ((uint64_t)p - image.heapStart) >> 3; }
inline bool InHeap(const void* p) { return (uint64_t)p - image.heapStart < heapBytes; }

template <typename F> void ForEachLive(F f)
{
    for (uint64_t w = 0; w < heapBytes / 512; w++)
        for (uint64_t bits = liveBits[w]; bits; bits &= bits - 1) f((Object*)(image.heapStart + (w * 64 + __builtin_ctzll(bits)) * 8));
}

void Shape()
{
    uint64_t slots = 0, nulls = 0, inside = 0, outside = 0, bytes = 0, objects = 0, leaves = 0, leafBytes = 0, scanned = 0;
    const uint64_t spans[] = {64, 128, 256, 4096, 32768, 262144, 2 << 20, 32 << 20};
    uint64_t near[9] = {}, forward = 0, density[10] = {};
    std::vector<uint8_t> degree(heapBytes / 8 + 1);
    std::vector<uint64_t> touched(heapBytes / 64 / 64 + 1), touchedPages(heapBytes / 4096 / 64 + 1);
    auto touch = [&](const void* p) {
        uint64_t line = ((uint64_t)p - image.heapStart) / 64;
        touched[line >> 6] |= 1ull << (line & 63);
        touchedPages[line / 64 >> 6] |= 1ull << (line / 64 & 63);
    };
    ForEachLive([&](Object* o) {
        objects++;
        size_t size = o->Size();
        bytes += size;
        touch(o);
        if (o->mt->flags & 0x80000000) touch(&o->length);
        if (!o->HasPointers())
        {
            leaves++;
            leafBytes += size;
            return;
        }
        uint64_t mine = 0;
        ForEachSlot(o, [&](Object** p) {
            touch(p);
            slots++;
            mine++;
            Object* child = *p;
            if (!child) { nulls++; return; }
            if (!InHeap(child)) { outside++; return; }
            inside++;
            if (degree[Bit(child)] < 255) degree[Bit(child)]++;
            forward += child > o;
            uint64_t a = (uint64_t)o - image.heapStart, b = (uint64_t)child - image.heapStart;
            int i = 0;
            while (i < 8 && a / spans[i] != b / spans[i]) i++;
            near[i]++;
        });
        scanned += size;
        density[std::min<uint64_t>(mine, 9)]++;
    });
    uint64_t touchedLines = 0, pages = 0;
    for (uint64_t w : touched) touchedLines += __builtin_popcountll(w);
    for (uint64_t w : touchedPages) pages += __builtin_popcountll(w);
    printf("%.2f M objects, %.1f MB, in %.0f MB of addresses; %.2f M (%.1f %%) with %.1f %% of the bytes have no references\n", objects / 1e6, bytes / 1048576.0, heapBytes / 1048576.0,
           leaves / 1e6, 100.0 * leaves / objects, 100.0 * leafBytes / bytes);
    printf("reference fields %.2f M (%.2f per object, %.1f %% of the bytes): null %.1f %%, heap %.1f %%, outside (frozen) %.1f %%; %.1f %% point to higher addresses\n", slots / 1e6, (double)slots / objects,
           800.0 * slots / bytes, 100.0 * nulls / slots, 100.0 * inside / slots, 100.0 * outside / slots, 100.0 * forward / inside);
    printf("a mark must touch %.2f M cache lines = %.1f MB of the heap, on %llu pages of 4 KB (%.1f MB)\n", touchedLines / 1e6, touchedLines / 16384.0, (unsigned long long)pages, pages / 256.0);
    printf("reference fields per object: 0: %.1f %%", 100.0 * leaves / objects);
    for (int i = 1; i < 10; i++) printf(", %d%s: %.1f %%", i, i == 9 ? "+" : "", 100.0 * density[i] / objects);
    printf("\nnearest common unit of a reference and its target:");
    const char* names[] = {"line of 64 B", "128 B", "256 B", "page of 4 KB", "block of 32 KB", "256 KB", "page of 2 MB", "32 MB", "none"};
    for (int i = 0; i < 9; i++) printf(" %s %.1f %%%s", names[i], 100.0 * near[i] / inside, i < 8 ? "," : "\n");
    uint64_t in[6] = {};
    ForEachLive([&](Object* o) {
        int d = degree[Bit(o)];
        in[d < 3 ? d : d < 10 ? 3 : d < 255 ? 4 : 5]++;
    });
    printf("references to an object: 0 (roots) %.1f %%, 1: %.1f %%, 2: %.1f %%, 3-9: %.1f %%, 10-254: %.2f %%, more: %.3f %%\n", 100.0 * in[0] / objects, 100.0 * in[1] / objects, 100.0 * in[2] / objects,
           100.0 * in[3] / objects, 100.0 * in[4] / objects, 100.0 * in[5] / objects);

    // Breadth first: the number of levels is the least number of steps that a parallel mark needs.
    memset(marks, 0, heapBytes / 64);
    std::vector<Object*> level, next;
    auto visit = [&](Object* o) {
        if (!o || !InHeap(o) || marks[Bit(o) >> 6] >> (Bit(o) & 63) & 1) return;
        marks[Bit(o) >> 6] |= 1ull << (Bit(o) & 63);
        next.push_back(o);
    };
    for (uint64_t i = 0; i < image.roots; i++) visit(roots[i]);
    int levels = 0;
    uint64_t narrow = 0, inNarrow = 0, seen = 0, steps4 = 0, steps16 = 0, half = 0;
    printf("levels (breadth first):");
    while (!next.empty())
    {
        level.swap(next);
        next.clear();
        levels++;
        seen += level.size();
        if (!half && seen * 2 > objects) half = levels;
        if (level.size() < 64) narrow++, inNarrow += level.size();
        steps4 += (level.size() + 3) / 4;
        steps16 += (level.size() + 15) / 16;
        if (levels <= 12 || levels % 100 == 0) printf(" %d: %zu", levels, level.size());
        for (Object* o : level)
            if (o->HasPointers()) ForEachSlot(o, [&](Object** p) { visit(*p); });
    }
    printf("\n%d levels; half of the objects within %llu; %llu levels have less than 64 objects, together %llu; found %llu; with steps of one object, 4 threads can be %.2f, 16 threads %.2f times as fast as one\n",
           levels, (unsigned long long)half, (unsigned long long)narrow, (unsigned long long)inNarrow, (unsigned long long)seen, (double)seen / steps4, (double)seen / steps16);
}

// ---- Marking

enum { InHeader = 1, MarkLines = 2, MarkLate = 4 };

constexpr int PacketSize = 1024;
struct Packet { Packet* next; int count; Object* items[PacketSize]; };

struct Pool // work to share
{
    std::atomic_flag lock = ATOMIC_FLAG_INIT;
    Packet* packets = nullptr;
    std::atomic<int> waiting{0}, available{0};
    int threads;
    void Put(Packet* p)
    {
        while (lock.test_and_set(std::memory_order_acquire)) __builtin_ia32_pause();
        p->next = packets;
        packets = p;
        available++;
        lock.clear(std::memory_order_release);
    }
    Packet* Get()
    {
        bool waits = false;
        while (true)
        {
            if (available.load(std::memory_order_relaxed))
            {
                if (waits) waiting--, waits = false;
                while (lock.test_and_set(std::memory_order_acquire)) __builtin_ia32_pause();
                Packet* p = packets;
                if (p) packets = p->next, available--;
                lock.clear(std::memory_order_release);
                if (p) return p;
            }
            if (!waits) waiting++, waits = true;
            if (waiting.load() == threads && !available.load()) return nullptr;
            __builtin_ia32_pause();
        }
    }
};

template <int Mode, bool Shared, int Ahead> struct Marker
{
    Pool& pool;
    std::vector<Object*> stack;
    size_t top = 0;
    uint64_t found = 0;
    explicit Marker(Pool& pool) : pool(pool), stack(1 << 16) {}

    static bool Mark(Object* o)
    {
        if constexpr (Mode & InHeader)
        {
            uint8_t* header = (uint8_t*)o - 1;
            if (*header & 0x20) return false;
            if constexpr (Shared) return !(__atomic_fetch_or(header, 0x20, __ATOMIC_RELAXED) & 0x20);
            *header |= 0x20;
            return true;
        }
        uint64_t* word = &marks[Bit(o) >> 6];
        uint64_t bit = 1ull << (Bit(o) & 63);
        if (*word & bit) return false;
        if constexpr (Shared) return !(__atomic_fetch_or(word, bit, __ATOMIC_RELAXED) & bit);
        *word |= bit;
        return true;
    }
    void Push(Object* o)
    {
        if (top == stack.size()) stack.resize(top * 2);
        stack[top++] = o;
    }
    void Found(Object* o)
    {
        if constexpr (Mode & (InHeader | MarkLate)) Push(o);
        else if (Mark(o)) Push(o);
    }
    void Scan(Object* o)
    {
        if constexpr (Mode & (InHeader | MarkLate))
            if (!Mark(o)) return;
        found++;
        if constexpr (Mode & MarkLines)
        {
            uint64_t start = (uint64_t)o - 8 - image.heapStart;
            for (uint64_t l = start / 128, last = (start + o->Size() - 1) / 128; l <= last; l++)
                if (!lines[l]) lines[l] = 1;
        }
        if (o->HasPointers())
            ForEachSlot(o, [&](Object** p) {
                if (InHeap(*p)) Found(*p);
            });
    }
    void Run()
    {
        Object* queue[Ahead + 1] = {};
        int at = 0, queued = 0;
        while (true)
        {
            while (top || queued)
            {
                Object* o;
                if constexpr (Ahead)
                {
                    // An object is looked at some steps after its cache line was asked for.
                    o = queue[at];
                    queued -= o != nullptr;
                    Object* next = top ? stack[--top] : nullptr;
                    if (next)
                    {
                        __builtin_prefetch((char*)next, 0);
                        if constexpr (Mode & MarkLate) __builtin_prefetch(&marks[Bit(next) >> 6], 1);
                        queued++;
                    }
                    queue[at] = next;
                    at = at + 1 == Ahead ? 0 : at + 1;
                    if (!o) continue;
                }
                else o = stack[--top];
                Scan(o);
                if constexpr (Shared)
                {
                    if (top > 2 * PacketSize && pool.available.load(std::memory_order_relaxed) < pool.threads)
                    {
                        // The oldest entries: they have the most below them.
                        Packet* p = new Packet;
                        p->count = PacketSize;
                        memcpy(p->items, stack.data(), sizeof p->items);
                        memmove(stack.data(), stack.data() + PacketSize, (top - PacketSize) * 8);
                        top -= PacketSize;
                        pool.Put(p);
                    }
                    else if (top > 32 && pool.waiting.load(std::memory_order_relaxed) > pool.available.load(std::memory_order_relaxed))
                    {
                        Packet* p = new Packet;
                        p->count = (int)std::min<size_t>(top / 2, PacketSize);
                        memcpy(p->items, stack.data(), p->count * 8);
                        memmove(stack.data(), stack.data() + p->count, (top - p->count) * 8);
                        top -= p->count;
                        pool.Put(p);
                    }
                }
            }
            Packet* p = pool.Get();
            if (!p) return;
            memcpy(stack.data(), p->items, p->count * 8);
            top = p->count;
            delete p;
        }
    }
};

template <int Mode, bool Shared, int Ahead> void Time(const char* name, int threads, int repeats)
{
    std::vector<double> times;
    uint64_t found = 0;
    for (int r = 0; r < repeats; r++)
    {
        memset(marks, 0, heapBytes / 64);
        memset(lines, 0, heapBytes / 128);
        if (Mode & InHeader) ForEachLive([](Object* o) { ((uint8_t*)o)[-1] &= ~0x20; });
        Pool pool;
        pool.threads = threads;
        std::vector<Marker<Mode, Shared, Ahead>*> markers;
        for (int i = 0; i < threads; i++) markers.push_back(new Marker<Mode, Shared, Ahead>(pool));
        auto start = std::chrono::steady_clock::now();
        for (uint64_t i = 0; i < image.roots; i++) markers[0]->Found(roots[i]);
        std::vector<std::thread> workers;
        for (int i = 1; i < threads; i++) workers.emplace_back([&, i] { markers[i]->Run(); });
        markers[0]->Run();
        for (auto& w : workers) w.join();
        times.push_back(std::chrono::duration<double, std::milli>(std::chrono::steady_clock::now() - start).count());
        found = 0;
        for (auto m : markers) found += m->found, delete m;
    }
    std::sort(times.begin(), times.end());
    double mid = times[times.size() / 2];
    printf("| %s | %d | %.1f | %.1f - %.1f | %.1f | %.2f |%s\n", name, threads, mid, times.front(), times.back(), mid * 1e6 / found, image.liveBytes / 1048576.0 / 1024 / mid * 1000,
           found == image.liveObjects ? "" : " WRONG");
    fflush(stdout);
}

int main(int argc, char** argv)
{
    if (argc < 2) return 1;
    int repeats = argc > 2 ? atoi(argv[2]) : 7;
    bool huge = !(argc > 3 && !strcmp(argv[3], "small"));
    Load(argv[1], huge);
    if (huge) Shape();
    if (!repeats) return 0;
    printf("\npages of %s\n\n| Mark | threads | ms, median | range | ns per object | GB/s of live heap |\n|---|---:|---:|---:|---:|---:|\n", huge ? "2 MB" : "4 KB");
    Time<0, false, 0>("bitmap", 1, repeats);
    Time<0, false, 4>("bitmap, 4 ahead", 1, repeats);
    Time<0, false, 8>("bitmap, 8 ahead", 1, repeats);
    Time<0, false, 16>("bitmap, 16 ahead", 1, repeats);
    Time<0, false, 32>("bitmap, 32 ahead", 1, repeats);
    Time<MarkLate, false, 16>("bitmap set late, 16 ahead", 1, repeats);
    Time<InHeader, false, 0>("bit in the header", 1, repeats);
    Time<InHeader, false, 16>("bit in the header, 16 ahead", 1, repeats);
    Time<MarkLines, false, 16>("bitmap and lines, 16 ahead", 1, repeats);
    for (int threads : {1, 2, 4})
    {
        Time<0, true, 0>("shared, bitmap", threads, repeats);
        Time<0, true, 16>("shared, bitmap, 16 ahead", threads, repeats);
        Time<MarkLines, true, 16>("shared, bitmap and lines, 16 ahead", threads, repeats);
        Time<InHeader, true, 16>("shared, bit in the header, 16 ahead", threads, repeats);
    }
}
