// The few names that the interface headers of the .NET runtime (src/coreclr/gc/gcinterface.h) expect to exist.
#pragma once
#include <assert.h>
#include <stddef.h>
#include <stdint.h>
#include <string.h>

#define __stdcall
#define CALLBACK
#define LIMITED_METHOD_CONTRACT
#define DPTR(type) type*
typedef int32_t HRESULT;
typedef uint32_t DWORD;
typedef int BOOL;
typedef uintptr_t TADDR;
#define S_OK 0
#define E_FAIL ((HRESULT)0x80004005)

class Thread;

struct MethodTable
{
    union
    {
        uint16_t componentSize;
        uint32_t flags;
    };
    uint32_t baseSize;
    MethodTable* related;

    bool HasPointers() const { return flags & 0x01000000; }
    bool HasComponentSize() const { return flags & 0x80000000; }
    bool HasFinalizer() const { return flags & 0x00100000; }
};

class Object
{
public:
    MethodTable* mt;
    uint32_t& Header() { return ((uint32_t*)this)[-1]; }
    // In bytes, with the header.
    size_t Size() const
    {
        size_t size = mt->baseSize;
        if (mt->HasComponentSize()) size += (size_t)mt->componentSize * *(const uint32_t*)(this + 1);
        return (size + 7) & ~(size_t)7;
    }
};

typedef Object** PTR_PTR_Object;
typedef Object** PTR_UNCHECKED_OBJECTREF;
typedef Object* _UNCHECKED_OBJECTREF;

#include "gcinterface.h"
