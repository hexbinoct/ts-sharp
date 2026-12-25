#ifdef TSGC_CENSUS
#include "census.h"
#include "collect.h"
#include <link.h>

uint8_t censusKind;

static const char* s_out;
static size_t s_stopAt;
static uint32_t s_point; // the current one, from 1
static bool s_isDone;
static uintptr_t s_base;
static List<CensusPoint> s_points;

static uint8_t* s_death; // for each 8 bytes of the heap: the point at which the object there was found dead
static uint8_t* s_largeDeath;
static uint8_t *s_birth, *s_phase; // of each block, then of each page of the large space
static uint64_t* s_bits; // a copy of the bitmap
static uint64_t* s_starts; // one bit for each object
static uint32_t* s_ranks; // the number of the first object in each word of it

struct PhaseRange { uintptr_t from, to; int phase; };
static List<PhaseRange> s_phases;

static size_t blockIndex(const void* p) {
    return heap.isLarge(p) ? (SmallSpaceSize >> BlockShift) + ((size_t)((const uint8_t*)p - heap.largeStart()) >> PageShift) : heap.blockOf(p);
}

bool censusIsOn() { return s_out; }

void censusStart() {
    s_out = getenv("TSGC_CENSUS_OUT");
    if (!s_out) return;
    s_stopAt = (size_t)setting("TSGC_CENSUS_AT", 0);
    settings.firstBudget = settings.minBudget = (size_t)(setting("TSGC_CENSUS_MB", 16) * (1 << 20));
    settings.growth = 0;
    settings.sticky = false;
    settings.epsilon = false;
    dl_iterate_phdr([](dl_phdr_info* info, size_t, void*) { s_base = info->dlpi_addr; return 1; }, nullptr); // The first one is the program.
    size_t blocks = (SmallSpaceSize >> BlockShift) + (LargeSpaceSize >> PageShift);
    s_death = reserve(SmallSpaceSize / 8, PageSize);
    s_largeDeath = reserve(LargeSpaceSize / LargestSmallObject, PageSize);
    s_birth = reserve(blocks, PageSize);
    s_phase = reserve(blocks, PageSize);
    s_bits = (uint64_t*)reserve(SmallSpaceSize / 64, PageSize);
    s_starts = (uint64_t*)reserve(SmallSpaceSize / 64, PageSize);
    s_ranks = (uint32_t*)reserve(SmallSpaceSize / 128, PageSize);
    if (!s_death || !s_largeDeath || !s_birth || !s_phase || !s_bits || !s_starts || !s_ranks) fail("census: no address space");
    s_points.add({});
    if (const char* path = getenv("TSGC_CENSUS_PHASES")) {
        FILE* file = fopen(path, "re");
        if (!file) fail("census: no phases");
        unsigned long long from, to;
        int phase;
        while (fscanf(file, "%llx %llx %d", &from, &to, &phase) == 3) s_phases.add({(uintptr_t)from + s_base, (uintptr_t)to + s_base, phase});
        fclose(file);
    }
    // The runtime cannot always walk the stack of the main thread at that time: after GC.Collect, a reference to its last frame is left.
    if (!s_stopAt) atexit([] {
        censusKind = CensusExit;
        collector.collect(true);
    });
}

/// Which part of the compiler is running: the innermost function on the stack that belongs to one.
static NEVER_INLINE uint8_t findPhase() {
    if (!s_phases.count) return 0;
    static thread_local uintptr_t s_stackEnd;
    if (!s_stackEnd) {
        pthread_attr_t attributes;
        void* low;
        size_t size;
        pthread_getattr_np(pthread_self(), &attributes);
        pthread_attr_getstack(&attributes, &low, &size);
        pthread_attr_destroy(&attributes);
        s_stackEnd = (uintptr_t)low + size;
    }
    auto frame = (uintptr_t)__builtin_frame_address(0);
    for (int depth = 0; depth < 5000; depth++) {
        uintptr_t next = ((uintptr_t*)frame)[0], address = ((uintptr_t*)frame)[1];
        size_t low = 0, high = s_phases.count;
        while (low < high) {
            size_t middle = (low + high) / 2;
            if (s_phases[middle].from <= address) low = middle + 1;
            else high = middle;
        }
        if (low && address < s_phases[low - 1].to) return (uint8_t)s_phases[low - 1].phase;
        if (next <= frame || next + 16 > s_stackEnd || next & 7) break;
        frame = next;
    }
    return 0;
}

/// A thread gets a new run or a large object.
void censusRun(uint8_t* start) {
    if (!s_out) return;
    size_t i = blockIndex(start);
    s_birth[i] = (uint8_t)(s_point + 1);
    s_phase[i] = findPhase();
}

/// Calls visit(object, isMarked, death, block) for each object, dead or alive, by address.
template <typename Visit> static void forEachObject(size_t blocks, const uint64_t* starts, Visit visit) {
    for (size_t w = 0; w < blocks * WordsPerBlock; w++) {
        for (uint64_t bits = starts[w]; bits; bits &= bits - 1) {
            visit((Object*)(heap.start + (w << 9) + ((size_t)__builtin_ctzll(bits) << 3)));
        }
    }
    for (size_t i = 0; i < heap.largeCount; i++) {
        if (heap.large[i].start && heap.large[i].object()->type) visit(heap.large[i].object());
    }
}

static uint8_t& deathOf(Object* object) {
    return heap.isLarge(object) ? s_largeDeath[heap.largeAt(object) - heap.large] : s_death[(size_t)((uint8_t*)object - heap.start) >> 3];
}

void censusBefore(size_t blocks) {
    s_point++;
    if (s_point > 250) fail("census: too many points");
    memcpy(s_bits, (void*)heap.bitmap, blocks * WordsPerBlock * 8);
    // Between collections there is a bit for the first object of each run only. The others follow without gaps.
    memset(s_starts, 0, blocks * WordsPerBlock * 8);
    for (size_t block = 0; block < blocks; block++) {
        for (size_t w = block * WordsPerBlock; w < (block + 1) * WordsPerBlock; w++) {
            for (uint64_t bits = s_bits[w]; bits; bits &= bits - 1) {
                uint8_t* at = heap.start + (w << 9) + ((size_t)__builtin_ctzll(bits) << 3);
                uint8_t* end = heap.endOfRun(at);
                if (!end) fail("census: an object that survived a collection");
                while (((Object*)at)->type) {
                    size_t offset = (size_t)(at - heap.start);
                    s_starts[offset >> 9] |= (uint64_t)1 << ((offset >> 3) & 63);
                    at += ((Object*)at)->space();
                    if (at + sizeof(void*) > end) break;
                }
            }
        }
    }
}

static void write(FILE* file, const void* data, size_t size) {
    if (fwrite(data, 1, size, file) != size) fail("census: cannot write");
}

static void dump(size_t blocks, List<Object*>& roots, List<Object*>& finalizable) {
    size_t count = 0;
    for (size_t w = 0; w < blocks * WordsPerBlock; w++) {
        s_ranks[w] = (uint32_t)count;
        count += __builtin_popcountll(s_starts[w]);
    }
    static List<uint32_t> largeNumbers;
    for (size_t i = 0; i < heap.largeCount; i++) {
        largeNumbers.add((uint32_t)count);
        if (heap.large[i].start && heap.large[i].object()->type) count++;
    }
    auto numberOf = [&](Object* object) -> uint32_t {
        if (heap.isLarge(object)) return largeNumbers[heap.largeAt(object) - heap.large];
        size_t offset = (size_t)((uint8_t*)object - heap.start), word = offset >> 9;
        uint64_t bit = (uint64_t)1 << ((offset >> 3) & 63);
        if (!(s_starts[word] & bit)) fail("census: a reference to no object");
        return s_ranks[word] + (uint32_t)__builtin_popcountll(s_starts[word] & (bit - 1));
    };
    auto isRoot = (uint8_t*)calloc(count, 1);
    for (size_t i = 0; i < roots.count; i++) isRoot[numberOf(roots[i])] |= 1;
    for (size_t i = 0; i < finalizable.count; i++) isRoot[numberOf(finalizable[i])] |= 2;

    static struct { MethodTable* type; uint32_t index; } s_table[1 << 16];
    List<CensusType> types;
    auto indexOf = [&](MethodTable* type) -> uint32_t {
        size_t h = ((uintptr_t)type >> 3) * 0x9E3779B97F4A7C15u >> 48;
        while (s_table[h].type && s_table[h].type != type) h = (h + 1) & 0xFFFF;
        if (!s_table[h].type) {
            s_table[h] = {type, (uint32_t)types.count};
            types.add({(uintptr_t)type - s_base, type->flags, type->baseSize});
        }
        return s_table[h].index;
    };

    FILE* file = fopen(s_out, "wbe");
    if (!file) fail("census: cannot open the file");
    static char s_buffer[1 << 20];
    setvbuf(file, s_buffer, _IOFBF, sizeof s_buffer);
    CensusHeader header = {{'T', 'S', 'G', 'C', 'R', 'E', 'F', '1'}, 0, s_points.count, count, 0, s_base};
    write(file, &header, sizeof header);
    size_t references = 0;
    uint32_t number = 0;
    forEachObject(blocks, s_starts, [&](Object* object) {
        CensusObject o = {};
        size_t block = blockIndex(object);
        o.size8 = (uint32_t)(object->space() >> 3);
        o.type = (uint16_t)indexOf(object->type);
        o.birth = s_birth[block];
        o.phase = s_phase[block];
        o.death = deathOf(object);
        o.isRoot = isRoot[number] & 1;
        o.hasFinalizer = isRoot[number] >> 1;
        o.large = heap.isLarge(object);
        if (object->type->containsPointers()) {
            forEachReference(object, object->size(), [&](Object** field) { o.references += heap.contains(*field); });
        }
        references += o.references;
        number++;
        write(file, &o, sizeof o);
    });
    forEachObject(blocks, s_starts, [&](Object* object) {
        if (!object->type->containsPointers()) return;
        forEachReference(object, object->size(), [&](Object** field) {
            if (!heap.contains(*field)) return;
            CensusReference r = {numberOf(*field), (uint32_t)((uint8_t*)field - (uint8_t*)object)};
            write(file, &r, sizeof r);
        });
    });
    write(file, s_points.items, s_points.count * sizeof(CensusPoint));
    write(file, types.items, types.count * sizeof(CensusType));
    header.types = types.count;
    header.references = references;
    fseek(file, 0, SEEK_SET);
    write(file, &header, sizeof header);
    if (fclose(file)) fail("census: cannot write");
    free(isRoot);
    fprintf(stderr, "census: %zu objects, %zu references, %zu types, %u points\n", count, references, types.count, s_point);
}

void censusAfter(size_t blocks, List<Object*>& roots, List<Object*>& finalizable) {
    if (!s_isDone) {
        CensusPoint point = {heap.total.load(), markedObjects(), markedBytes(), censusKind, (uint32_t)roots.count};
        s_points.add(point);
        static const char* const Names[] = {"", " (a project was loaded)", " (a project has ended)", " (the process ends)"};
        fprintf(stderr, "census: point %u%s, allocated %zu MB, alive %zu MB\n", s_point, Names[censusKind], point.allocated >> 20, point.liveBytes >> 20);
        size_t alive = 0;
        forEachObject(blocks, s_starts, [&](Object* object) {
            uint8_t& death = deathOf(object);
            if (heap.isMarked(object)) {
                if (death) fail("census: an object came back to life");
                alive++;
            } else if (!death) {
                death = (uint8_t)s_point;
            }
        });
        if (alive != point.liveObjects) fail("census: another number of objects was marked than found");
        if (censusKind == CensusExit || s_point == s_stopAt) {
            dump(blocks, roots, finalizable);
            s_isDone = true;
        }
    }
    censusKind = CensusBudget;
    // As if nothing had happened.
    memcpy((void*)heap.bitmap, s_bits, blocks * WordsPerBlock * 8);
    memset((void*)heap.used, 0, blocks * UsedWordsPerBlock * 8);
    heap.computeBudget();
}
#endif
