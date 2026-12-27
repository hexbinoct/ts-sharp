// The contract with the .NET runtime: what gcinterface.h expects to be defined, and the layout of objects in memory.
#pragma once
#include <assert.h>
#include <stddef.h>
#include <stdint.h>
#include <string.h>

#define FEATURE_NATIVEAOT 1 // pure virtual functions get a body, so that libstdc++ is not needed

#define DPTR(type) type*
#define __stdcall
#define CALLBACK
#define LIMITED_METHOD_CONTRACT
#ifdef _WIN32
typedef long HRESULT; // part of the names of functions there
#else
typedef int32_t HRESULT;
#endif
typedef uintptr_t TADDR;
#define S_OK 0
#define E_FAIL ((HRESULT)0x80004005)
#define E_OUTOFMEMORY ((HRESULT)0x8007000E)

/// What the runtime knows about a type. The compiler lays it out; only the parts the collector needs are here.
class MethodTable {
public:
    union {
        uint16_t componentSize; // of an array or string
        uint32_t flags;
    };
    uint32_t baseSize; // with the header, without elements

    static constexpr uint32_t ContainsPointers = 0x01000000;
    static constexpr uint32_t HasComponentSize = 0x80000000;

    static constexpr uint32_t HasCriticalFinalizer = 0x00000002;

    bool containsPointers() const { return flags & ContainsPointers; }
    bool hasCriticalFinalizer() const { return !(flags & HasComponentSize) && (flags & HasCriticalFinalizer); }
};

/// What is before the place that references point to: 4 unused bytes, and 4 bytes for lock or hash code.
#ifdef TSSHARP_NO_HEADERS
static constexpr size_t HeaderSize = 0; // see docs/GC-RUNTIME.md
#else
static constexpr size_t HeaderSize = 8;
#endif

/// Memory of an object: the header, then what references point to: the pointer to the MethodTable, and the fields. An array
/// has its length (4 bytes) after the MethodTable.
class Object {
public:
    MethodTable* type;
    uint32_t length;

    /// As the runtime computes it: in bytes, always with 8 for a header, a multiple of 8.
    size_t size() const {
        uint32_t flags = type->flags;
        size_t size = type->baseSize;
        if (flags & MethodTable::HasComponentSize) size = (size + (size_t)length * (uint16_t)flags + 7) & ~(size_t)7;
        return size;
    }

    /// What it takes of our heap.
    size_t space() const { return size() - 8 + HeaderSize; }
};

class Thread;
typedef Object* PTR_Object;
typedef Object** PTR_PTR_Object;
typedef Object** PTR_UNCHECKED_OBJECTREF;

#include "interface/gcinterface.h"

/// How the runtime calls back: roots, suspension, finalizer thread.
extern IGCToCLR* runtime;
