/* A system that is short of threads: the thread number NOTHREAD (from 1) that a collector asks for is refused, once. ts-sharp's collector makes its threads with
   all signals blocked, which tells them from those of the runtime. For LD_PRELOAD; scripts/test_gc.py --only limits builds and uses it. */
#define _GNU_SOURCE
#include <dlfcn.h>
#include <errno.h>
#include <pthread.h>
#include <signal.h>
#include <stdio.h>
#include <stdlib.h>

int pthread_create(pthread_t* thread, const pthread_attr_t* attributes, void* (*start)(void*), void* argument) {
    static int (*original)(pthread_t*, const pthread_attr_t*, void* (*)(void*), void*);
    static int count;
    if (!original) original = (int (*)(pthread_t*, const pthread_attr_t*, void* (*)(void*), void*))dlsym(RTLD_NEXT, "pthread_create");
    sigset_t blocked;
    pthread_sigmask(SIG_SETMASK, NULL, &blocked);
    const char* refused = getenv("NOTHREAD");
    if (refused && sigismember(&blocked, SIGTERM) && sigismember(&blocked, SIGSEGV) && ++count == atoi(refused)) {
        fprintf(stderr, "refused thread %d\n", count);
        return EAGAIN;
    }
    return original(thread, attributes, start, argument);
}
