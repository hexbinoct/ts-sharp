// Programs without object headers (docs/GC-RUNTIME.md): the Lock of each object that somebody has locked. With headers, .NET keeps it there.
//
// The threads ask for it in the middle of compiled code, like for a new object (tools/corelib/patch/ObjectHeader.cs). They cannot be stopped in
// here, so a collection finds the table complete, and nobody else in it. That is when entries of dead objects are taken out, and larger or
// smaller tables put in its place. In between, entries are only added.
#pragma once
#include "heap.h"

/// One of 16 parts, by address, so that threads that add seldom meet.
struct alignas(64) LockTable {
    struct Entry {
        std::atomic<Object*> object;
        Object* lock; // written before object
    };
    struct Table {
        Table* older; // which a thread may still be reading. Until the next collection
        size_t mask;  // half of the entries are free at least
        Entry entries[1];
    };
    std::atomic<Table*> table;
    size_t count;
    Lock adding;

    Object* find(Object* object) const;
    /// Returns the lock that the object has: another thread may have been faster.
    Object* add(Object* object, Object* lock);
    void markOfLiving(bool& isNew);
    void removeDead();
};

/// During a collection: a lock lives if its object does. Returns whether that has marked any.
bool markLocksOfLiving();
void removeLocksOfDead();
