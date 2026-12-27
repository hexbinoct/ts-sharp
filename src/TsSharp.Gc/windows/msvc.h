// The collector is written for clang, and uses a dozen of its built-in functions. For Microsoft's cl.exe they are here, under the same names,
// so that nothing else has to know which compiler it is. (NativeAOT needs only Microsoft's C++ tools, and our build no more than that.)
// Only x64 with AVX2, BMI and POPCNT, as the program itself.
#pragma once
#include <immintrin.h>
#include <intrin.h>
#include <math.h>
#include <stdint.h>
#include <type_traits>

#define ALWAYS_INLINE __forceinline
#define NEVER_INLINE __declspec(noinline)

#if !defined(__clang__) || defined(TSGC_LIKE_MSVC) // the second one for checks with clang

#define __attribute__(x)
#define __builtin_expect(value, expected) (value)
#define __builtin_ctzll(x) ((int)_tzcnt_u64(x))
#define __builtin_clzll(x) ((int)_lzcnt_u64(x))
#define __builtin_popcountll(x) ((int)_mm_popcnt_u64(x))
#define __builtin_sqrt(x) sqrt(x)
#define __builtin_ia32_rdtsc() __rdtsc()
#define __builtin_ia32_pause() _mm_pause()
#define __builtin_ia32_clflush(p) _mm_clflush((const void*)(p))
#define __builtin_ia32_mfence() _mm_mfence()
#define __builtin_prefetch(p, ...) _mm_prefetch((const char*)(p), _MM_HINT_T0)

#ifndef __ATOMIC_SEQ_CST
#define __ATOMIC_RELAXED 0
#define __ATOMIC_CONSUME 1
#define __ATOMIC_ACQUIRE 2
#define __ATOMIC_RELEASE 3
#define __ATOMIC_ACQ_REL 4
#define __ATOMIC_SEQ_CST 5
#endif
// The order that is asked for does not matter: on x64 all of these are at least "acquire" and "release", if only the compiler keeps the order.
// No store with __ATOMIC_SEQ_CST: that would need more.
#define __atomic_store_n(p, value, order) tsgcStore((p), (value), std::integral_constant<int, (order)>())
#define __atomic_load_n(p, order) tsgcLoad(p)
#define __atomic_fetch_add(p, value, order) tsgcAdd((p), (value))
#define __atomic_exchange_n(p, value, order) tsgcExchange((p), (value))
#define __atomic_compare_exchange_n(p, expected, value, isWeak, order, orderElse) tsgcCompareExchange((p), (expected), (value))
#define __atomic_thread_fence(order) _mm_mfence()

template <typename T, typename V, int Order> __forceinline void tsgcStore(T* p, V value, std::integral_constant<int, Order>) {
    static_assert(Order != __ATOMIC_SEQ_CST);
    _ReadWriteBarrier();
    *(T volatile*)p = (T)value;
    _ReadWriteBarrier();
}
template <typename T> __forceinline T tsgcLoad(T* p) {
    T value = *(T volatile*)p;
    _ReadWriteBarrier();
    return value;
}
template <typename T, typename V> __forceinline T tsgcAdd(T* p, V value) {
    static_assert(sizeof(T) == 8 || sizeof(T) == 4);
    if constexpr (sizeof(T) == 8) return (T)_InterlockedExchangeAdd64((volatile long long*)p, (long long)value);
    else return (T)_InterlockedExchangeAdd((volatile long*)p, (long)value);
}
template <typename T, typename V> __forceinline T tsgcExchange(T* p, V value) {
    static_assert(sizeof(T) == 8);
    return (T)_InterlockedExchange64((volatile long long*)p, (long long)(T)value);
}
template <typename T, typename V> __forceinline bool tsgcCompareExchange(T* p, T* expected, V value) {
    static_assert(sizeof(T) == 8);
    auto before = (long long)*expected, found = _InterlockedCompareExchange64((volatile long long*)p, (long long)(T)value, before);
    *expected = (T)found;
    return found == before;
}

#endif

/// Of the instruction set x86-64-v3, what the collector and the compiled program use. For select.cpp, which runs before any of it.
inline bool processorHasAvx2AndBmi() {
    int info[4];
    __cpuid(info, 0);
    if (info[0] < 7) return false;
    __cpuid(info, 1);
    bool popcnt = info[2] >> 23 & 1, osxsave = info[2] >> 27 & 1;
    if (!popcnt || !osxsave || (_xgetbv(0) & 6) != 6) return false; // Windows saves the registers of AVX.
    __cpuidex(info, 7, 0);
    bool bmi1 = info[1] >> 3 & 1, avx2 = info[1] >> 5 & 1, bmi2 = info[1] >> 8 & 1;
    __cpuid(info, (int)0x80000000);
    if ((unsigned)info[0] < 0x80000001) return false;
    __cpuid(info, (int)0x80000001);
    bool lzcnt = info[2] >> 5 & 1;
    return bmi1 && avx2 && bmi2 && lzcnt;
}
