// PCI interrupt routing for Cosmos OS (x64)
//
// A PCI function raises INTA# to INTD#, and only the board knows which I/O
// APIC input each of those wires reaches. The firmware says it in AML: every
// PCI root bridge, and the bridges whose slots are wired on their own, carry
// a _PRT that gives an input for a device number and a pin. This file reads
// them all once at boot into a flat table, which the kernel searches when a
// driver asks for a function's line.
//
// Runs on the boot CPU with interrupts masked, as uacpi_host.c expects.

#ifdef ARCH_X64

#include <stdint.h>
#include <stddef.h>

#include <uacpi/uacpi.h>
#include <uacpi/acpi.h>
#include <uacpi/kernel_api.h>
#include <uacpi/namespace.h>
#include <uacpi/resources.h>
#include <uacpi/utilities.h>

// Implemented in C# (Cosmos.Kernel.Core/Bridge/Export)
extern void* __cosmos_heap_alloc(size_t size);
extern void __cosmos_heap_free(void* ptr);
extern void __cosmos_serial_write(const char* message);
extern void __cosmos_serial_write_dec_u32(uint32_t value);

// acpi_wrapper.c
extern uacpi_status cosmos_acpi_bring_up(uacpi_init_level target);

// One wire of the board. Read from C#: AcpiPciRouting.cs holds the same layout.
typedef struct
{
    uint32_t gsi;
    uint16_t segment;
    uint8_t bus;
    uint8_t device;
    uint8_t pin;        // 0 for INTA# to 3 for INTD#
    uint8_t level;      // 1 for level-triggered, 0 for edge-triggered
    uint8_t active_low; // 1 for active low, 0 for active high
    uint8_t reserved;
} acpi_pci_route_t;

#define INITIAL_ROUTE_CAPACITY 128

static acpi_pci_route_t* g_routes = UACPI_NULL;
static uint32_t g_route_count = 0;
static uint32_t g_route_capacity = 0;

#define PCI_HEADER_TYPE      0x0E
#define PCI_SECONDARY_BUS    0x19
#define PCI_HEADER_LAYOUT    0x7F
#define PCI_BRIDGE_LAYOUT    1
#define PCI_MAX_DEVICE       31
#define PCI_MAX_FUNCTION     7
#define PCI_PIN_COUNT        4

typedef struct
{
    uint16_t segment;
    uint8_t bus;
} pci_bus_context;

static int add_route(const acpi_pci_route_t* route)
{
    if (g_route_count == g_route_capacity)
    {
        uint32_t capacity = g_route_capacity == 0 ? INITIAL_ROUTE_CAPACITY : g_route_capacity * 2;
        acpi_pci_route_t* grown = (acpi_pci_route_t*)__cosmos_heap_alloc(capacity * sizeof(acpi_pci_route_t));
        if (grown == UACPI_NULL)
        {
            return 0;
        }

        for (uint32_t i = 0; i < g_route_count; i++)
        {
            grown[i] = g_routes[i];
        }

        if (g_routes != UACPI_NULL)
        {
            __cosmos_heap_free(g_routes);
        }

        g_routes = grown;
        g_route_capacity = capacity;
    }

    g_routes[g_route_count++] = *route;
    return 1;
}

// Keeps the first interrupt a link device's _CRS names.
static uacpi_iteration_decision take_link_interrupt(void* user, uacpi_resource* resource)
{
    acpi_pci_route_t* route = (acpi_pci_route_t*)user;
    uint8_t triggering;
    uint8_t polarity;

    if (resource->type == UACPI_RESOURCE_TYPE_IRQ && resource->irq.num_irqs != 0)
    {
        route->gsi = resource->irq.irqs[0];
        triggering = resource->irq.triggering;
        polarity = resource->irq.polarity;
    }
    else if (resource->type == UACPI_RESOURCE_TYPE_EXTENDED_IRQ && resource->extended_irq.num_irqs != 0)
    {
        route->gsi = resource->extended_irq.irqs[0];
        triggering = resource->extended_irq.triggering;
        polarity = resource->extended_irq.polarity;
    }
    else
    {
        return UACPI_ITERATION_DECISION_CONTINUE;
    }

    route->level = triggering == UACPI_TRIGGERING_LEVEL;
    route->active_low = polarity == UACPI_POLARITY_ACTIVE_LOW;
    return UACPI_ITERATION_DECISION_BREAK;
}

// A _PRT entry may name a link device instead of an input: a router the
// firmware can program, whose _CRS says where it points now. One that is
// switched off points nowhere. It is left so (no _SRS): the functions behind
// it have no line and their drivers poll.
static int resolve_link(uacpi_namespace_node* link, acpi_pci_route_t* route)
{
    uacpi_u32 status = 0;
    if (uacpi_unlikely_error(uacpi_eval_sta(link, &status)) || (status & ACPI_STA_RESULT_DEVICE_ENABLED) == 0)
    {
        return 0;
    }

    // An input of 0 means none: that one is the timer's.
    route->gsi = 0;
    uacpi_status ret = uacpi_for_each_device_resource(link, "_CRS", take_link_interrupt, route);
    return !uacpi_unlikely_error(ret) && route->gsi != 0;
}

static void read_routing_table(uacpi_namespace_node* bridge, const pci_bus_context* context)
{
    uacpi_pci_routing_table* table;
    if (uacpi_get_pci_routing_table(bridge, &table) != UACPI_STATUS_OK)
    {
        return;
    }

    for (uacpi_size i = 0; i < table->num_entries; i++)
    {
        const uacpi_pci_routing_table_entry* entry = &table->entries[i];
        uint32_t device = entry->address >> 16;
        if (device > PCI_MAX_DEVICE || entry->pin >= PCI_PIN_COUNT)
        {
            continue;
        }

        // PCI's own wiring, unless a link device says otherwise.
        acpi_pci_route_t route = {
            .gsi = entry->index,
            .segment = context->segment,
            .bus = context->bus,
            .device = (uint8_t)device,
            .pin = entry->pin,
            .level = 1,
            .active_low = 1,
        };

        if (entry->source != UACPI_NULL && !resolve_link(entry->source, &route))
        {
            continue;
        }

        if (!add_route(&route))
        {
            break;
        }
    }

    uacpi_free_pci_routing_table(table);
}

// The bus behind a bridge, from its configuration header; 0 when the function
// is not a PCI-to-PCI bridge or the firmware gave it no bus.
static uint8_t secondary_bus_of(const pci_bus_context* context, uint8_t device, uint8_t function)
{
    uacpi_pci_address address = {
        .segment = context->segment,
        .bus = context->bus,
        .device = device,
        .function = function,
    };

    uacpi_handle handle;
    if (uacpi_kernel_pci_device_open(address, &handle) != UACPI_STATUS_OK)
    {
        return 0;
    }

    uacpi_u8 header = 0xFF;
    uacpi_u8 secondary = 0;
    uacpi_kernel_pci_read8(handle, PCI_HEADER_TYPE, &header);
    if (header != 0xFF && (header & PCI_HEADER_LAYOUT) == PCI_BRIDGE_LAYOUT)
    {
        uacpi_kernel_pci_read8(handle, PCI_SECONDARY_BUS, &secondary);
    }

    uacpi_kernel_pci_device_close(handle);
    return secondary;
}

static void read_bus(uacpi_namespace_node* bridge, const pci_bus_context* context);

static uacpi_iteration_decision visit_bridge(void* user, uacpi_namespace_node* node, uacpi_u32 depth)
{
    const pci_bus_context* context = (const pci_bus_context*)user;
    (void)depth;

    uacpi_u64 address;
    if (uacpi_unlikely_error(uacpi_eval_adr(node, &address)))
    {
        return UACPI_ITERATION_DECISION_CONTINUE;
    }

    uint32_t device = (uint32_t)(address >> 16) & 0xFFFF;
    uint32_t function = (uint32_t)address & 0xFFFF;
    if (device > PCI_MAX_DEVICE || function > PCI_MAX_FUNCTION)
    {
        return UACPI_ITERATION_DECISION_CONTINUE;
    }

    // Bus numbers grow away from the root, which also bounds the recursion.
    uint8_t secondary = secondary_bus_of(context, (uint8_t)device, (uint8_t)function);
    if (secondary > context->bus)
    {
        pci_bus_context behind = { .segment = context->segment, .bus = secondary };
        read_bus(node, &behind);
    }

    return UACPI_ITERATION_DECISION_CONTINUE;
}

// The _PRT of the bridge that leads to a bus, then those of the bridges on it.
static void read_bus(uacpi_namespace_node* bridge, const pci_bus_context* context)
{
    read_routing_table(bridge, context);
    uacpi_namespace_for_each_child(
        bridge, visit_bridge, UACPI_NULL, UACPI_OBJECT_DEVICE_BIT, 1, (void*)context);
}

static uacpi_iteration_decision visit_root(void* user, uacpi_namespace_node* node, uacpi_u32 depth)
{
    (void)user;
    (void)depth;

    // Neither object is required: segment 0 and bus 0 without them.
    uacpi_u64 segment = 0;
    uacpi_u64 bus = 0;
    uacpi_eval_simple_integer(node, "_SEG", &segment);
    uacpi_eval_simple_integer(node, "_BBN", &bus);

    pci_bus_context context = { .segment = (uint16_t)segment, .bus = (uint8_t)bus };
    read_bus(node, &context);
    return UACPI_ITERATION_DECISION_CONTINUE;
}

// Brings the interpreter up, tells the firmware the I/O APICs are in use, which
// decides what its _PRTs answer, and reads them. Returns the number of routes
// and points out_routes at them, or -1 when the namespace did not load.
int cosmos_acpi_load_pci_routes(const acpi_pci_route_t** out_routes)
{
    *out_routes = UACPI_NULL;
    if (uacpi_unlikely_error(cosmos_acpi_bring_up(UACPI_INIT_LEVEL_NAMESPACE_INITIALIZED)))
    {
        return -1;
    }

    uacpi_status ret = uacpi_set_interrupt_model(UACPI_INTERRUPT_MODEL_IOAPIC);
    if (uacpi_unlikely_error(ret))
    {
        // The _PRTs would describe the 8259's inputs, which the kernel masks.
        __cosmos_serial_write("[ACPI] _PIC failed: ");
        __cosmos_serial_write(uacpi_status_to_string(ret));
        __cosmos_serial_write("\n");
        return -1;
    }

    static const uacpi_char* const root_ids[] = { "PNP0A03", "PNP0A08", UACPI_NULL };
    g_route_count = 0;
    uacpi_find_devices_at(uacpi_namespace_root(), root_ids, visit_root, UACPI_NULL);

    __cosmos_serial_write("[ACPI] PCI interrupt routes: ");
    __cosmos_serial_write_dec_u32(g_route_count);
    __cosmos_serial_write("\n");

    *out_routes = g_routes;
    return (int)g_route_count;
}

#endif // ARCH_X64
