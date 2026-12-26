// Only for checks on Linux (check.py): the few things of Microsoft's C runtime that a NativeAOT program links statically, so that a Windows
// program can be linked without Microsoft's libraries, and run with Wine. Everything else comes from ucrtbase.dll. Not a C runtime for anything else:
// no C++ exceptions, no security cookies that are worth the name.
typedef unsigned long long size_t;
typedef unsigned long DWORD;
typedef void (__cdecl *Initializer)();
typedef void (__stdcall *TlsCallback)(void*, DWORD, void*);

extern "C" {
void* __cdecl malloc(size_t);
void __cdecl free(void*);
int __cdecl _crt_atexit(Initializer);
void __cdecl _initterm(Initializer*, Initializer*);
int __cdecl _configure_wide_argv(int);
int __cdecl _initialize_wide_environment();
int __cdecl _configure_narrow_argv(int);
int __cdecl _initialize_narrow_environment();
int* __cdecl __p___argc();
wchar_t*** __cdecl __p___wargv();
wchar_t*** __cdecl __p__wenviron();
[[noreturn]] void __cdecl exit(int);
[[noreturn]] void __cdecl abort();
__declspec(dllimport) DWORD __stdcall GetVersion();

int wmain(int, wchar_t**, wchar_t**);

int _fltused = 0x9875;
int __isa_available = 5; // AVX2
size_t __security_cookie = 0x2B992DDFA232;

// ---- Tables that the linker puts together: initializers, and what each thread gets
#pragma section(".CRT$XCA", long, read)
#pragma section(".CRT$XCZ", long, read)
#pragma section(".CRT$XIA", long, read)
#pragma section(".CRT$XIZ", long, read)
#pragma section(".CRT$XDA", long, read)
#pragma section(".CRT$XDZ", long, read)
#pragma section(".CRT$XLA", long, read)
#pragma section(".CRT$XLC", long, read)
#pragma section(".CRT$XLZ", long, read)
#pragma section(".rdata$T", long, read)
#pragma section(".tls", long, read, write)
#pragma section(".tls$ZZZ", long, read, write)
#pragma comment(linker, "/merge:.CRT=.rdata")
__declspec(allocate(".CRT$XCA")) Initializer __xc_a[1] = {};
__declspec(allocate(".CRT$XCZ")) Initializer __xc_z[1] = {};
__declspec(allocate(".CRT$XIA")) Initializer __xi_a[1] = {};
__declspec(allocate(".CRT$XIZ")) Initializer __xi_z[1] = {};
__declspec(allocate(".CRT$XDA")) Initializer __xd_a[1] = {};
__declspec(allocate(".CRT$XDZ")) Initializer __xd_z[1] = {};

unsigned _tls_index;
__declspec(allocate(".tls")) char _tls_start = 0;
__declspec(allocate(".tls$ZZZ")) char _tls_end = 0;

__declspec(thread) bool __tls_guard;
void __cdecl __dyn_tls_on_demand_init() {
    if (__tls_guard) return;
    __tls_guard = true;
    for (Initializer* p = __xd_a + 1; p != __xd_z; p++) if (*p) (*p)();
}
void __stdcall __dyn_tls_init(void*, DWORD reason, void*) {
    if (reason == 2) __dyn_tls_on_demand_init(); // DLL_THREAD_ATTACH
}
__declspec(allocate(".CRT$XLA")) TlsCallback __xl_a[1] = {};
__declspec(allocate(".CRT$XLC")) TlsCallback __xl_c[1] = {__dyn_tls_init};
__declspec(allocate(".CRT$XLZ")) TlsCallback __xl_z[1] = {};

struct TlsDirectory { char* start; char* end; unsigned* index; TlsCallback* callbacks; DWORD zeros, flags; };
extern const __declspec(allocate(".rdata$T")) TlsDirectory _tls_used = {&_tls_start, &_tls_end, &_tls_index, __xl_a + 1, 0, 0};

// ---- What the compiler calls
void __cdecl __security_check_cookie(size_t cookie) { if (cookie != __security_cookie) abort(); }
int __cdecl __GSHandlerCheck(void*, void*, void*, void*) { return 1; } // go on searching
[[noreturn]] void __cdecl __report_rangecheckfailure() { abort(); }
[[noreturn]] int __cdecl _purecall() { abort(); }
__asm__(".text\n .globl __chkstk\n __chkstk: pushq %rcx\n pushq %rax\n cmpq $0x1000, %rax\n leaq 24(%rsp), %rcx\n jb 2f\n"
        "1: subq $0x1000, %rcx\n testq %rcx, (%rcx)\n subq $0x1000, %rax\n cmpq $0x1000, %rax\n ja 1b\n"
        "2: subq %rax, %rcx\n testq %rcx, (%rcx)\n popq %rax\n popq %rcx\n ret\n"
        ".globl tscrtDispatch\n tscrtDispatch: jmpq *%rax\n");
void tscrtDispatch();
static void checkCall() {}
void* __guard_check_icall_fptr = (void*)checkCall;
void* __guard_dispatch_icall_fptr = (void*)tscrtDispatch;

int __cdecl atexit(Initializer f) { return _crt_atexit(f); }

void wmainCRTStartup() {
    __security_cookie ^= (size_t)&__security_cookie; // before the first function that uses it
    _configure_wide_argv(1);
    _initialize_wide_environment();
    _configure_narrow_argv(1);
    _initialize_narrow_environment();
    _initterm(__xi_a, __xi_z);
    __dyn_tls_on_demand_init();
    _initterm(__xc_a, __xc_z);
    exit(wmain(*__p___argc(), *__p___wargv(), *__p__wenviron()));
}
}

namespace std { struct nothrow_t {}; extern const nothrow_t nothrow; const nothrow_t nothrow; }
void* __cdecl operator new(size_t size, const std::nothrow_t&) noexcept { return malloc(size ? size : 1); }
void* __cdecl operator new[](size_t size, const std::nothrow_t&) noexcept { return malloc(size ? size : 1); }
void __cdecl operator delete(void* p) noexcept { free(p); }
void __cdecl operator delete(void* p, size_t) noexcept { free(p); }
void __cdecl operator delete[](void* p) noexcept { free(p); }
void __cdecl operator delete[](void* p, size_t) noexcept { free(p); }

// ---- Not C runtime: a gap of Wine 9 that would make every test hang. The runtime stops a thread at any place of compiled code only if the context says that it
// is trustworthy (CONTEXT_EXCEPTION_REPORTING), which Windows does and Wine does not. The addresses that Wine gives are right, with one exception: a thread that the runtime
// has stopped before, and that is just going on (NtContinue), seems to be there already, but has not got all of its registers back. .NET had this problem on old versions of
// Windows, and solved it like this (Thread::CheckPendingRedirect): never twice in a row at the same address.
extern "C" {
__declspec(dllimport) void* __stdcall GetModuleHandleA(const char*);
__declspec(dllimport) void* __stdcall GetProcAddress(void*, const char*);
static int __stdcall getThreadContext(void* thread, void* context) {
    static int (__stdcall *s_real)(void*, void*);
    if (!s_real) s_real = (int (__stdcall *)(void*, void*))GetProcAddress(GetModuleHandleA("kernel32"), "GetThreadContext");
    auto flags = (DWORD*)((char*)context + 48); // CONTEXT::ContextFlags
    bool isAsked = *flags & 0x40000000;         // CONTEXT_EXCEPTION_REQUEST
    int result = s_real(thread, context);
    if (result && isAsked) {
        static size_t s_last[4096]; // by handle
        size_t &last = s_last[((size_t)thread >> 2) & 4095], address = *(size_t*)((char*)context + 0xF8); // CONTEXT::Rip
        if (address != last) *flags |= 0x80000000;
        last = address;
    }
    return result;
}
void* __imp_GetThreadContext = (void*)getThreadContext;
}
