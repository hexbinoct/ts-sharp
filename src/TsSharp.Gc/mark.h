// Finds what is alive, with several threads.
#pragma once
#include "heap.h"

/// Runs work on all marking threads, the caller being number 0, and waits for them. Only during a collection.
void inParallel(void (*work)(int thread, void* argument), void* argument);
int markingThreads();
#ifdef _WIN32
/// Only once. They take part from the first collection on that finds them ready; until then there is one.
void launchMarkingThreads();
#endif

/// Objects whose fields have not been looked at yet. Threads hand each other whole chunks.
struct Chunk {
    static constexpr uint32_t Capacity = 510;
    Chunk* next;
    uint32_t count;
    Object* items[Capacity];
};

/// Marks an object as alive, and remembers to look at its fields. Before markAll, or between two of them.
void markRoot(Object* object);
/// Everything that can be reached from the roots.
void markAll();

/// A collection in idle time can be given up while it marks, when a thread wants to go on (isWanted). markAll then returns early,
/// and forgetWork drops what was left to do.
extern bool mayGiveUp;
extern std::atomic<bool> isWanted;
void forgetWork();
/// Memory of the collector itself, after idling.
void freeChunks();

/// Forgets what was counted. The marks themselves must be cleared, too. A partial collection keeps both.
void startMarking(size_t blocks, bool isPartial = false);
/// For partial collections: what old objects refer to, in the parts of the heap where a reference was stored. Clears the cards.
void markFromCards(size_t blocks);
/// Forgets all cards.
void clearCards(size_t blocks);
/// With aging: these are the old objects of a block (bytes and number), on which a partial collection builds. After startMarking.
void countOld(size_t block, size_t bytes, size_t objects);
void countOldLarge(size_t bytes);
size_t cardsSeen(); // by the last partial collection
/// Bytes of marked objects in a block.
size_t liveBytesOf(size_t block);
/// Bytes of marked objects since startMarking.
size_t markedBytes();
size_t markedObjects();

/// Calls visit(Object** field) for each reference in an object.
template <typename Visit> ALWAYS_INLINE void forEachReference(Object* object, size_t size, Visit visit) {
    MethodTable* type = object->type;
    // The map of the references is in front of the MethodTable, and is read backwards: a count, then that many
    // (length, offset) pairs. The length is stored minus the size of the object, so that it also fits arrays.
    auto map = (const intptr_t*)type;
    intptr_t count = map[-1];
    if (LIKELY(count > 0)) {
        const intptr_t* series = map - 1;
        do {
            series -= 2;
            auto from = (Object**)((uint8_t*)object + series[1]);
            auto to = (Object**)((uint8_t*)from + series[0] + size);
            for (; from < to; from++) visit(from);
        } while (--count);
    } else {
        // An array of structs: (number of references, bytes to skip) pairs that repeat for each element.
        auto from = (uint8_t*)object + map[-2];
        uint8_t* end = (uint8_t*)object + size - sizeof(void*);
        struct Item { uint32_t references, skip; };
        auto items = (const Item*)(map - 3);
        while (from < end) {
            for (intptr_t i = 0; i > count; i--) {
                Item item = items[i];
                auto stop = (Object**)from + item.references;
                for (auto field = (Object**)from; field < stop; field++) visit(field);
                from = (uint8_t*)stop + item.skip;
            }
        }
    }
}
