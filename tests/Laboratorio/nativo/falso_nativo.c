/*
 * Sistema operativo de mentira para probar con AddressSanitizer y UndefinedBehaviorSanitizer el único código de
 * RadioEmblema que maneja memoria nativa: usbdevfs (URB), AMediaCodec y AAudio.
 *
 * ASan y UBSan solo vigilan código compilado por clang, no el C# compilado por el JIT. Por eso hay dos defensas:
 *  - Este archivo se compila con -fsanitize=address,undefined: cada lectura o escritura que hace aquí «el sistema» en
 *    memoria reservada por C# se comprueba (memoria liberada, fuera del bloque, puntero mal alineado, doble free).
 *  - Los búferes que «el sistema» presta a C# acaban justo en una página prohibida y se vuelven inaccesibles al
 *    devolverlos: si el C# se sale o los usa después, el proceso cae en el acto.
 *
 * El comportamiento lo decide un guion de bytes (los datos del fuzzer). Compilación: véase sanitizadores.sh.
 */
#define _GNU_SOURCE
#include <errno.h>
#include <linux/ioctl.h>
#include <linux/usbdevice_fs.h>
#include <poll.h>
#include <pthread.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/mman.h>
#include <unistd.h>

#if __has_feature(address_sanitizer)
#include <sanitizer/asan_interface.h>
#else
#define __asan_region_is_poisoned(p, n) NULL /* Compilación sin ASan para la pasada con guarda.c. */
#endif

#define API __attribute__((visibility("default")))

static const uint8_t *guion;
static size_t guion_n, guion_i;
static uint8_t copia[1 << 16];

static int sig(void) { return guion_i < guion_n ? guion[guion_i++] : -1; }
static int sig0(void) { int v = sig(); return v < 0 ? 0 : v; }

static void fallo(const char *que)
{
    fprintf(stderr, "==FALSO_NATIVO== ERROR: %s\n", que);
    abort();
}

/* ------------------------------------------------------------ Memoria prestada con página de guarda */
typedef struct { uint8_t *base; size_t total, n; uint8_t *p; } Guarda;
#define RETENIDAS 256
static struct { void *p; size_t n; } retenidas[RETENIDAS];
static unsigned retenida;

static Guarda guarda_nueva(size_t n)
{
    size_t pag = 4096, util = ((n + pag - 1) / pag + (n == 0)) * pag;
    Guarda g = { .total = util + 2 * pag, .n = n };
    g.base = mmap(NULL, g.total, PROT_NONE, MAP_PRIVATE | MAP_ANONYMOUS, -1, 0);
    if (g.base == MAP_FAILED || mprotect(g.base + pag, util, PROT_READ | PROT_WRITE) != 0) fallo("sin memoria para la prueba");
    g.p = g.base + pag + util - n;
    memset(g.base + pag, 0xA5, util - n);
    return g;
}

static void guarda_fin(Guarda *g)
{
    if (!g->base) return;
    for (uint8_t *q = g->base + 4096; q < g->p; q++) if (*q != 0xA5) fallo("escritura antes del comienzo del búfer prestado");
    mprotect(g->base, g->total, PROT_NONE);
    if (retenidas[retenida].p) munmap(retenidas[retenida].p, retenidas[retenida].n);
    retenidas[retenida].p = g->base;
    retenidas[retenida].n = g->total;
    retenida = (retenida + 1) % RETENIDAS;
    memset(g, 0, sizeof *g);
}

static Guarda del_llamante;
API uint8_t *falso_reserva(int n) { guarda_fin(&del_llamante); del_llamante = guarda_nueva((size_t)n); return del_llamante.p; }

/* ------------------------------------------------------------ usbdevfs */
#define MAX_URB 128
static struct usbdevfs_urb *vuelo[MAX_URB];
static int n_vuelo, cancelados[MAX_URB], usb_ido;
static uint32_t usb_pos;

API uint8_t falso_usb_byte(uint32_t pos) { return (uint8_t)((pos * 167u) ^ (pos >> 8)); }
API uint32_t falso_usb_pos(void) { return usb_pos; }
API void falso_usb_desconectado(void) { usb_ido = 1; }
API int falso_usb_en_vuelo(void) { return n_vuelo; }

static void quita(int i)
{
    for (int k = i; k + 1 < n_vuelo; k++) { vuelo[k] = vuelo[k + 1]; cancelados[k] = cancelados[k + 1]; }
    n_vuelo--;
}

static int error(int e) { errno = e; return -1; }

API int falso_ioctl(int fd, unsigned long req, void *arg) __asm__("ioctl");
API int falso_ioctl(int fd, unsigned long req, void *arg)
{
    if (fd != 1000) return error(EBADF);
    if (usb_ido) { n_vuelo = 0; return error(ENODEV); }
    switch (req)
    {
        case USBDEVFS_CONTROL:
        {
            struct usbdevfs_ctrltransfer *t = arg;
            int modo = sig0();
            if (modo >= 250) return error((int[]){ EINTR, EPIPE, ETIMEDOUT, ENODEV, EPROTO, EIO }[modo - 250]);
            uint8_t *d = t->data;
            unsigned suma = 0;
            if (t->bRequestType & 0x80) { int n = modo % (t->wLength + 1); for (int i = 0; i < n; i++) d[i] = (uint8_t)i; return n; }
            for (int i = 0; i < t->wLength; i++) suma += d[i];
            return suma == 0xFFFFFFFFu ? 0 : t->wLength;
        }
        case USBDEVFS_SUBMITURB:
        {
            struct usbdevfs_urb *u = arg;
            if (u->type != USBDEVFS_URB_TYPE_BULK || u->number_of_packets != 0 || u->flags != 0) fallo("URB mal formado");
            if (u->buffer_length <= 0 || __asan_region_is_poisoned(u->buffer, (size_t)u->buffer_length)) fallo("el búfer del URB no es memoria válida");
            uint8_t *b = u->buffer;
            for (int i = 0; i < n_vuelo; i++)
            {
                uint8_t *o = vuelo[i]->buffer;
                if (vuelo[i] == u) fallo("URB enviado dos veces");
                if (b < o + vuelo[i]->buffer_length && o < b + u->buffer_length) fallo("dos URB comparten búfer");
                if ((uint8_t *)u < o + vuelo[i]->buffer_length && o < (uint8_t *)(u + 1)) fallo("un URB está dentro de un búfer");
            }
            int modo = sig0();
            if (modo >= 252) return error((int[]){ EINTR, ENOMEM, ENODEV, EPIPE }[modo - 252]);
            if (n_vuelo == MAX_URB) return error(ENOMEM);
            cancelados[n_vuelo] = 0;
            vuelo[n_vuelo++] = u;
            return 0;
        }
        case USBDEVFS_DISCARDURB:
            for (int i = 0; i < n_vuelo; i++) if (vuelo[i] == arg) { cancelados[i] = 1; return 0; }
            return error(EINVAL);
        case USBDEVFS_REAPURBNDELAY:
        {
            if (n_vuelo == 0) return error(EAGAIN);
            int modo = sig(), i = 0;
            if (modo < 0) { for (i = 0; i < n_vuelo && !cancelados[i]; i++) { } if (i == n_vuelo) return error(EAGAIN); modo = 0; }
            else if (modo == 255) return error(EINTR);
            else if (modo == 254) return error(EAGAIN);
            struct usbdevfs_urb *u = vuelo[i];
            int largo = 0;
            if (cancelados[i]) u->status = -ENOENT;
            else if (modo >= 246) u->status = -(int[]){ EPROTO, EOVERFLOW, EPIPE, EILSEQ, ESHUTDOWN, EIO, ETIMEDOUT, EREMOTEIO }[modo - 246];
            else
            {
                u->status = 0;
                largo = modo < 128 ? u->buffer_length : modo == 128 ? 0 : (modo * 131) % (u->buffer_length + 1);
                uint8_t *b = u->buffer;
                for (int k = 0; k < largo; k++) b[k] = falso_usb_byte(usb_pos++);
            }
            u->actual_length = largo;
            *(void **)arg = u;
            quita(i);
            return 0;
        }
        default: return error(ENOTTY);
    }
}

API int falso_poll(struct pollfd *f, unsigned long n, int ms) __asm__("poll");
API int falso_poll(struct pollfd *f, unsigned long n, int ms)
{
    (void)ms;
    if (n != 1 || f->fd != 1000) fallo("poll inesperado");
    int modo = sig();
    f->revents = 0;
    if (modo < 0) { for (int i = 0; i < n_vuelo; i++) if (cancelados[i]) { f->revents = POLLOUT; return 1; } return 0; }
    if (modo == 255) { usb_ido = 1; f->revents = POLLHUP | POLLERR; return 1; }
    if (modo == 254) return error(EINTR);
    if (modo == 253 || n_vuelo == 0) return 0;
    f->revents = POLLOUT;
    return 1;
}

API unsigned falso_getuid(void) __asm__("getuid");
API unsigned falso_getuid(void) { return 1000; }

/* ------------------------------------------------------------ AMediaCodec */
typedef struct { int32_t tasa, canales, pcm; } AMediaFormat;
typedef struct { int32_t offset, size; int64_t us; uint32_t flags; } Info;
#define BUFS 4
typedef struct { int arrancado; Guarda ent[BUFS], sal[BUFS]; int ent_dada[BUFS], sal_dada[BUFS]; } AMediaCodec;
static int formatos, codecs;

API AMediaFormat *AMediaFormat_new(void) { formatos++; return calloc(1, sizeof(AMediaFormat)); }
API int AMediaFormat_delete(AMediaFormat *f) { f->tasa = -1; free(f); formatos--; return 0; }
API void AMediaFormat_setString(AMediaFormat *f, const char *k, const char *v) { f->tasa += 0; if (strcmp(k, "mime") || strncmp(v, "audio/", 6)) fallo("clave de texto inesperada"); }
API void AMediaFormat_setInt32(AMediaFormat *f, const char *k, int32_t v)
{
    if (!strcmp(k, "sample-rate")) f->tasa = v; else if (!strcmp(k, "channel-count")) f->canales = v;
    else if (!strcmp(k, "pcm-encoding")) f->pcm = v; else if (strcmp(k, "is-adts")) fallo("clave entera inesperada");
}
API void AMediaFormat_setBuffer(AMediaFormat *f, const char *k, const void *d, size_t n)
{
    f->tasa += 0;
    if (strncmp(k, "csd-", 4)) fallo("clave de datos inesperada");
    void *c = malloc(n); if (n) memcpy(c, d, n); free(c);
}
API uint8_t AMediaFormat_getInt32(AMediaFormat *f, const char *k, int32_t *v)
{
    int32_t x = !strcmp(k, "sample-rate") ? f->tasa : !strcmp(k, "channel-count") ? f->canales : f->pcm;
    if (x == INT32_MIN) return 0;
    *v = x; return 1;
}

API AMediaCodec *AMediaCodec_createDecoderByType(const char *mime)
{
    if (strncmp(mime, "audio/", 6)) fallo("tipo inesperado");
    if (sig0() == 255) return NULL;
    codecs++;
    return calloc(1, sizeof(AMediaCodec));
}
API int AMediaCodec_configure(AMediaCodec *c, AMediaFormat *f, void *s, void *k, uint32_t fl) { (void)s; (void)k; (void)fl; c->arrancado = 0; return f->tasa == 0 || sig0() == 255 ? -10000 : 0; }
API int AMediaCodec_start(AMediaCodec *c) { c->arrancado = 1; return sig0() == 255 ? -10000 : 0; }
static void suelta(AMediaCodec *c) { for (int i = 0; i < BUFS; i++) { guarda_fin(&c->ent[i]); guarda_fin(&c->sal[i]); c->ent_dada[i] = c->sal_dada[i] = 0; } }
API int AMediaCodec_stop(AMediaCodec *c) { c->arrancado = 0; suelta(c); return 0; }
API int AMediaCodec_flush(AMediaCodec *c) { suelta(c); return 0; }
API int AMediaCodec_delete(AMediaCodec *c) { suelta(c); free(c); codecs--; return 0; }

API intptr_t AMediaCodec_dequeueInputBuffer(AMediaCodec *c, int64_t us)
{
    (void)us;
    int m = sig(), i = m & 3;
    if (m < 0 || m >= 240 || !c->arrancado || c->ent_dada[i]) return -1;
    c->ent_dada[i] = 1;
    return i;
}
API uint8_t *AMediaCodec_getInputBuffer(AMediaCodec *c, size_t i, size_t *n)
{
    if (i >= BUFS || !c->ent_dada[i]) fallo("búfer de entrada que no se había prestado");
    int m = sig0();
    if (m == 255) return NULL;
    c->ent[i] = guarda_nueva((size_t)m * 17);
    *n = c->ent[i].n;
    return c->ent[i].p;
}
API int AMediaCodec_queueInputBuffer(AMediaCodec *c, size_t i, intptr_t o, size_t n, uint64_t us, uint32_t fl)
{
    (void)us; (void)fl;
    if (i >= BUFS || !c->ent_dada[i]) fallo("se devuelve un búfer de entrada ajeno");
    if (o != 0 || n > c->ent[i].n) fallo("tamaño de entrada mayor que el búfer");
    unsigned suma = 0; for (size_t k = 0; k < n; k++) suma += c->ent[i].p[k];
    guarda_fin(&c->ent[i]);
    c->ent_dada[i] = 0;
    return suma == 0xFFFFFFFFu;
}
API intptr_t AMediaCodec_dequeueOutputBuffer(AMediaCodec *c, Info *info, int64_t us)
{
    (void)us;
    int m = sig(), i = m & 3;
    if (m < 0) return -1;
    if (m >= 240) return m == 240 ? -2 : m == 241 ? -3 : m == 242 ? -10000 : -1;
    if (!c->arrancado || c->sal_dada[i]) return -1;
    size_t cap = (size_t)sig0() * 16;
    int d = sig0();
    memset(info, 0, sizeof *info);
    info->offset = (int32_t)(cap ? (size_t)(d & 15) * 4 % cap : 0);
    info->size = (int32_t)(cap - (size_t)info->offset);
    if (d & 16) info->size /= 2;
    if ((d & 0xE0) == 0xE0 && info->size > 3) info->size -= 1 + (d & 1); /* Trozo de muestra al final. */
    c->sal[i] = guarda_nueva(cap);
    for (size_t k = 0; k < cap; k++) c->sal[i].p[k] = 0;
    c->sal_dada[i] = 1;
    return i;
}
API uint8_t *AMediaCodec_getOutputBuffer(AMediaCodec *c, size_t i, size_t *n)
{
    if (i >= BUFS || !c->sal_dada[i]) fallo("búfer de salida que no se había prestado");
    *n = c->sal[i].n;
    return sig0() == 255 ? NULL : c->sal[i].p;
}
API int AMediaCodec_releaseOutputBuffer(AMediaCodec *c, size_t i, uint8_t r)
{
    (void)r;
    if (i >= BUFS || !c->sal_dada[i]) fallo("búfer de salida devuelto dos veces");
    guarda_fin(&c->sal[i]);
    c->sal_dada[i] = 0;
    return 0;
}
API AMediaFormat *AMediaCodec_getOutputFormat(AMediaCodec *c)
{
    int m = sig0();
    if (m == 255 || !c->arrancado) return NULL;
    AMediaFormat *f = AMediaFormat_new();
    f->tasa = (int[]){ 48000, 44100, 22050, 8000, 96000, 48000, 11025, INT32_MIN }[m & 7];
    f->canales = (int[]){ 2, 1, 6, INT32_MIN }[(m >> 3) & 3];
    f->pcm = (int[]){ 2, 4, 4, INT32_MIN }[(m >> 5) & 3];
    return f;
}

/* ------------------------------------------------------------ AAudio */
typedef int (*Datos)(void *, void *, void *, int);
typedef void (*Error)(void *, void *, int);
typedef struct { int dir, canales, formato, id; Datos datos; Error error; void *u; } Flujo;
static int constructores, flujos;
static Flujo *abierto;
/* Como en AAudio, cerrar un flujo espera a que termine la retrollamada en curso. */
static pthread_mutex_t retrollamada = PTHREAD_MUTEX_INITIALIZER;

API int AAudio_createStreamBuilder(Flujo **b) { if (sig0() == 255) return -896; constructores++; *b = calloc(1, sizeof(Flujo)); return 0; }
API int AAudioStreamBuilder_delete(Flujo *b) { b->dir = -1; free(b); constructores--; return 0; }
API void AAudioStreamBuilder_setDirection(Flujo *b, int v) { b->dir = v; }
API void AAudioStreamBuilder_setDeviceId(Flujo *b, int v) { b->id = v; }
API void AAudioStreamBuilder_setSampleRate(Flujo *b, int v) { b->dir += 0 * v; }
API void AAudioStreamBuilder_setChannelCount(Flujo *b, int v) { b->canales = v; }
API void AAudioStreamBuilder_setFormat(Flujo *b, int v) { b->formato = v; }
API void AAudioStreamBuilder_setSharingMode(Flujo *b, int v) { b->dir += 0 * v; }
API void AAudioStreamBuilder_setPerformanceMode(Flujo *b, int v) { b->dir += 0 * v; }
API void AAudioStreamBuilder_setUsage(Flujo *b, int v) { b->dir += 0 * v; }
API void AAudioStreamBuilder_setContentType(Flujo *b, int v) { b->dir += 0 * v; }
API void AAudioStreamBuilder_setInputPreset(Flujo *b, int v) { b->dir += 0 * v; }
API void AAudioStreamBuilder_setDataCallback(Flujo *b, Datos f, void *u) { b->datos = f; b->u = u; }
API void AAudioStreamBuilder_setErrorCallback(Flujo *b, Error f, void *u) { b->error = f; b->u = u; }
API int AAudioStreamBuilder_openStream(Flujo *b, Flujo **s)
{
    int m = sig0();
    if (m == 255) return -889;
    Flujo *f = malloc(sizeof *f);
    *f = *b;
    if (m >= 200) f->canales = 1 + (m & 7); /* El sistema puede no respetar el número de canales pedido. */
    if (m >= 190 && m < 200) f->id++;
    flujos++; abierto = f; *s = f;
    return 0;
}
API int AAudioStream_requestStart(Flujo *s) { return s->dir < 0 || sig0() == 255 ? -895 : 0; }
API int AAudioStream_requestStop(Flujo *s) { return s->dir < 0 ? -895 : 0; }
API int AAudioStream_close(Flujo *s) 
{
    pthread_mutex_lock(&retrollamada);
    if (s == abierto) abierto = NULL;
    s->dir = -1;
    free(s);
    flujos--;
    pthread_mutex_unlock(&retrollamada);
    return 0;
}
API int AAudioStream_getSampleRate(Flujo *s) { return s->dir < 0 ? 0 : 48000; }
API int AAudioStream_getChannelCount(Flujo *s) { return s->canales; }
API int AAudioStream_getDeviceId(Flujo *s) { return s->id; }
API int AAudioStream_getFramesPerBurst(Flujo *s) { return s->dir < 0 ? 0 : 192; }
API int AAudioStream_setBufferSizeInFrames(Flujo *s, int n) { return s->dir < 0 ? 0 : n; }
API const char *AAudio_convertResultToText(int r) { return r ? "AAUDIO_ERROR" : "AAUDIO_OK"; }

/* Una llamada del «hilo de audio» del sistema, con un búfer del tamaño exacto. */
API int falso_aaudio_bloque(int cuadros)
{
    pthread_mutex_lock(&retrollamada);
    if (!abierto) { pthread_mutex_unlock(&retrollamada); return -1; }
    Guarda g = guarda_nueva((size_t)cuadros * (size_t)abierto->canales * (abierto->formato == 1 ? 2 : 4));
    int r = abierto->datos(abierto, abierto->u, g.p, cuadros);
    guarda_fin(&g);
    pthread_mutex_unlock(&retrollamada);
    return r;
}
API void falso_aaudio_error(int codigo) 
{
    pthread_mutex_lock(&retrollamada);
    if (abierto) abierto->error(abierto, abierto->u, codigo);
    pthread_mutex_unlock(&retrollamada);
}

/* ------------------------------------------------------------ Control */
API void falso_inicio(const uint8_t *d, int n)
{
    guion_n = (size_t)n < sizeof copia ? (size_t)n : sizeof copia;
    if (guion_n) memcpy(copia, d, guion_n);
    guion = copia; guion_i = 0;
    n_vuelo = usb_ido = 0; usb_pos = 0;
    formatos = codecs = constructores = flujos = 0; abierto = NULL;
}
API int falso_consumidos(void) { return (int)guion_i; }

/* Al terminar no debe quedar nada: ni objetos sin liberar ni URB con el núcleo. */
API void falso_fin(void)
{
    guarda_fin(&del_llamante);
    if (formatos) fallo("AMediaFormat sin liberar");
    if (codecs) fallo("AMediaCodec sin liberar");
    if (constructores) fallo("AAudioStreamBuilder sin liberar");
    if (flujos) fallo("AAudioStream sin cerrar");
    /* El núcleo solo escribe en los búferes cuando alguien recoge el URB, y tras una desconexión ya no se recoge nada. */
    if (n_vuelo && !usb_ido) for (int i = 0; i < n_vuelo; i++) *(volatile uint8_t *)vuelo[i]->buffer = 0; /* Si C# ya liberó la memoria, ASan lo caza aquí. */
}

/* Controles positivos: errores a propósito para demostrar que cada vigilancia funciona. */
API int falso_control(int cual, uint8_t *p, int n)
{
    switch (cual)
    {
        case 0: return p[n];                                        /* ASan: leer un byte pasado el bloque que reservó C#. */
        case 1: return p[0];                                        /* ASan: leer un bloque que C# ya liberó. */
        case 2: return *(int *)(p + 1);                              /* UBSan: puntero mal alineado. */
        case 3: { volatile int x = 0x7FFFFFFF; return x + n; }      /* UBSan: desbordamiento con signo. */
        default: return 0;
    }
}
