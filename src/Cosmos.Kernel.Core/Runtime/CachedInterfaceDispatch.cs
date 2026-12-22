// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Runtime;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using Cosmos.Kernel.Core.Bridge;
using Cosmos.Kernel.Core.CPU;
using Cosmos.Kernel.Core.IO;
using Internal.Runtime;

namespace Cosmos.Kernel.Core.Runtime
{
#if NET11_0_OR_GREATER
    /// <summary>
    /// The two words the compiler of .NET 11 reserves for an interface or generic
    /// virtual call site (upstream <c>System.Runtime.DispatchCell</c>), zero until
    /// the first call: the type of the object the site last resolved for and the
    /// target resolved. <c>RhpInterfaceDispatch</c> jumps to <see cref="Code"/>
    /// when the object has that type. The cell of .NET 10 is
    /// <c>InterfaceDispatchCell</c>, in the build for net10.0.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct DispatchCell
    {
        public nint MethodTable;
        public nint Code;
    }
#endif

    /// <summary>
    /// An entry of the cache of resolved interface calls, as InterfaceDispatch.s
    /// lays it out: the target of a call through <see cref="Cell"/> on an object
    /// of type <see cref="Type"/>. <see cref="Sequence"/> is odd while the entry
    /// is written, and changes with every write.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct DispatchCacheEntry
    {
        public nuint Cell;
        public MethodTable* Type;
        public nuint Target;
        public nuint Sequence;
    }

    internal static unsafe partial class CachedInterfaceDispatch
    {
        /// <summary>The cache's entries: 1 &lt;&lt; CacheBits, as InterfaceDispatch.s allocates them.</summary>
        internal const int CacheBits = 12;

        /// <summary>
        /// The hash's multiplier, 2^64 over the golden ratio, which the stubs load as a 64-bit
        /// constant. A cell and a type are both in the kernel's image, so their xor is a small
        /// number, and the index is the top bits of the product: the factor has to carry the
        /// key's low bits up there. A 32-bit one does not, sign-extended as an imul immediate
        /// is: keys within 2.7 million of each other then share an entry.
        /// </summary>
        private const ulong HashMultiplier = 0x9E37_79B9_7F4A_7C15;

        /// <summary>The cache of resolved calls, once asked for; null before, and where the stub has none.</summary>
        private static DispatchCacheEntry* s_cache;

        /// <summary>Whether the platform's stub has a cache, once asked.</summary>
        private static bool s_cacheKnown;

#if NET11_0_OR_GREATER
        /// <summary>
        /// CoreLib's resolver of a dispatch cell (<c>Internal.Runtime.Dispatch.ResolveDispatch</c>,
        /// the classlib's <c>ResolveDispatch</c> function upstream): it finds the module whose
        /// interface or generic virtual cell region holds the cell and decodes the interface and
        /// slot, or the generic method, from the module's cell info, and resolves a cell the type
        /// loader made at runtime from the cell itself.
        /// </summary>
        [UnsafeAccessor(UnsafeAccessorKind.StaticMethod, Name = "ResolveDispatch")]
        private static extern IntPtr ResolveDispatch(
            [UnsafeAccessorType("Internal.Runtime.Dispatch, System.Private.CoreLib")] object? dispatch,
            object pObject,
            [UnsafeAccessorType("System.Runtime.DispatchCell*, System.Private.CoreLib")] void* pCell);
#endif

        /// <summary>
        /// Resolves an interface call the dispatch stub found in neither the cell nor the cache
        /// (<c>RhpInterfaceDispatch</c> in .NET 11, <c>RhpInitialDynamicInterfaceDispatch</c> in
        /// .NET 10), for the stub, which jumps to the target returned, and caches the target.
        /// </summary>
        [RuntimeExport("RhpCidResolve")]
        internal static IntPtr RhpCidResolve(object pObject, IntPtr pCell)
        {
            if (pObject is null)
            {
                Serial.WriteString("[CID] Null\n");
                throw new NullReferenceException("Attempted to invoke interface method on null object");
            }

            MethodTable* pInstanceType = pObject.GetMethodTable();
#if NET11_0_OR_GREATER
            IntPtr pTargetCode = ResolveDispatch(null, pObject, (void*)pCell);
            if (pTargetCode != IntPtr.Zero)
            {
                UpdateDispatchCellCache(pCell, pInstanceType, pTargetCode);
                return pTargetCode;
            }
#else
            IntPtr pTargetCode = ResolveNet10Cell(pObject, pCell);
            if (pTargetCode != IntPtr.Zero)
            {
                Remember(pCell, pInstanceType, pTargetCode);
                return pTargetCode;
            }
#endif

            Serial.WriteString("[CID] FAIL Cell=");
            Serial.WriteHex((ulong)pCell);
            Serial.WriteString("\n");
            throw new EntryPointNotFoundException("Could not find implementation for interface method");
        }

#if NET11_0_OR_GREATER
        /// <summary>
        /// The target of a generic virtual method call, for the code the compiler of .NET 11 emits
        /// at the call site, which calls it with the object and the site's dispatch cell and then
        /// calls the target.
        /// </summary>
        [RuntimeExport("RhpDispatchResolve")]
        internal static IntPtr RhpDispatchResolve(object pObject, IntPtr pCell)
        {
            if (pObject is null)
            {
                throw new NullReferenceException();
            }

            IntPtr pTargetCode = RhpSearchDispatchCellCache(pCell, pObject.GetMethodTable());
            return pTargetCode != IntPtr.Zero ? pTargetCode : RhpCidResolve(pObject, pCell);
        }
#endif

        [RuntimeExport("RhpResolveInterfaceMethod")]
        internal static IntPtr RhpResolveInterfaceMethod(object pObject, IntPtr pCell)
        {
            if (pObject is null)
            {
                // Optimizer may perform code motion on dispatch such that it occurs independent of
                // null check on "this" pointer. Allow for this case by returning back an invalid pointer.
                return IntPtr.Zero;
            }

            MethodTable* pInstanceType = pObject.GetMethodTable();

            // This method is used for the implementation of LOAD_VIRT_FUNCTION and in that case the mapping we want
            // may already be in the cache.
            IntPtr pTargetCode = RhpSearchDispatchCellCache(pCell, pInstanceType);
            if (pTargetCode == IntPtr.Zero)
            {
                // Otherwise call the version of this method that knows how to resolve the method manually.
                pTargetCode = RhpCidResolve(pObject, pCell);
            }

            return pTargetCode;
        }

#if NET11_0_OR_GREATER
        /// <summary>
        /// Upstream hands the runtime CoreLib's cache of resolved calls here (.NET 11), for its
        /// dispatch stub to probe. The stubs of Cosmos probe the cache of InterfaceDispatch.s instead, which
        /// <see cref="Remember"/> fills, so CoreLib's stays empty.
        /// </summary>
        [RuntimeExport("RhpRegisterDispatchCache")]
        internal static void RhpRegisterDispatchCache(ref byte cache)
        {
        }
#endif

        [RuntimeExport("RhResolveDispatch")]
        internal static IntPtr RhResolveDispatch(object pObject, MethodTable* interfaceType, ushort slot)
        {
            return DispatchResolve.FindInterfaceMethodImplementationTarget(pObject.GetMethodTable(),
                                                                          interfaceType,
                                                                          slot,
                                                                          flags: default,
                                                                          ppGenericContext: null);
        }

        [RuntimeExport("RhResolveDispatchOnType")]
        internal static IntPtr RhResolveDispatchOnType(MethodTable* pInstanceType, MethodTable* pInterfaceType, ushort slot)
        {
            return DispatchResolve.FindInterfaceMethodImplementationTarget(pInstanceType,
                                                                          pInterfaceType,
                                                                          slot,
                                                                          flags: default,
                                                                          ppGenericContext: null);
        }

        [RuntimeExport("RhResolveStaticDispatchOnType")]
        internal static IntPtr RhResolveStaticDispatchOnType(MethodTable* pInstanceType, MethodTable* pInterfaceType, ushort slot, MethodTable** ppGenericContext)
        {
            return DispatchResolve.FindInterfaceMethodImplementationTarget(pInstanceType,
                                                                          pInterfaceType,
                                                                          slot,
                                                                          DispatchResolve.ResolveFlags.Static,
                                                                          ppGenericContext);
        }

        /// <summary>
        /// The target cached for a call through <paramref name="pCell"/> on an
        /// object of type <paramref name="pInstanceType"/>: the cell's own when it
        /// resolved for that type (.NET 11), else the cache's entry, as the dispatch
        /// stub looks it up; zero when none is.
        /// </summary>
        private static IntPtr RhpSearchDispatchCellCache(IntPtr pCell, MethodTable* pInstanceType)
        {
#if NET11_0_OR_GREATER
            // The cell's target is written before its type (UpdateDispatchCellCache), so a
            // matching type read first means the target is there.
            DispatchCell* cell = (DispatchCell*)pCell;
            if (Volatile.Read(ref cell->MethodTable) == (nint)pInstanceType)
            {
                return cell->Code;
            }
#endif

            DispatchCacheEntry* entry = EntryFor(pCell, pInstanceType);
            if (entry == null)
            {
                return IntPtr.Zero;
            }

            nuint sequence = Volatile.Read(ref entry->Sequence);
            if ((sequence & 1) != 0 || entry->Cell != (nuint)pCell || entry->Type != pInstanceType)
            {
                return IntPtr.Zero;
            }

            nuint target = entry->Target;

            // The reads of the entry are ordered before the second read of the sequence, as the
            // stubs order them (a dmb on ARM64): a volatile read orders only what follows it.
            Volatile.ReadBarrier();
            return Volatile.Read(ref entry->Sequence) == sequence ? (IntPtr)target : IntPtr.Zero;
        }

#if NET11_0_OR_GREATER
        /// <summary>
        /// Caches the target resolved for a call through <paramref name="pCell"/> on an object of
        /// type <paramref name="pInstanceType"/>: in the cell itself the first time, where the
        /// stub compares the type and jumps, and in the cache of resolved calls once the cell holds
        /// another type (the site is polymorphic).
        /// </summary>
        /// <remarks>
        /// The cell's target is claimed with a compare-exchange from zero and its type written
        /// after it, so a stub that reads the type sees the target written. A cell is never
        /// reset: its type and target stay those of the first call.
        /// </remarks>
        private static void UpdateDispatchCellCache(IntPtr pCell, MethodTable* pInstanceType, IntPtr pTargetCode)
        {
            DispatchCell* cell = (DispatchCell*)pCell;
            if (Interlocked.CompareExchange(ref cell->Code, pTargetCode, 0) == 0)
            {
                Volatile.Write(ref cell->MethodTable, (nint)pInstanceType);
            }
            else
            {
                Remember(pCell, pInstanceType, pTargetCode);
            }
        }
#endif

        /// <summary>
        /// Caches the target resolved for a call through <paramref name="cell"/>
        /// on an object of type <paramref name="type"/>, in place of whatever
        /// the entry held: the next such call jumps there from the stub, without
        /// resolving it again (which walks the type's interface and dispatch
        /// maps, and saves and restores every argument register).
        /// </summary>
        /// <remarks>
        /// A cell's target only depends on the type: the dispatch cells of the
        /// image, and the ones the type loader makes for its generic
        /// dictionaries, live as long as the kernel. The entry is a seqlock:
        /// its sequence is odd while it is written, and a stub that read part of
        /// it before or during a write sees the change and resolves the call.
        /// The writer claims the entry by moving the sequence from even to odd
        /// with a compare-exchange, so a second writer (another CPU resolving a
        /// call that hashes to the same entry) backs off instead of interleaving
        /// its stores with the first; the call it resolved is served from the
        /// return value, and the next one resolves again. Interrupts stay off
        /// meanwhile so a tick cannot leave the entry odd, unusable, for a
        /// quantum.
        /// </remarks>
        private static void Remember(IntPtr cell, MethodTable* type, IntPtr target)
        {
            DispatchCacheEntry* entry = EntryFor(cell, type);
            if (entry == null)
            {
                return;
            }

            InternalCpu.InterruptScope scope = InternalCpu.DisableInterruptsScope();
            nuint sequence = Volatile.Read(ref entry->Sequence);
            if ((sequence & 1) == 0 &&
                Interlocked.CompareExchange(ref entry->Sequence, sequence + 1, sequence) == sequence)
            {
                entry->Cell = (nuint)cell;
                entry->Type = type;
                entry->Target = (nuint)target;
                Volatile.Write(ref entry->Sequence, sequence + 2);
            }

            scope.Dispose();
        }

        /// <summary>The cache entry of <paramref name="cell"/> and <paramref name="type"/>, as the stub finds it; null without a cache.</summary>
        private static DispatchCacheEntry* EntryFor(IntPtr cell, MethodTable* type)
        {
            if (!s_cacheKnown)
            {
                s_cache = (DispatchCacheEntry*)InterfaceDispatchNative.GetInterfaceDispatchCache();
                s_cacheKnown = true;
            }

            if (s_cache == null)
            {
                return null;
            }

            ulong hash = unchecked(((ulong)(nuint)cell ^ (ulong)type) * HashMultiplier) >> (64 - CacheBits);
            return s_cache + (nint)hash;
        }
    }
}
