/*
 * Páginas de guarda para la memoria que reserva el propio C# (NativeMemory.AlignedAlloc). Se precarga con LD_PRELOAD en
 * vez de ASan: los accesos del código del JIT no los ve ASan, pero una página prohibida sí los detiene.
 */
#define _GNU_SOURCE
#include <dlfcn.h>
#include <pthread.h>
#include <stdlib.h>
#include <sys/mman.h>

#define MAX 4096
static struct { void *p, *base; size_t n; int libre; } tabla[MAX];
static unsigned usados;
static pthread_mutex_t cerrojo = PTHREAD_MUTEX_INITIALIZER;

void *aligned_alloc(size_t al, size_t n)
{
    size_t pag = 4096, util = (n + pag - 1) / pag * pag;
    if (n % al != 0 || al > pag) return NULL; /* Así el final del bloque coincide con la página prohibida. */
    char *b = mmap(NULL, util + 2 * pag, PROT_NONE, MAP_PRIVATE | MAP_ANONYMOUS, -1, 0);
    if (b == MAP_FAILED) return NULL;
    mprotect(b + pag, util, PROT_READ | PROT_WRITE);
    pthread_mutex_lock(&cerrojo);
    unsigned i = usados++ % MAX;
    if (tabla[i].libre) munmap(tabla[i].base, tabla[i].n);
    tabla[i].base = b; tabla[i].n = util + 2 * pag; tabla[i].libre = 0; tabla[i].p = b + pag + util - n;
    pthread_mutex_unlock(&cerrojo);
    return tabla[i].p;
}

void free(void *p)
{
    static void (*real)(void *);
    if (!p) return;
    if (((size_t)p & 63) == 0)
    {
        for (unsigned i = 0; i < MAX && i < usados; i++)
        {
            if (tabla[i].p != p) continue;
            if (tabla[i].libre) abort(); /* Doble liberación. */
            tabla[i].libre = 1;
            mprotect(tabla[i].base, tabla[i].n, PROT_NONE);
            return;
        }
    }
    if (!real) real = (void (*)(void *))dlsym(RTLD_NEXT, "free");
    real(p);
}
