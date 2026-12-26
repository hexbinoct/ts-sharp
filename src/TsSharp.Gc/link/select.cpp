// Takes the place of .NET's libstandalonegc-{enabled,disabled}.a: the runtime asks here for its collector and gets the one
// that is linked into the program. Nothing refers to .NET's own collector then, so the linker leaves it out.
#include <assert.h>
#include <stddef.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>

#define FEATURE_NATIVEAOT 1
#define DPTR(type) type*
#define __stdcall
#define CALLBACK
#define LIMITED_METHOD_CONTRACT
typedef int32_t HRESULT;
typedef uintptr_t TADDR;
class Thread;
class MethodTable;
class Object;
typedef Object* PTR_Object;
typedef Object** PTR_PTR_Object;
typedef Object** PTR_UNCHECKED_OBJECTREF;
struct StressLogMsg;
#include "../interface/gcenv.ee.h"
#include "../interface/gctoeeinterface.standalone.inl"

extern IGCHeap* g_pGCHeap; // gcheaputilities.cpp
extern IGCHandleManager* g_pGCHandleManager;
extern GcDacVars g_gc_dac_vars;
extern GcDacVars* g_gcDacGlobals;

extern "C" HRESULT GC_Initialize(IGCToCLR*, IGCHeap**, IGCHandleManager**, GcDacVars*);

HRESULT InitializeGCSelector() {
    // The runtime asks later, and has a message of its own, but by then the collector has run instructions of this kind.
    __builtin_cpu_init();
    if (!__builtin_cpu_supports("avx2") || !__builtin_cpu_supports("bmi") || !__builtin_cpu_supports("bmi2") || !__builtin_cpu_supports("popcnt")) {
        fputs("This program needs a processor with AVX2, BMI1 and BMI2 (x86-64-v3).\n", stderr);
        exit(1);
    }
    static standalone::GCToEEInterface runtime;
    IGCHeap* heap;
    IGCHandleManager* handles;
    HRESULT result = GC_Initialize(&runtime, &heap, &handles, &g_gc_dac_vars);
    if (result == 0) {
        g_pGCHeap = heap;
        g_pGCHandleManager = handles;
        g_gcDacGlobals = &g_gc_dac_vars;
    }
    return result;
}

#ifdef TSSHARP_NO_HEADERS
// .NET's looks into the header, whether the object still is to be finalized. Our collector does not give it others.
extern "C" Object* __wrap_RhpGetNextFinalizableObject() { return g_pGCHeap->GetNextFinalizable(); }
#endif

// Which events a tracing tool wants from the collector: ours sends none.
void InitializeGCEventLock() {}
class GCHeapUtilities {
    static void RecordEventStateChange(bool isPublicProvider, GCEventKeyword keywords, GCEventLevel level);
};
void GCHeapUtilities::RecordEventStateChange(bool, GCEventKeyword, GCEventLevel) {}
