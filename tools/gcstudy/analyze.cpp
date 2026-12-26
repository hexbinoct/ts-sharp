// Sizes, types and lifetimes, from the log of the recorder: analyze LOG [SYMBOLS] prints tables in Markdown.
#include "log.h"

struct Sum
{
    uint64_t count = 0, bytes = 0;
    void Add(uint64_t size) { count++; bytes += size; }
};

int main(int argc, char** argv)
{
    if (argc < 2) return 1;
    Log log(argv[1], argc > 2 ? argv[2] : nullptr);
    int peak = log.Peak(), last = log.last;
    auto isLiveAtPeak = [&](const Chunk& c, const Obj& o) { return c.birth <= peak && o.death > peak; };
    size_t types = log.header.types;

    // ---- Overview
    const TraceInfo &end = log.traces[last], &top = log.traces[peak];
    uint64_t totalObjects = 0;
    for (int i = 0; i <= last; i++) totalObjects += log.traces[i].newObjects;
    printf("traces %d, every %.0f MB; allocated %.1f MB in %.2f M objects; peak live %.1f MB in %.2f M objects after %.0f MB; at the last trace %.1f MB; "
           "time without traces %.2f s; frozen %.2f MB in %llu objects; recorded 1/%llu\n",
           last, log.header.interval / MB, end.clock / MB, totalObjects / 1e6, top.liveBytes / MB, top.liveObjects / 1e6, top.clock / MB,
           log.traces[last - 1].liveBytes / MB, end.nanos / 1e9, log.header.frozenBytes / MB, (unsigned long long)log.header.frozenObjects,
           (unsigned long long)log.header.sampling);

    printf("\n## Heap over time\n\n| Allocated MB | Live MB | Live objects | of the last interval still live | old MB dead since the last trace | edges M | old to young edges | from objects | on 4 KB pages | stack roots (interior) |\n|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|\n");
    int step = std::max(1, last / 24);
    for (int i = 0; i < last; i++)
    {
        if (i % step && i != peak && i != last - 1) continue;
        const TraceInfo& t = log.traces[i];
        printf("| %.0f%s%s | %.1f | %.2f M | %.0f %% | %.1f | %.1f | %llu | %llu | %llu | %u (%u) |\n", t.clock / MB, i == peak ? " (peak)" : "", t.induced ? " (asked)" : "",
               t.liveBytes / MB, t.liveObjects / 1e6, 100.0 * t.newLiveBytes / std::max<uint64_t>(t.newBytes, 1), i ? (log.traces[i - 1].liveBytes - t.oldBytes) / MB : 0, t.edges / 1e6,
               (unsigned long long)t.oldToYoungEdges, (unsigned long long)t.oldToYoungObjects, (unsigned long long)t.oldToYoungPages, t.stackRoots, t.interiorRoots);
    }

    // ---- Sizes
    const int limits[] = {24, 32, 48, 64, 96, 128, 256, 512, 1024, 2048, 4096, 8192, 32768, 85000, 262144, 1048576, 0x7fffffff};
    constexpr int Limits = sizeof limits / sizeof *limits;
    std::vector<Sum> allocated(Limits), live(Limits), typeAllocated(types), typeLive(types), typeAtOnce(types), typeToEnd(types), typeHash(types), typeSync(types);
    Sum all, liveAll;
    uint64_t goAll = 0, goLive = 0, pad = 0, noPointers = 0, padSixteen = 0;
    std::vector<Sum> phaseAllocated(PhaseCount), phaseLive(PhaseCount), phaseEnd(PhaseCount);
    std::vector<Sum> threadAllocated(256), threadLive(256);
    std::vector<uint64_t> typeSizes(types);
    log.ForEach([&](const Chunk& c, const Obj& o) {
        uint64_t size = o.size8 * 8ull;
        int bucket = (int)(std::lower_bound(limits, limits + Limits, (int)size) - limits);
        allocated[bucket].Add(size);
        all.Add(size);
        typeAllocated[o.type].Add(size);
        goAll += GoSize(size);
        phaseAllocated[c.phase].Add(size);
        threadAllocated[c.thread].Add(size);
        if (o.death == c.birth) typeAtOnce[o.type].Add(size);
        if (o.death == Alive) typeToEnd[o.type].Add(size), phaseEnd[c.phase].Add(size);
        if (o.hash) typeHash[o.type].Add(size);
        if (o.sync) typeSync[o.type].Add(size);
        if (!isLiveAtPeak(c, o)) return;
        live[bucket].Add(size);
        liveAll.Add(size);
        typeLive[o.type].Add(size);
        goLive += GoSize(size);
        pad += o.pad;
        padSixteen += size & 8;
        if (!log.HasPointers(o.type)) noPointers += size;
        phaseLive[c.phase].Add(size);
        threadLive[c.thread].Add(size);
    });
    auto percent = [](double part, double whole) { return whole ? 100 * part / whole : 0; };
    printf("\n## Sizes\n\n| Size up to | allocated: objects | bytes | live at the peak: objects | bytes |\n|---:|---:|---:|---:|---:|\n");
    for (int i = 0; i < Limits; i++)
        if (allocated[i].count)
            printf("| %d | %.2f %% | %.2f %% | %.2f %% | %.2f %% |\n", limits[i], percent(allocated[i].count, all.count), percent(allocated[i].bytes, all.bytes),
                   percent(live[i].count, liveAll.count), percent(live[i].bytes, liveAll.bytes));
    printf("\nMean size %.1f (live %.1f). Go's size classes add %.2f %% to what is allocated, %.2f %% to what is live; 16-byte alignment adds %.2f %% to the live. "
           "In the live heap: headers %.2f %%, type pointers the same, unused ends of strings and arrays %.2f %%; without references %.1f %% of the bytes.\n",
           (double)all.bytes / all.count, (double)liveAll.bytes / liveAll.count, percent(goAll - all.bytes, all.bytes), percent(goLive - liveAll.bytes, liveAll.bytes),
           percent(padSixteen, liveAll.bytes), percent(liveAll.count * 8.0, liveAll.bytes), percent(pad, liveAll.bytes), percent(noPointers, liveAll.bytes));

    // ---- Types
    std::vector<int> order(types);
    for (size_t i = 0; i < types; i++) order[i] = (int)i;
    auto row = [&](int t) {
        printf("| `%s` | %.2f | %.1f | %.1f | %.1f %% | %.1f %% | %.0f %% | %.0f %% |\n", log.names[t].c_str(), typeAllocated[t].count / 1e6, typeAllocated[t].bytes / MB,
               (double)typeAllocated[t].bytes / std::max<uint64_t>(typeAllocated[t].count, 1), percent(typeAllocated[t].bytes, all.bytes), percent(typeLive[t].bytes, liveAll.bytes),
               percent(typeAtOnce[t].bytes, typeAllocated[t].bytes), percent(typeToEnd[t].bytes, typeAllocated[t].bytes));
    };
    const char* head = "| Type | M objects | MB | mean size | of allocated bytes | of the peak | dead at the first trace | alive at the end |\n|---|---:|---:|---:|---:|---:|---:|---:|\n";
    std::sort(order.begin(), order.end(), [&](int a, int b) { return typeAllocated[a].bytes > typeAllocated[b].bytes; });
    printf("\n## Types, by bytes allocated\n\n%s", head);
    for (size_t i = 0; i < std::min<size_t>(types, 40); i++) row(order[i]);
    std::sort(order.begin(), order.end(), [&](int a, int b) { return typeLive[a].bytes > typeLive[b].bytes; });
    printf("\n## Types, by bytes live at the peak\n\n%s", head);
    for (size_t i = 0; i < std::min<size_t>(types, 30); i++) row(order[i]);

    // How well the type predicts the fate of an object.
    printf("\n## Does the type decide?\n\n| Share of a type's bytes that is dead at the first trace | types | of allocated bytes | of the bytes dead at the first trace | of the peak |\n|---|---:|---:|---:|---:|\n");
    uint64_t atOnce = 0;
    for (auto& s : typeAtOnce) atOnce += s.bytes;
    const double steps[] = {0, 1, 5, 20, 50, 80, 95, 99, 100.0001};
    for (int i = 0; i + 1 < 9; i++)
    {
        uint64_t n = 0, a = 0, d = 0, l = 0;
        for (size_t t = 0; t < types; t++)
        {
            double share = percent(typeAtOnce[t].bytes, typeAllocated[t].bytes);
            if (!typeAllocated[t].count || share < steps[i] || share >= steps[i + 1]) continue;
            n++;
            a += typeAllocated[t].bytes;
            d += typeAtOnce[t].bytes;
            l += typeLive[t].bytes;
        }
        printf("| %.0f to %.0f %% | %llu | %.1f %% | %.1f %% | %.1f %% |\n", steps[i], steps[i + 1], (unsigned long long)n, percent(a, all.bytes), percent(d, atOnce), percent(l, liveAll.bytes));
    }

    // ---- Lifetimes
    printf("\n## Lifetimes\n\nShare of the bytes that are still in use after so many further MB were allocated (only objects that were born early enough to tell):\n\n| Age MB (at least) |");
    std::vector<int> ages;
    for (int a = 0; a < last; a = a < 4 ? a + 1 : a * 3 / 2) ages.push_back(a);
    for (int a : ages) printf(" %.0f |", a * log.header.interval / MB);
    printf("\n|---|");
    for (size_t i = 0; i < ages.size(); i++) printf("---:|");
    printf("\n");
    // [group][age]: at risk, survived
    struct Curve { std::string name; std::vector<double> risk, survived; };
    std::vector<Curve> curves;
    curves.push_back({"all", {}, {}});
    for (int p = 0; p < PhaseCount; p++) curves.push_back({PhaseNames[p], {}, {}});
    int threads = 0;
    for (int t = 0; t < 255; t++)
        if (threadAllocated[t].bytes > all.bytes / 200) curves.push_back({"thread " + std::to_string(t), {}, {}}), threads++;
    std::vector<int> threadCurve(256, -1);
    for (int t = 0, k = 1 + PhaseCount; t < 255; t++)
        if (threadAllocated[t].bytes > all.bytes / 200) threadCurve[t] = k++;
    curves.push_back({"up to 32 bytes", {}, {}});
    curves.push_back({"33 to 128 bytes", {}, {}});
    curves.push_back({"129 bytes to 8 KB", {}, {}});
    curves.push_back({"over 8 KB", {}, {}});
    for (Curve& c : curves) c.risk.resize(ages.size()), c.survived.resize(ages.size());
    int sizes = (int)curves.size() - 4;
    log.ForEach([&](const Chunk& c, const Obj& o) {
        double size = o.size8 * 8.0;
        int group[] = {0, 1 + c.phase, threadCurve[c.thread], sizes + (size <= 32 ? 0 : size <= 128 ? 1 : size <= 8192 ? 2 : 3)};
        for (size_t a = 0; a < ages.size() && c.birth + ages[a] < last; a++)
            for (int g : group)
                if (g >= 0)
                {
                    curves[g].risk[a] += size;
                    if (o.death > c.birth + ages[a]) curves[g].survived[a] += size;
                }
    });
    for (Curve& c : curves)
    {
        if (c.risk[0] < all.bytes / 1000.0) continue;
        printf("| %s (%.0f MB) |", c.name.c_str(), c.risk[0] / MB);
        for (size_t a = 0; a < ages.size(); a++)
            if (c.risk[a] > 0) printf(" %.1f %% |", 100 * c.survived[a] / c.risk[a]);
            else printf(" - |");
        printf("\n");
    }
    printf("\nShare of the bytes in use at a trace that is dead at the next one, by age then:\n\n| Age MB |");
    {
        std::vector<double> risk(last + 1), died(last + 1);
        log.ForEach([&](const Chunk& c, const Obj& o) {
            for (int a = 0; c.birth + a + 1 < last && o.death > c.birth + a; a++)
            {
                risk[a] += o.size8;
                if (o.death == c.birth + a + 1) died[a] += o.size8;
            }
        });
        for (int a = 0; a < last; a = a * 2 + 1) printf(" %.0f to %.0f |", a * log.header.interval / MB, (a * 2 + 1) * log.header.interval / MB);
        printf("\n|---|");
        for (int a = 0; a < last; a = a * 2 + 1) printf("---:|");
        printf("\n| dead per interval |");
        for (int a = 0; a < last; a = a * 2 + 1)
        {
            double r = 0, d = 0;
            for (int i = a; i < std::min(a * 2 + 1, last); i++) r += risk[i], d += died[i];
            printf(" %.2f %% |", percent(d, r));
        }
        printf("\n");
    }
    printf("\n| Phase | MB allocated | M objects | MB at the peak | MB alive at the end |\n|---|---:|---:|---:|---:|\n");
    for (int p = 0; p < PhaseCount; p++)
        printf("| %s | %.1f | %.2f | %.1f | %.1f |\n", PhaseNames[p], phaseAllocated[p].bytes / MB, phaseAllocated[p].count / 1e6, phaseLive[p].bytes / MB, phaseEnd[p].bytes / MB);

    // ---- Headers
    uint64_t hashes = 0, hashBytes = 0, syncs = 0;
    for (auto& s : typeHash) hashes += s.count, hashBytes += s.bytes;
    for (auto& s : typeSync) syncs += s.count;
    printf("\n## Headers\n\nObjects with a hash code: %llu (%.2f %%), in the table of locks: %llu.\n\n| Type | with a hash code | of the type | in the table of locks |\n|---|---:|---:|---:|\n",
           (unsigned long long)hashes, percent(hashes, all.count), (unsigned long long)syncs);
    std::sort(order.begin(), order.end(), [&](int a, int b) { return typeHash[a].count + typeSync[a].count > typeHash[b].count + typeSync[b].count; });
    for (size_t i = 0; i < std::min<size_t>(types, 25); i++)
        if (int t = order[i]; typeHash[t].count + typeSync[t].count)
            printf("| `%s` | %llu | %.1f %% | %llu |\n", log.names[t].c_str(), (unsigned long long)typeHash[t].count, percent(typeHash[t].count, typeAllocated[t].count), (unsigned long long)typeSync[t].count);

    // ---- Handles
    printf("\n## Handles and finalizers\n\n| At | weak | weak long | strong | pinned | refcounted | dependent | other | objects with finalizer | of them dead |\n|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|\n");
    for (int i : {0, peak, last - 1, last})
    {
        const TraceInfo& t = log.traces[i];
        uint32_t other = 0;
        for (int h : {4, 7, 8, 9, 10, 11}) other += t.handles[h];
        printf("| %.0f MB | %u | %u | %u | %u | %u | %u | %u | %u | %u |\n", t.clock / MB, t.handles[0], t.handles[1], t.handles[2], t.handles[3], t.handles[5], t.handles[6], other, t.finalizable, t.finalizableDead);
    }
    if (end.stores)
    {
        printf("\n## Stores of references\n\n%.1f M single ones into the heap (%.1f M of them null), %.1f M elsewhere, %.1f M copied in %.2f M runs; from old to young objects %.2f M; in %.2f s\n",
               end.stores / 1e6, end.storesNull / 1e6, end.checkedStoresOutside / 1e6, end.bulkRefs / 1e6, end.bulkMoves / 1e6, end.storesOldToYoung / 1e6, end.nanos / 1e9);
        printf("\n| Allocated MB | stores M | dirty cards of 512 B | of 2 KB | live objects with references there | MB there | new and live MB |\n|---:|---:|---:|---:|---:|---:|---:|\n");
        for (int i = 0; i < last; i++)
        {
            const TraceInfo& t = log.traces[i];
            printf("| %.0f | %.1f | %llu | %llu | %llu | %.2f | %.1f |\n", t.clock / MB, (t.stores - (i ? log.traces[i - 1].stores : 0)) / 1e6, (unsigned long long)t.dirty512,
                   (unsigned long long)t.dirty2K, (unsigned long long)t.dirtyObjects, t.dirtyBytes / MB, t.newLiveBytes / MB);
        }
    }
    bool sticky = false;
    for (int i = 0; i < last; i++) sticky |= log.traces[i].stickyBytes != 0;
    if (!sticky) return 0;
    printf("\n## Collections of new objects only\n\n| Allocated MB | live MB | kept MB | dead but kept MB | of the live heap | marked MB | |\n|---:|---:|---:|---:|---:|---:|---|\n");
    double marked = 0;
    for (int i = 0; i < last; i++)
    {
        const TraceInfo& t = log.traces[i];
        marked += t.stickyMarked / MB;
        printf("| %.0f | %.1f | %.1f | %.1f | %.1f %% | %.1f | %s%s |\n", t.clock / MB, t.liveBytes / MB, t.stickyBytes / MB, ((double)t.stickyBytes - t.liveBytes) / MB,
               100.0 * t.stickyBytes / t.liveBytes - 100, t.stickyMarked / MB, t.stickyFull ? "all" : "", t.induced ? " asked" : "");
    }
    printf("\nMarked in all: %.0f MB\n", marked);
}
