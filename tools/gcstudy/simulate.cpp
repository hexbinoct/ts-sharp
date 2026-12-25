// Replays the allocations and deaths of a log against different designs of a heap that does not move objects:
//     simulate LOG [develop]
// Time is counted in bytes allocated. A collection can only happen where the recorder made a trace.
#include "log.h"
#include <atomic>
#include <cmath>
#include <functional>
#include <thread>

struct Trace // the program, one entry per object, in the order of allocation
{
    std::vector<uint32_t> size8;
    std::vector<uint16_t> death;
    std::vector<uint8_t> thread, key[5];
    std::vector<uint64_t> epochEnd; // index of the first object after trace e
    std::vector<uint64_t> epochBytes;
    int epochs;
};
const char* KeyNames[] = {"one space", "without references apart", "by phase", "short-lived types apart (oracle)", "over 128 B apart"};

struct Result
{
    double footprint = 0, marked = 0; // MB
    int collections = 0;
    double lost = 0, freeLines = 0, freeBlocks = 0, used = 0, live = 0, holes = 0; // sums over the collections, MB; number of holes
    struct Step { double live, garbage, emptyBlocks, usable, lost, gaps, footprint; }; // MB; garbage: all that is free, lost: too small to be used
    std::vector<Step> steps;
    double refills = 0; // holes and blocks that were taken to allocate from
    double sweptBlocks = 0;
};

struct Policy
{
    double factor;    // collect after factor * live bytes were allocated
    double minimum;   // but not before that many MB
    int only = -1;    // or: one collection, at this trace
    double root = 0;  // or: after root * sqrt(live bytes) MB, with the live bytes in MB, too
    double young = 0; // in between, after that many MB, only the objects that are new since the last collection are looked at
    // 0: nothing to do, 1: new objects, 2: all. sinceFull counts what survived collections of new objects, and what is new.
    int Due(int epoch, double since, double sinceFull, double live) const
    {
        if (only >= 0) return epoch == only ? 2 : 0;
        if (sinceFull >= std::max({minimum * MB, factor * live, root * sqrt(live / MB) * MB})) return 2;
        return young && since >= young * MB ? 1 : 0;
    }
};

// Blocks of lines. Threads take whole free blocks, or the holes between the lines in use, and allocate by adding to a pointer.
struct MarkRegion
{
    const Trace& t;
    uint32_t block, line, minHole, largest; // bytes; larger objects than the last get pages of their own
    int key;
    int words;
    struct Context { int64_t block = -1; uint32_t at = 0, end = 0; };
    std::vector<uint64_t> marks;
    std::vector<uint8_t> keyOf, isFree;
    std::vector<uint32_t> free;
    std::vector<uint32_t> recyclable[8];
    size_t nextRecyclable[8] = {};
    std::vector<Context> contexts, overflow;
    std::vector<uint32_t> place; // in units of 8 bytes; ~0: large
    std::vector<uint64_t> live;
    uint64_t largeBytes = 0;
    Result result;

    MarkRegion(const Trace& t, uint32_t block, uint32_t line, uint32_t minHole, uint32_t largest, int key)
        : t(t), block(block), line(line), minHole(minHole), largest(largest), key(key), words((block / line + 63) / 64), contexts(256 * 8), overflow(256 * 8), place(t.size8.size())
    {
    }

    bool NextHole(Context& c)
    {
        if (c.block < 0) return false;
        uint64_t* m = &marks[c.block * words];
        uint32_t lines = block / line, i = (c.end + line - 1) / line;
        while (i < lines)
        {
            if (m[i >> 6] >> (i & 63) & 1) { i++; continue; }
            uint32_t start = i;
            while (i < lines && !(m[i >> 6] >> (i & 63) & 1)) i++;
            if ((i - start) * line < minHole) continue;
            c.at = start * line;
            c.end = i * line;
            result.refills++;
            return true;
        }
        return false;
    }
    void FreeBlock(Context& c, int k)
    {
        if (free.empty())
        {
            free.push_back((uint32_t)keyOf.size());
            keyOf.push_back(0);
            isFree.push_back(1);
            marks.resize(marks.size() + words);
        }
        c = {free.back(), 0, block};
        free.pop_back();
        keyOf[c.block] = k;
        isFree[c.block] = 0;
        result.refills++;
    }
    void Allocate(uint64_t o)
    {
        uint32_t size = t.size8[o] * 8;
        if (size > largest)
        {
            place[o] = ~0u;
            largeBytes += (size + 4095) / 4096 * 4096;
            return;
        }
        int k = t.key[key][o], i = t.thread[o] * 8 + k;
        Context* c = &contexts[i];
        if (c->at + size > c->end)
        {
            if (size > line && c->end - c->at >= minHole)
            {
                c = &overflow[i];
                if (c->at + size > c->end) FreeBlock(*c, k);
            }
            else
                while (true)
                {
                    while (NextHole(*c) && size > c->end - c->at) {}
                    if (c->block >= 0 && c->at + size <= c->end && c->end > c->at) break;
                    if (nextRecyclable[k] < recyclable[k].size()) *c = {recyclable[k][nextRecyclable[k]++], 0, 0};
                    else
                    {
                        FreeBlock(*c, k);
                        break;
                    }
                }
        }
        place[o] = (uint32_t)((c->block * block + c->at) / 8);
        c->at += size;
    }
    // Returns the bytes in use. Objects before the given one are not looked at, and count as in use.
    double Collect(int epoch, uint64_t firstNew)
    {
        std::fill(marks.begin(), marks.end(), 0);
        size_t kept = 0;
        double bytes = 0, smallBytes = 0;
        for (uint64_t o : live)
        {
            uint64_t size = t.size8[o] * 8ull;
            if (t.death[o] <= epoch && o >= firstNew)
            {
                if (place[o] == ~0u) largeBytes -= (size + 4095) / 4096 * 4096;
                continue;
            }
            live[kept++] = o;
            bytes += size;
            if (place[o] == ~0u) continue;
            smallBytes += size;
            uint64_t start = place[o] * 8ull, b = start / block, first = start % block / line, last = (start % block + size - 1) / line;
            for (uint64_t i = first; i <= last; i++) marks[b * words + (i >> 6)] |= 1ull << (i & 63);
        }
        live.resize(kept);
        for (auto& c : contexts) c = {};
        for (auto& c : overflow) c = {};
        for (auto& r : recyclable) r.clear();
        std::fill(nextRecyclable, nextRecyclable + 8, 0);
        free.clear();
        double freeBlocks = 0, freeLines = 0;
        uint32_t lines = block / line;
        for (size_t b = 0; b < keyOf.size(); b++)
        {
            uint64_t* m = &marks[b * words];
            uint64_t any = 0;
            for (int w = 0; w < words; w++) any |= m[w];
            if (!any)
            {
                if (!isFree[b]) freeBlocks++;
                isFree[b] = 1;
                free.push_back((uint32_t)b);
                continue;
            }
            uint32_t usable = 0;
            for (uint32_t i = 0; i < lines;)
            {
                if (m[i >> 6] >> (i & 63) & 1) { i++; continue; }
                uint32_t start = i;
                while (i < lines && !(m[i >> 6] >> (i & 63) & 1)) i++;
                if ((i - start) * line >= minHole) usable += (i - start) * line, result.holes++;

            }
            freeLines += usable;
            if (usable) recyclable[keyOf[b]].push_back((uint32_t)b);
        }
        std::reverse(free.begin(), free.end());
        double inUse = (keyOf.size() - free.size()) * (double)block;
        static thread_local double holesBefore;
        if (result.steps.empty()) holesBefore = 0;
        double empty = free.size() * (double)block, none = keyOf.size() * (double)block - smallBytes;
        result.steps.push_back({bytes / MB, none / MB, empty / MB, freeLines / MB, (none - empty - freeLines) / MB, result.holes - holesBefore, Footprint()});
        holesBefore = result.holes;
        result.freeBlocks += freeBlocks * block / MB;
        result.freeLines += freeLines / MB;
        result.lost += (inUse - freeLines - smallBytes) / MB;
        result.used += inUse / MB;
        result.live += smallBytes / MB;
        return bytes;
    }
    double Footprint() const { return (keyOf.size() * (double)block + largeBytes) / MB; }
};

// Every block holds objects of one size.
struct SizeClasses
{
    const Trace& t;
    std::vector<uint32_t> sizes, spanBytes; // of each class
    int key;
    struct Span { uint32_t kind, slots, next; std::vector<uint64_t> used; };
    std::vector<Span> spans;
    std::vector<uint32_t> freeIds;
    std::vector<std::vector<uint32_t>> partial;
    std::vector<int64_t> contexts;
    std::vector<uint64_t> place, live;
    uint64_t largeBytes = 0;
    double spanTotal = 0, pool = 0; // bytes of spans in use; free
    Result result;

    SizeClasses(const Trace& t, std::vector<uint32_t> sizes, std::vector<uint32_t> spanBytes, int key)
        : t(t), sizes(sizes), spanBytes(spanBytes), key(key), partial(sizes.size() * 8), contexts(256 * sizes.size() * 8, -1), place(t.size8.size())
    {
    }
    static bool Next(Span& s)
    {
        for (; s.next < s.slots; s.next++)
            if (!(s.used[s.next >> 6] >> (s.next & 63) & 1)) return true;
        return false;
    }
    void Allocate(uint64_t o)
    {
        uint32_t size = t.size8[o] * 8;
        if (size > sizes.back())
        {
            place[o] = ~0ull;
            largeBytes += (size + 8191) / 8192 * 8192;
            return;
        }
        uint32_t klass = (uint32_t)(std::lower_bound(sizes.begin(), sizes.end(), size) - sizes.begin()), kind = klass * 8 + t.key[key][o];
        int64_t& c = contexts[t.thread[o] * sizes.size() * 8 + kind];
        while (c < 0 || !Next(spans[c]))
        {
            result.refills++;
            if (!partial[kind].empty())
            {
                c = partial[kind].back();
                partial[kind].pop_back();
                spans[c].next = 0;
                continue;
            }
            uint32_t slots = spanBytes[klass] / sizes[klass];
            if (freeIds.empty()) freeIds.push_back((uint32_t)spans.size()), spans.push_back({});
            c = freeIds.back();
            freeIds.pop_back();
            spans[c] = {kind, slots, 0, std::vector<uint64_t>((slots + 63) / 64)};
            spanTotal += spanBytes[klass];
            pool = std::max(0.0, pool - spanBytes[klass]);
        }
        Span& s = spans[c];
        place[o] = (uint64_t)c << 32 | s.next++;
    }
    // Returns the bytes in use. Objects before the given one are not looked at, and count as in use.
    double Collect(int epoch, uint64_t firstNew)
    {
        for (Span& s : spans) std::fill(s.used.begin(), s.used.end(), 0);
        size_t kept = 0;
        double bytes = 0, smallBytes = 0;
        for (uint64_t o : live)
        {
            uint64_t size = t.size8[o] * 8ull;
            if (t.death[o] <= epoch && o >= firstNew)
            {
                if (place[o] == ~0ull) largeBytes -= (size + 8191) / 8192 * 8192;
                continue;
            }
            live[kept++] = o;
            bytes += size;
            if (place[o] == ~0ull) continue;
            smallBytes += size;
            uint32_t slot = (uint32_t)place[o];
            spans[place[o] >> 32].used[slot >> 6] |= 1ull << (slot & 63);
        }
        live.resize(kept);
        std::fill(contexts.begin(), contexts.end(), -1);
        for (auto& p : partial) p.clear();
        double freeSlots = 0, freeBlocks = 0;
        for (size_t i = 0; i < spans.size(); i++)
        {
            Span& s = spans[i];
            if (!s.slots) continue;
            uint32_t used = 0;
            for (uint64_t w : s.used) used += __builtin_popcountll(w);
            uint32_t klass = s.kind / 8;
            if (!used)
            {
                spanTotal -= spanBytes[klass];
                pool += spanBytes[klass];
                freeBlocks += spanBytes[klass];
                s = {};
                freeIds.push_back((uint32_t)i);
            }
            else if (used < s.slots)
            {
                partial[s.kind].push_back((uint32_t)i);
                freeSlots += (s.slots - used) * (double)sizes[klass];
            }
        }
        result.freeBlocks += freeBlocks / MB;
        result.freeLines += freeSlots / MB;
        result.lost += (spanTotal - freeSlots - smallBytes) / MB;
        result.used += spanTotal / MB;
        result.live += smallBytes / MB;
        return bytes;
    }
    double Footprint() const { return (spanTotal + pool + largeBytes) / MB; }
};

// No waste at all: what a collector that moves objects could reach at best.
struct Perfect
{
    const Trace& t;
    std::vector<uint64_t> live;
    double bytes = 0;
    Result result;
    explicit Perfect(const Trace& t) : t(t) {}
    void Allocate(uint64_t o) { bytes += t.size8[o] * 8.0; }
    double Collect(int epoch, uint64_t firstNew)
    {
        size_t kept = 0;
        bytes = 0;
        for (uint64_t o : live)
            if (t.death[o] > epoch || o < firstNew) live[kept++] = o, bytes += t.size8[o] * 8.0;
        live.resize(kept);
        return bytes;
    }
    double Footprint() const { return bytes / MB; }
};

template <typename Heap> Result Run(Heap heap, const Policy& policy)
{
    const Trace& t = heap.t;
    double live = 0, full = 0, since = 0;
    uint64_t o = 0, collected = 0;
    for (int e = 0; e < t.epochs; e++)
    {
        for (; o < t.epochEnd[e]; o++)
        {
            heap.Allocate(o);
            heap.live.push_back(o);
        }
        heap.result.footprint = std::max(heap.result.footprint, heap.Footprint());
        since += t.epochBytes[e];
        int due = e == t.epochs - 1 ? 0 : policy.Due(e, since, live + since - full, full);
        if (!due) continue;
        double before = live;
        live = heap.Collect(e, due == 2 ? 0 : collected);
        if (due == 2) full = live, before = 0;
        collected = o;
        since = 0;
        heap.result.collections++;
        heap.result.marked += (live - before) / MB;
    }
    return heap.result;
}

int main(int argc, char** argv)
{
    if (argc < 2) return 1;
    Log log(argv[1], nullptr);
    Trace t;
    size_t n = log.header.objects;
    t.size8.reserve(n);
    t.death.reserve(n);
    t.thread.reserve(n);
    for (auto& k : t.key) k.reserve(n);
    std::vector<double> bytes(log.header.types), early(log.header.types);
    log.ForEach([&](const Chunk& c, const Obj& o) {
        bytes[o.type] += o.size8;
        if (o.death <= c.birth + 2) early[o.type] += o.size8;
    });
    t.epochs = log.last + 1;
    t.epochEnd.resize(t.epochs);
    t.epochBytes.resize(t.epochs);

    log.ForEach([&](const Chunk& c, const Obj& o) {
        t.size8.push_back(o.size8);
        t.death.push_back(o.death);
        t.thread.push_back(c.thread);
        t.key[0].push_back(0);
        t.key[1].push_back(log.HasPointers(o.type));
        t.key[2].push_back(c.phase);
        t.key[3].push_back(early[o.type] * 2 > bytes[o.type]);
        t.key[4].push_back(o.size8 > 16);
        t.epochEnd[c.birth] = t.size8.size();
        t.epochBytes[c.birth] += o.size8 * 8.0;
    });
    for (int e = 1; e < t.epochs; e++) t.epochEnd[e] = std::max(t.epochEnd[e], t.epochEnd[e - 1]);
    double total = 0;
    for (double b : t.epochBytes) total += b;
    int peak = log.Peak();
    printf("%zu objects, %.1f MB, %d traces, the largest heap at trace %d\n", n, total / MB, t.epochs - 1, peak);

    std::vector<uint32_t> goSizes(GoClasses, GoClasses + GoClassCount), goSpans, fineSizes, fineSpans;
    for (int pages : GoPages) goSpans.push_back(pages * 8192);
    for (uint32_t s = 24; s <= 256; s += 8) fineSizes.push_back(s);
    for (uint32_t s = 256, d = 32; s < 8192; d *= 2)
        for (int i = 0; i < 8; i++) fineSizes.push_back(s += d);
    for (uint32_t s : fineSizes) fineSpans.push_back(s <= 1024 ? 8192 : s <= 2048 ? 16384 : 32768);

    struct Job { std::string name; std::function<Result()> run; Result result; };
    std::vector<Job> jobs;
    auto section = [&](const char* head, auto print) {
        std::vector<std::thread> workers;
        std::atomic<size_t> next{0};
        for (int w = 0; w < 2; w++)
            workers.emplace_back([&] { for (size_t i; (i = next++) < jobs.size();) jobs[i].result = jobs[i].run(); });
        for (auto& w : workers) w.join();
        printf("\n%s", head);
        for (Job& job : jobs) print(job);
        jobs.clear();
        fflush(stdout);
    };
    auto region = [&](uint32_t block, uint32_t line, uint32_t minHole, uint32_t largest, int key, Policy policy) {
        return [&t, block, line, minHole, largest, key, policy] { return Run(MarkRegion(t, block, line, minHole, largest, key), policy); };
    };
    auto classes = [&](std::vector<uint32_t> sizes, std::vector<uint32_t> spans, int key, Policy policy) {
        return [&t, sizes, spans, key, policy] { return Run(SizeClasses(t, sizes, spans, key), policy); };
    };

    if (argc > 2 && !strcmp(argv[2], "develop"))
    {
        for (Policy p : {Policy{0, 64}, Policy{0.25, 32}, Policy{100, 32, -1, 0, 32}})
            for (uint32_t hole : {64, 128, 256}) jobs.push_back({(p.young ? "new objects every 32 MB" : p.factor ? "after 0.25 x live" : "every 64 MB") + std::string(", gaps from ") + std::to_string(hole) + " B",
                                                                 region(32768, 16, hole, 8192, 0, p)});
        section("## How the gaps develop\n", [](Job& j) {
            printf("\n### %s\n\n| Collection | live MB | free MB | in empty blocks | in gaps | lost MB | lost, of free | lost, of live | gaps | mean gap | blocks and large MB |\n|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|\n", j.name.c_str());
            int i = 0;
            for (auto& s : j.result.steps)
                printf("| %d | %.0f | %.1f | %.1f | %.1f | %.1f | %.0f %% | %.1f %% | %.0f | %.0f B | %.0f |\n", ++i, s.live, s.garbage, s.emptyBlocks, s.usable, s.lost, 100 * s.lost / s.garbage,
                       100 * s.lost / s.live, s.gaps, s.gaps ? s.usable * MB / s.gaps : 0, s.footprint);
            printf("\npeak %.0f MB, %.0f refills\n", j.result.footprint, j.result.refills);
        });
        return 0;
    }

    // ---- Where the garbage is at the first collection, if nothing was reused before
    std::vector<int> points;
    for (int k = 1; k <= 4; k++) points.push_back(peak * k / 4);
    points.push_back((peak + log.last - 1) / 2);
    points.push_back(log.last - 1);
    points.erase(std::unique(points.begin(), points.end()), points.end());
    for (int e : points)
    {
        std::vector<std::pair<uint32_t, uint32_t>> shapes;
        for (uint32_t block : {32768, 65536, 262144})
            for (uint32_t line : {16, 64, 128, 256, 512}) shapes.push_back({block, line});
        for (auto [block, line] : shapes)
            jobs.push_back({std::to_string(block / 1024) + " KB / " + std::to_string(line) + " B", region(block, line, line, 8192, 0, {0, 0, e})});
        for (int key = 1; key < 5; key++) jobs.push_back({"32 KB / 128 B, " + std::string(KeyNames[key]), region(32768, 128, 128, 8192, key, {0, 0, e})});
        jobs.push_back({"Go's size classes", classes(goSizes, goSpans, 1, {0, 0, e})});
        jobs.push_back({"classes of 8 B up to 256 B", classes(fineSizes, fineSpans, 0, {0, 0, e})});
        char head[1024];
        snprintf(head, sizeof head, "### One collection, after %.0f MB\n\n| Heap | live MB | dead MB | dead in free blocks | in free lines or slots | lost | holes | mean hole KB | blocks in use / live |\n|---|---:|---:|---:|---:|---:|---:|---:|---:|\n",
                 log.traces[e].clock / MB);
        section(head, [](Job& j) {
            Result& r = j.result;
            double dead = r.freeBlocks + r.freeLines + r.lost;
            printf("| %s | %.1f | %.1f | %.1f %% | %.1f %% | %.1f MB (%.1f %%) | %.0f | %.2f | %.2f |\n", j.name.c_str(), r.live, dead, 100 * r.freeBlocks / dead, 100 * r.freeLines / dead, r.lost,
                   100 * r.lost / dead, r.holes, r.holes ? r.freeLines * 1024 / r.holes : 0, r.used / r.live);
        });
    }

    // ---- Whole runs
    auto print = [](Job& j) {
        Result& r = j.result;
        int c = std::max(r.collections, 1);
        printf("| %s | %.0f | %d | %.0f | %.1f | %.1f | %.2f | %.0f |\n", j.name.c_str(), r.footprint, r.collections, r.marked, r.lost / c, r.freeLines / c, r.live ? r.used / r.live : 0, r.refills);
    };
    const char* columns = "| Heap | peak MB | collections | MB marked | lost, mean MB | in free lines, mean MB | blocks in use / live | refills |\n|---|---:|---:|---:|---:|---:|---:|---:|\n";
    for (Policy p : {Policy{0.25, 32}, Policy{0.5, 32}, Policy{1, 32}, Policy{1, 128}, Policy{2, 32}})
    {
        jobs.push_back({"perfect", [&t, p] { return Run(Perfect(t), p); }});
        jobs.push_back({"32 KB, any hole from 64 B", region(32768, 16, 64, 8192, 0, p)});
        jobs.push_back({"32 KB, any hole from 128 B", region(32768, 16, 128, 8192, 0, p)});
        jobs.push_back({"32 KB / 128 B", region(32768, 128, 128, 8192, 0, p)});
        jobs.push_back({"32 KB / 256 B", region(32768, 256, 256, 8192, 0, p)});
        jobs.push_back({"Go's size classes", classes(goSizes, goSpans, 1, p)});
        jobs.push_back({"classes of 8 B up to 256 B", classes(fineSizes, fineSpans, 0, p)});
        char head[1024];
        snprintf(head, sizeof head, "### Collections after %.2f x live, at least %.0f MB\n\n%s", p.factor, p.minimum, columns);
        section(head, print);
    }
    for (double minimum : {32, 48, 64, 96, 128, 192}) jobs.push_back({"every " + std::to_string((int)minimum) + " MB", classes(fineSizes, fineSpans, 0, {0, minimum})});
    for (double factor : {0.15, 0.25, 0.35, 0.5, 0.75, 1.0})
        for (double minimum : {16, 32, 64})
            jobs.push_back({"after " + std::to_string(factor).substr(0, 4) + " x live, at least " + std::to_string((int)minimum) + " MB", classes(fineSizes, fineSpans, 0, {factor, minimum})});
    for (double root : {2, 3, 4, 6, 8}) jobs.push_back({"after " + std::to_string((int)root) + " x the square root of live", classes(fineSizes, fineSpans, 0, {0, 16, -1, root})});
    section((std::string("### When to collect, with classes of 8 B\n\n") + columns).c_str(), print);
    for (double young : {8, 16, 32, 64})
        for (double factor : {0.5, 1.0, 100.0})
        {
            Policy p{factor, 32, -1, 0, young};
            char name[200];
            snprintf(name, sizeof name, "new objects every %.0f MB, all after %.1f x live", young, factor);
            jobs.push_back({std::string(name) + ", perfect", [&t, p] { return Run(Perfect(t), p); }});
            jobs.push_back({std::string(name) + ", 32 KB / 128 B", region(32768, 128, 128, 8192, 0, p)});
            jobs.push_back({std::string(name) + ", 32 KB, any hole from 64 B", region(32768, 16, 64, 8192, 0, p)});
            jobs.push_back({std::string(name) + ", classes of 8 B", classes(fineSizes, fineSpans, 0, p)});
        }
    section((std::string("### Collections of new objects only\n\n") + columns).c_str(), print);
    Policy p{0.5, 32};
    for (uint32_t block : {32768, 65536, 262144, 1048576})
        for (uint32_t line : {64, 128, 256, 512})
            jobs.push_back({std::to_string(block / 1024) + " KB / " + std::to_string(line) + " B", region(block, line, line, 8192, 0, p)});
    for (uint32_t hole : {32, 64, 128, 256, 512}) jobs.push_back({"32 KB, any hole from " + std::to_string(hole) + " B", region(32768, 16, hole, 8192, 0, p)});
    for (uint32_t span : {8192, 16384, 32768, 65536})
        for (int key : {0, 1})
            jobs.push_back({"classes of 8 B, spans of " + std::to_string(span / 1024) + " KB, " + KeyNames[key], classes(fineSizes, std::vector<uint32_t>(fineSizes.size(), span), key, p)});
    jobs.push_back({"Go's size classes, one space", classes(goSizes, goSpans, 0, p)});
    for (uint32_t hole : {256, 512, 1024, 2048, 4096}) jobs.push_back({"32 KB / 128 B, holes from " + std::to_string(hole) + " B", region(32768, 128, hole, 8192, 0, p)});
    for (uint32_t largest : {1024, 2048, 4096, 16384, 32768}) jobs.push_back({"32 KB / 128 B, own pages over " + std::to_string(largest) + " B", region(32768, 128, 128, largest, 0, p)});
    for (int key = 1; key < 5; key++) jobs.push_back({"32 KB / 128 B, " + std::string(KeyNames[key]), region(32768, 128, 128, 8192, key, p)});
    char head[1024];
    snprintf(head, sizeof head, "### Variants, collections after %.2f x live, at least %.0f MB\n\n%s", p.factor, p.minimum, columns);
    section(head, print);
}
