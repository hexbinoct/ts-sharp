// Tests what the garbage collector (src/TsSharp.Gc) wants from the operating system and from the compiler, by itself: os.h, on Linux and on Windows. run.py
// builds and runs it. Whatever fails here would show up in the collector as a crash far away.
#include "../../src/TsSharp.Gc/os.h"

static int s_failures;
#define CHECK(condition) do { if (!(condition)) { s_failures++; printf("FAIL line %d: %s\n", __LINE__, #condition); } } while (0)

[[noreturn]] void fail(const char* message) {
    printf("FAIL %s\n", message);
    exit(1);
}

static constexpr size_t Page = 4096, MB = (size_t)1 << 20;

static bool isZero(const uint8_t* p, size_t size) {
    for (size_t i = 0; i < size; i++) if (p[i]) return false;
    return true;
}

static void testMemory() {
    // As large as the heap. Costs nothing.
    size_t size = (size_t)1 << 39, before = residentMemory();
    uint8_t* heap = reserve(size, 2 * MB);
    CHECK(heap);
    if (!heap) return;
    CHECK(((uintptr_t)heap & (2 * MB - 1)) == 0);
    size_t cost = residentMemory() - before;
    CHECK((intptr_t)cost < (intptr_t)(200 * MB)); // Next to nothing on Linux and Windows. Wine has a byte for each page.
    before = residentMemory();

    CHECK(commit(heap, 64 * MB));
    CHECK(isZero(heap, 64 * MB));
    memset(heap, 0xAB, 64 * MB);
    CHECK(commit(heap + 10, Page)); // Again for the same memory, and not at the start of a page: changes nothing.
    CHECK(heap[0] == 0xAB && heap[Page] == 0xAB && heap[64 * MB - 1] == 0xAB);
    size_t full = residentMemory();
    CHECK(full >= before + 60 * MB);

    release(heap + 16 * MB, 16 * MB); // from the middle; can be used at once
    CHECK(residentMemory() + 12 * MB < full);
    CHECK(heap[16 * MB - 1] == 0xAB && heap[32 * MB] == 0xAB);
    CHECK(isZero(heap + 16 * MB, 16 * MB));
    heap[16 * MB] = 1;
    release(heap, 0); // nothing
    CHECK(heap[0] == 0xAB);

    giveBack(heap, 64 * MB);
    CHECK(residentMemory() < before + 24 * MB);
    CHECK(commit(heap + 32 * MB, 32 << 10));
    CHECK(isZero(heap + 32 * MB, 32 << 10));
    giveBack(heap, 64 * MB); // Most of it is not there any more.
    // The end of it, as well as the start.
    CHECK(commit(heap + size - Page, Page));
    heap[size - 1] = 7;
    CHECK(heap[size - 1] == 7);
    unreserve(heap, size);

    // A reservation that is given up can be had again, any number of times.
    for (int i = 0; i < 300; i++) {
        uint8_t* p = reserve(size, Page);
        CHECK(p);
        if (!p) break;
        unreserve(p, size);
    }
    CHECK(physicalMemory() > 256 * MB && physicalMemory() < ((size_t)1 << 46));
}

static Lock s_lock;
static size_t s_count;
static std::atomic<uint32_t> s_ready, s_go, s_turn;

static void testThreads() {
    constexpr uint32_t Threads = 8;
    for (uint32_t i = 0; i < Threads; i++) {
        CHECK(startThread([](void* argument) {
            while (!s_go.load()) futexWait(s_go, 0);
            for (int n = 0; n < 100000; n++) {
                Locked locked(s_lock);
                s_count += (size_t)argument;
            }
            if (s_ready.fetch_add(1) + 1 == Threads) futexWake(s_ready, 1);
        }, (void*)(uintptr_t)(i + 1)));
    }
    s_go.store(1);
    futexWake(s_go, INT32_MAX); // all of them
    for (uint32_t ready; (ready = s_ready.load()) != Threads;) futexWait(s_ready, ready);
    CHECK(s_count == 100000 * (Threads * (Threads + 1) / 2));
    futexWait(s_go, 0); // The value is another one: does not wait.

    // Back and forth. A wake-up that gets lost would hang.
    CHECK(startThread([](void*) {
        for (uint32_t i = 0; i < 20000; i += 2) {
            for (uint32_t turn; (turn = s_turn.load()) != i + 1;) futexWait(s_turn, turn);
            s_turn.store(i + 2);
            futexWake(s_turn, 1);
        }
    }, nullptr));
    for (uint32_t i = 0; i < 20000; i += 2) {
        for (uint32_t turn; (turn = s_turn.load()) != i;) futexWait(s_turn, turn);
        s_turn.store(i + 1);
        futexWake(s_turn, 1);
    }
    while (s_turn.load() != 20000) yield();
}

static void testClocks() {
    uint64_t last = nanoseconds(), start = last, processor = processorNanoseconds();
    volatile uint64_t work = 0;
    while (nanoseconds() - start < 200000000) {
        uint64_t now = nanoseconds();
        CHECK(now >= last);
        last = now;
        for (int i = 0; i < 1000; i++) work = work + i;
    }
    uint64_t used = processorNanoseconds() - processor;
    CHECK(used > 20000000 && used < 2000000000);
    ProcessCosts costs = processCosts();
    CHECK(costs.userSeconds > 0.01 && costs.userSeconds < 1000);
    CHECK(costs.peakMemory >= 60 && costs.peakMemory < 100000);
}

static void testCompiler() {
    uint64_t x = 0x9E3779B97F4A7C15;
    for (int i = 0; i < 100000; i++) {
        x = x * 6364136223846793005 + 1442695040888963407;
        uint64_t value = x >> (i & 63);
        if (!value) continue;
        int low = 0, high = 0, bits = 0;
        while (!(value >> low & 1)) low++;
        while (!(value >> (63 - high) & 1)) high++;
        for (int b = 0; b < 64; b++) bits += value >> b & 1;
        CHECK(__builtin_ctzll(value) == low && __builtin_clzll(value) == high && __builtin_popcountll(value) == bits);
        if (s_failures) break;
    }
    size_t number = 5;
    CHECK(__atomic_fetch_add(&number, (size_t)3, __ATOMIC_RELAXED) == 5 && number == 8);
    __atomic_store_n(&number, (size_t)11, __ATOMIC_RELEASE);
    CHECK(__atomic_load_n(&number, __ATOMIC_ACQUIRE) == 11);
    int a, b;
    int *place = &a, *expected = &b;
    CHECK(!__atomic_compare_exchange_n(&place, &expected, &b, false, __ATOMIC_ACQ_REL, __ATOMIC_ACQUIRE) && expected == &a && place == &a);
    CHECK(__atomic_compare_exchange_n(&place, &expected, nullptr, false, __ATOMIC_ACQ_REL, __ATOMIC_ACQUIRE) && !place);
    CHECK(__builtin_ia32_rdtsc() != 0);
    CHECK(setting("TSGC_NO_SUCH_SETTING", 2.5) == 2.5);
}

int main() {
    testCompiler();
    testMemory();
    testThreads();
    testClocks();
    printf(s_failures ? "%d failed\n" : "ok\n", s_failures);
    return s_failures ? 1 : 0;
}
