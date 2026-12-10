#include <stdint.h>

/*
 * First-stage x86-64 application-processor execution.
 *
 * APs execute only freestanding native code. Running CoreLib, managed
 * delegates, GC or the scheduler on them is NOT safe until each CPU has its
 * own runtime thread state, interrupt/TLS setup and GC rendezvous support.
 * This module proves real AP execution by dispatching independent work and
 * publishing an atomic result from each AP. It does not claim managed SMP.
 */

#define COSMOS_SMP_MAX_CPUS 64u
#define COSMOS_SMP_WORK_ITERATIONS 80000u

struct limine_smp_cpu {
    uint32_t processor_id;
    uint32_t lapic_id;
    uint64_t reserved;
    void (*goto_address)(struct limine_smp_cpu *);
    uint64_t extra_argument;
};
struct limine_smp_response {
    uint64_t revision;
    uint32_t flags;
    uint32_t bsp_lapic_id;
    uint64_t cpu_count;
    struct limine_smp_cpu **cpus;
};

extern struct limine_smp_response *__get_limine_smp_response(void);
extern void _native_enable_simd(void);

/* The zero-initialized fixed array requires no allocation or managed GC. */
struct cosmos_smp_cpu_status {
    uint32_t processor_id;
    uint32_t lapic_id;
    uint32_t started;
    uint32_t reserved;
    uint64_t finished_epoch;
    uint64_t digest;
};
static struct cosmos_smp_cpu_status s_cpus[COSMOS_SMP_MAX_CPUS];
static uint32_t s_discovered;
static uint32_t s_online;
static uint32_t s_started;
static uint64_t s_requested_epoch;
static uint64_t s_issued_epoch;

static void cosmos_pause(void)
{
#if defined(__x86_64__)
    __asm__ __volatile__("pause" ::: "memory");
#endif
}

static uint64_t cosmos_work(uint32_t processor, uint64_t epoch)
{
    uint64_t value = (0x9e3779b97f4a7c15ULL ^ ((uint64_t)processor << 32)) + epoch;
    for (uint32_t i = 0; i < COSMOS_SMP_WORK_ITERATIONS; i++)
    {
        value ^= value >> 12;
        value ^= value << 25;
        value ^= value >> 27;
        value += (uint64_t)i + 0x2545f4914f6cdd1dULL;
    }
    return value;
}

/* Limine transfers APs here on their separate bootloader-provided stacks. */
static void cosmos_smp_ap_entry(struct limine_smp_cpu *cpu)
{
    uint32_t index = (uint32_t)cpu->extra_argument;
    if (index >= COSMOS_SMP_MAX_CPUS)
        for (;;) { cosmos_pause(); }

    _native_enable_simd();
    __atomic_store_n(&s_cpus[index].started, 1u, __ATOMIC_RELEASE);
    __atomic_add_fetch(&s_online, 1u, __ATOMIC_ACQ_REL);

    uint64_t observed_epoch = 0;
    for (;;)
    {
        uint64_t epoch = __atomic_load_n(&s_requested_epoch, __ATOMIC_ACQUIRE);
        if (epoch != observed_epoch)
        {
            uint64_t digest = cosmos_work(s_cpus[index].processor_id, epoch);
            __atomic_store_n(&s_cpus[index].digest, digest, __ATOMIC_RELAXED);
            __atomic_store_n(&s_cpus[index].finished_epoch, epoch, __ATOMIC_RELEASE);
            observed_epoch = epoch;
        }
        else
        {
            /* Native-only first stage: no AP-local IDT or safe HALT wakeup
               exists yet. PAUSE reduces pipeline pressure but not CPU usage. */
            cosmos_pause();
        }
    }
}

void __cosmos_smp_start(void)
{
    if (__atomic_exchange_n(&s_started, 1u, __ATOMIC_ACQ_REL) != 0)
        return;

    /* The bootstrap CPU always counts as online. */
    __atomic_store_n(&s_online, 1u, __ATOMIC_RELEASE);
    __atomic_store_n(&s_discovered, 1u, __ATOMIC_RELEASE);

#if defined(__x86_64__)
    struct limine_smp_response *response = __get_limine_smp_response();
    if (response == 0 || response->cpus == 0 || response->cpu_count == 0)
        return;

    uint32_t count = response->cpu_count > COSMOS_SMP_MAX_CPUS
        ? COSMOS_SMP_MAX_CPUS : (uint32_t)response->cpu_count;
    __atomic_store_n(&s_discovered, count, __ATOMIC_RELEASE);

    /* Publish all metadata before starting the first AP: APs can run as
       soon as the goto_address pointer is set by the boot CPU. */
    for (uint32_t i = 0; i < count; i++)
    {
        struct limine_smp_cpu *cpu = response->cpus[i];
        if (cpu == 0) continue;
        s_cpus[i].processor_id = cpu->processor_id;
        s_cpus[i].lapic_id = cpu->lapic_id;
        if (cpu->lapic_id == response->bsp_lapic_id)
            __atomic_store_n(&s_cpus[i].started, 1u, __ATOMIC_RELEASE);
    }

    for (uint32_t i = 0; i < count; i++)
    {
        struct limine_smp_cpu *cpu = response->cpus[i];
        if (cpu == 0 || cpu->lapic_id == response->bsp_lapic_id)
            continue;
        cpu->extra_argument = i;
        __atomic_store_n(&cpu->goto_address, cosmos_smp_ap_entry, __ATOMIC_RELEASE);
    }
#endif
}

uint32_t __cosmos_smp_discovered_count(void)
{
    return __atomic_load_n(&s_discovered, __ATOMIC_ACQUIRE);
}
uint32_t __cosmos_smp_online_count(void)
{
    return __atomic_load_n(&s_online, __ATOMIC_ACQUIRE);
}
uint32_t __cosmos_smp_cpu_started(uint32_t index)
{
    if (index >= __cosmos_smp_discovered_count()) return 0;
    return __atomic_load_n(&s_cpus[index].started, __ATOMIC_ACQUIRE);
}
uint32_t __cosmos_smp_cpu_processor_id(uint32_t index)
{
    if (index >= __cosmos_smp_discovered_count()) return UINT32_MAX;
    return s_cpus[index].processor_id;
}
uint32_t __cosmos_smp_cpu_apic_id(uint32_t index)
{
    if (index >= __cosmos_smp_discovered_count()) return UINT32_MAX;
    return s_cpus[index].lapic_id;
}
uint64_t __cosmos_smp_begin_probe(void)
{
    uint64_t epoch = __atomic_add_fetch(&s_issued_epoch, 1u, __ATOMIC_ACQ_REL);
    __atomic_store_n(&s_requested_epoch, epoch, __ATOMIC_RELEASE);
    return epoch;
}
uint64_t __cosmos_smp_cpu_completed(uint32_t index)
{
    if (index >= __cosmos_smp_discovered_count()) return 0;
    return __atomic_load_n(&s_cpus[index].finished_epoch, __ATOMIC_ACQUIRE);
}
uint64_t __cosmos_smp_cpu_digest(uint32_t index)
{
    if (index >= __cosmos_smp_discovered_count()) return 0;
    return __atomic_load_n(&s_cpus[index].digest, __ATOMIC_ACQUIRE);
}
