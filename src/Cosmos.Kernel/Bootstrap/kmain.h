#ifndef KMAIN_H
#define KMAIN_H

#include <stdint.h>
#include "kmain_version.h"
typedef unsigned int size_t;
#define NULL (void*)0

extern void* __Modules_start[];
extern void* __Modules_end[];
extern char* __kernel_start;
extern void __managed__Startup(void);
extern int __managed__Main(int argc, char* argv[]);
extern void* RhpRegisterOsModule(void* osmodule);
extern int g_cpuFeatures;
extern int g_requiredCpuFeatures;
extern void _native_enable_simd(void);
extern uintptr_t __cosmos_get_boot_stack_top(void);
#ifdef __aarch64__
extern void _native_arm64_disable_alignment_check(void);
#endif
extern void acpi_early_init(void* rsdp_address, uint64_t hhdm_offset);
extern void* __get_limine_rsdp_address(void);
extern uint64_t __get_limine_hhdm_offset(void);
extern char* __get_limine_cmd_line(void);
extern char** __build_argv(char* input, int* argc);
extern void __cosmos_serial_init(void);
extern void __cosmos_serial_write(const char* message);
extern void __cosmos_serial_write_hex_u64(uint64_t value);
extern void __cosmos_smp_start(void);
extern uint32_t __cosmos_smp_discovered_count(void);
#endif
