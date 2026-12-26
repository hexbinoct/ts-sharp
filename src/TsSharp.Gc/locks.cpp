#include "locks.h"
#include "mark.h"

static constexpr size_t Parts = 16;
static LockTable s_parts[Parts];

static uint64_t hashOf(Object* object) { return ((uintptr_t)object >> 3) * 0x9E3779B97F4A7C15; }
static LockTable& partOf(Object* object) { return s_parts[hashOf(object) >> 60]; }

/// The entry of the object, or the free one where it belongs. If that is free, it may no longer be when this returns.
static LockTable::Entry* lookUp(LockTable::Table* table, Object* object, bool& isThere) {
    size_t i = hashOf(object) >> 24;
    for (;; i++) {
        LockTable::Entry* entry = &table->entries[i & table->mask];
        Object* here = entry->object.load(std::memory_order_acquire);
        isThere = here == object;
        if (isThere || !here) return entry;
    }
}

static LockTable::Table* newTable(size_t size) {
    auto table = (LockTable::Table*)calloc(1, sizeof(LockTable::Table) + size * sizeof(LockTable::Entry));
    if (!table) fail("out of memory for the locks");
    table->mask = size - 1;
    return table;
}

static void addTo(LockTable::Table* table, Object* object, Object* lock) {
    bool isThere;
    LockTable::Entry* entry = lookUp(table, object, isThere);
    entry->lock = lock;
    entry->object.store(object, std::memory_order_release);
}

Object* LockTable::find(Object* object) const {
    Table* t = table.load(std::memory_order_acquire);
    if (!t) return nullptr;
    bool isThere;
    Entry* entry = lookUp(t, object, isThere);
    return isThere ? entry->lock : nullptr;
}

Object* LockTable::add(Object* object, Object* lock) {
    Locked locked(adding);
    if (Object* found = find(object)) return found;
    Table* t = table.load(std::memory_order_relaxed);
    if (!t || (count + 1) * 2 > t->mask + 1) {
        Table* larger = newTable(t ? (t->mask + 1) * 2 : 64);
        for (size_t i = 0; t && i <= t->mask; i++) {
            if (Object* o = t->entries[i].object.load(std::memory_order_relaxed)) addTo(larger, o, t->entries[i].lock);
        }
        larger->older = t;
        table.store(t = larger, std::memory_order_release);
    }
    addTo(t, object, lock);
    count++;
    heap.sinceCollection.fetch_add(4 * sizeof(Entry), std::memory_order_relaxed);
    return lock;
}

template <typename Visit> static void forEach(LockTable::Table* table, Visit visit) {
    for (size_t i = 0; table && i <= table->mask; i++) {
        if (Object* object = table->entries[i].object.load(std::memory_order_relaxed)) visit(object, table->entries[i].lock);
    }
}

void LockTable::markOfLiving(bool& isNew) {
    forEach(table.load(std::memory_order_relaxed), [&](Object* object, Object* lock) {
        if (!heap.isMarked(object) || heap.isMarked(lock)) return;
        markRoot(lock);
        isNew = true;
    });
}

void LockTable::removeDead() {
    Table* t = table.load(std::memory_order_relaxed);
    if (!t) return;
    Table* old = t->older;
    t->older = nullptr;
    struct Living { Object* object; Object* lock; };
    static List<Living> living;
    living.clear();
    forEach(t, [&](Object* object, Object* lock) {
        if (heap.isMarked(object)) living.add({object, lock});
    });
    size_t size = t->mask + 1;
    if (living.count != count) {
        if (size > 64 && count * 8 < size) { // It has been too large since the last collection.
            Table* smaller = newTable(size / 2);
            table.store(smaller, std::memory_order_relaxed);
            t->older = old;
            old = t;
            t = smaller;
        } else {
            memset((void*)t->entries, 0, size * sizeof(Entry));
        }
        for (size_t i = 0; i < living.count; i++) addTo(t, living[i].object, living[i].lock);
        count = living.count;
    }
    while (old) {
        Table* next = old->older;
        free(old);
        old = next;
    }
}

bool markLocksOfLiving() {
    bool isNew = false;
    for (LockTable& part : s_parts) part.markOfLiving(isNew);
    if (isNew) markAll();
    return isNew;
}

void removeLocksOfDead() {
    for (LockTable& part : s_parts) part.removeDead();
}

#ifdef TSSHARP_NO_HEADERS
extern "C" Object* tsgcFindLock(Object* object) { return partOf(object).find(object); }
extern "C" Object* tsgcAddLock(Object* object, Object* lock) { return partOf(object).add(object, lock); }
#endif
