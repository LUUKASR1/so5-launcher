// SPDX-License-Identifier: GPL-2.0-or-later
#include "platform/win32/quarantine.h"

#include <algorithm>
#include <atomic>
#include <cstdint>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <set>
#include <utility>
#include <vector>
#include <windows.h>
#include <psapi.h>


namespace Quarantine {
namespace {
constexpr unsigned char Mark = 0xDB;
constexpr std::size_t MaxBlocks = 24u << 20, MaxBytes = 8ull << 30, MaxBlock = 16u << 20;
struct Block {
    unsigned char* bytes;
    std::size_t size;
    unsigned char* copy; ///< BB_QUARANTINE=2: what it held, left as it was
    void* stack[13];
};
static_assert(sizeof(Block) == 128);
bool keep_contents = false, small_alone = false;
std::atomic<int> state{0}; // 0 unknown, 1 on, 2 off
std::atomic<Block*> blocks{nullptr};
std::atomic<std::size_t> count{0}, total{0};

template <typename Stack>
void PrintStack(const Stack& stack) {
    for (void* pc : stack) {
        HMODULE module{};
        char path[MAX_PATH]{};
        if (pc && GetModuleHandleExA(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT,
                                     static_cast<LPCSTR>(pc), &module)) {
            GetModuleFileNameA(module, path, sizeof path);
            const char* const slash = std::strrchr(path, '\\');
            std::printf(" %s+0x%llx", slash ? slash + 1 : path,
                        static_cast<unsigned long long>(static_cast<char*>(pc) - reinterpret_cast<char*>(module)));
        }
    }
}

/// A kept block is never handed out again: the same address twice was freed twice.
int FreedTwice(const Block* all, std::size_t size) {
    std::vector<std::pair<const unsigned char*, unsigned>> order;
    order.reserve(size);
    for (std::size_t i = 0; i < size; ++i) {
        if (all[i].bytes) {
            order.emplace_back(all[i].bytes, unsigned(i));
        }
    }
    std::sort(order.begin(), order.end());
    int found = 0;
    for (std::size_t i = 1; i < order.size(); ++i) {
        if (order[i].first == order[i - 1].first && ++found <= 20) {
            std::printf("Quarantine: block %p of %zu bytes freed twice; first by", static_cast<const void*>(order[i].first),
                        all[order[i].second].size);
            PrintStack(all[order[i - 1].second].stack);
            std::printf("; then by");
            PrintStack(all[order[i].second].stack);
            std::printf("\n");
        }
    }
    return found;
}

bool On() {
    const int now = state.load(std::memory_order_acquire);
    if (now) {
        return now == 1;
    }
    char value[4];
    if (GetEnvironmentVariableA("BB_QUARANTINE", value, sizeof value) == 0) {
        state = 2;
        return false;
    }
    keep_contents = value[0] == '2';
    small_alone = value[0] == '3';
    auto* const made = static_cast<Block*>(VirtualAlloc(nullptr, MaxBlocks * sizeof(Block), MEM_RESERVE, PAGE_READWRITE));
    Block* none = nullptr;
    blocks.compare_exchange_strong(none, made);
    state.store(1, std::memory_order_release);
    return true;
}
} // namespace

using FreeFn = BOOL(WINAPI*)(HANDLE, DWORD, void*);
using ReAllocFn = void*(WINAPI*)(HANDLE, DWORD, void*, SIZE_T);
using AllocFn = void*(WINAPI*)(HANDLE, DWORD, SIZE_T);
using SizeFn = SIZE_T(WINAPI*)(HANDLE, DWORD, const void*);
AllocFn real_alloc = nullptr;
SizeFn real_size = nullptr;
FreeFn real_free = nullptr;
ReAllocFn real_realloc = nullptr;

// BB_QUARANTINE=3: every block of up to 16 bytes at the end of a page of its own, taken away when it
// is freed: whoever touches it later faults there and then (the fault's report says whose it was).
constexpr std::size_t SmallMax = 16, SmallPages = 24u << 20;
struct Small {
    void* made[10];
    void* freed[10];
    std::size_t size;
    std::uint64_t pad[11];
};
static_assert(sizeof(Small) == 256);
unsigned char* small_base = nullptr;
Small* small_info = nullptr;
std::atomic<std::size_t> small_count{0};

bool IsSmall(const void* block) {
    return small_base && block >= small_base && block < small_base + SmallPages * 4096;
}
std::size_t SmallIndex(const void* block) {
    return std::size_t(static_cast<const unsigned char*>(block) - small_base) / 4096;
}
void* SmallMake(std::size_t size) {
    const std::size_t at = small_count.fetch_add(1);
    if (at >= SmallPages) {
        return nullptr;
    }
    unsigned char* const page = small_base + at * 4096;
    if (!VirtualAlloc(page, 4096, MEM_COMMIT, PAGE_READWRITE) ||
        !VirtualAlloc(small_info + at, sizeof(Small), MEM_COMMIT, PAGE_READWRITE)) {
        return nullptr;
    }
    small_info[at].size = size;
    RtlCaptureStackBackTrace(2, 10, small_info[at].made, nullptr);
    return page + 4096 - 16;
}
void SmallFree(void* block) {
    const std::size_t at = SmallIndex(block);
    if (small_info[at].freed[0]) {
        std::printf("Quarantine: small block %p freed twice\n", block);
        return;
    }
    RtlCaptureStackBackTrace(2, 10, small_info[at].freed, nullptr);
    VirtualFree(small_base + at * 4096, 4096, MEM_DECOMMIT);
}

bool Keep(void* block) {
    if (!block || !On()) {
        return false;
    }
    const std::size_t size = HeapSize(GetProcessHeap(), 0, block);
    if (size == 0 || size > MaxBlock || size == std::size_t(-1) || total.fetch_add(size) + size > MaxBytes) {
        return false;
    }
    const std::size_t at = count.fetch_add(1);
    if (at >= MaxBlocks) {
        return false;
    }
    Block& slot = blocks.load()[at];
    VirtualAlloc(&slot, sizeof(Block), MEM_COMMIT, PAGE_READWRITE);
    if (keep_contents) {
        // In one go from a large reservation: nothing here may use the heap it watches.
        static unsigned char* const copies = static_cast<unsigned char*>(VirtualAlloc(nullptr, MaxBytes, MEM_RESERVE, PAGE_READWRITE));
        static std::atomic<std::size_t> used{0};
        const std::size_t from = used.fetch_add((size + 15) & ~std::size_t(15));
        if (from + size <= MaxBytes && VirtualAlloc(copies + from, size, MEM_COMMIT, PAGE_READWRITE)) {
            slot.copy = copies + from;
            std::memcpy(slot.copy, block, size);
        }
    } else {
        std::memset(block, Mark, size);
    }
    RtlCaptureStackBackTrace(2, 13, slot.stack, nullptr);
    slot.size = size;
    std::atomic_ref{slot.bytes}.store(static_cast<unsigned char*>(block), std::memory_order_release);
    return true;
}

void Describe(const void* address) {
    if (!IsSmall(address)) {
        return;
    }
    const Small& info = small_info[SmallIndex(address)];
    std::printf("Quarantine: fault at %p, a block of %zu bytes; made by", address, info.size);
    PrintStack(info.made);
    std::printf("; freed by");
    PrintStack(info.freed);
    std::printf("\n");
    std::fflush(stdout);
}

void Check() {
    if (!On()) {
        return;
    }
    if (small_alone) {
        char value[4];
        std::printf("Quarantine: %zu small blocks on pages of their own\n", small_count.load());
        std::fflush(stdout);
        if (GetEnvironmentVariableA("BB_QUARANTINE_BREAK", value, sizeof value)) {
            auto* const block = static_cast<volatile unsigned char*>(HeapAlloc(GetProcessHeap(), 0, 8));
            HeapFree(GetProcessHeap(), 0, const_cast<unsigned char*>(block));
            block[1] = 1;
        }
        return;
    }
    static std::atomic_bool once{false};
    if (once.exchange(true)) {
        return;
    }
    // Twice: at the first frame, and a second and a half later.
    CloseHandle(CreateThread(nullptr, 0, [](void*) -> DWORD {
        int found = 0;
        char value[4];
        if (GetEnvironmentVariableA("BB_QUARANTINE_BREAK", value, sizeof value)) { // a defect made on purpose
            void* const block = HeapAlloc(GetProcessHeap(), 0, 200);
            HeapFree(GetProcessHeap(), 0, block);
            static_cast<volatile unsigned char*>(block)[40] = 32;
            void* const twice = HeapAlloc(GetProcessHeap(), 0, 300);
            HeapFree(GetProcessHeap(), 0, twice);
            HeapFree(GetProcessHeap(), 0, twice);
        }
        for (int pass = 0; pass < 2; ++pass) {
            const std::size_t blocks_now = count.load() < MaxBlocks ? count.load() : MaxBlocks;
            for (std::size_t i = 0; i < blocks_now && found < 40; ++i) {
                Block* const all = blocks.load();
                if (i % (4096 / sizeof(Block)) == 0) { // a page another thread is about to commit
                    VirtualAlloc(all + i, sizeof(Block), MEM_COMMIT, PAGE_READWRITE);
                }
                unsigned char* const bytes = std::atomic_ref{all[i].bytes}.load(std::memory_order_acquire);
                const unsigned char* const was = all[i].copy;
                if (!bytes || (keep_contents ? !was || std::memcmp(bytes, was, all[i].size) == 0
                                             : bytes[0] == Mark && std::memcmp(bytes, bytes + 1, all[i].size - 1) == 0)) {
                    continue;
                }
                ++found;
                std::size_t first = 0, last = all[i].size - 1;
                while (bytes[first] == (was ? was[first] : Mark)) ++first;
                while (bytes[last] == (was ? was[last] : Mark)) --last;
                std::printf("Quarantine: pass %d, freed block %p of %zu bytes written at +%zu..+%zu:", pass, static_cast<void*>(bytes),
                            all[i].size, first, last);
                for (std::size_t k = first; k <= last && k < first + 64; ++k) {
                    std::printf("%s%02x", (k - first) % 8 ? "" : " ", bytes[k]);
                }
                if (was) {
                    std::printf("; before:");
                    for (std::size_t k = first; k <= last && k < first + 64; ++k) {
                        std::printf("%s%02x", (k - first) % 8 ? "" : " ", was[k]);
                    }
                }
                std::printf("; freed by");
                PrintStack(all[i].stack);
                std::printf("\n");
                if (was) {
                    std::memcpy(all[i].copy, bytes, all[i].size);
                } else {
                    std::memset(bytes, Mark, all[i].size);
                }
            }
            if (pass == 1) {
                const int twice = FreedTwice(blocks.load(), blocks_now);
                std::printf("Quarantine: %d blocks freed twice\n", twice);
            }
            if (pass == 0) {
                Sleep(1500);
            }
        }
        std::printf("Quarantine: %zu blocks, %zu MiB kept, %d written after they were freed\n", count.load(), total.load() >> 20, found);
        std::fflush(stdout);
        state = 2;
        return 0;
    }, nullptr, 0, nullptr));
}

namespace {
void* WINAPI AllocHook(HANDLE heap, DWORD flags, SIZE_T size) {
    if (size <= SmallMax && heap == GetProcessHeap()) {
        if (void* const made = SmallMake(size)) {
            return made;
        }
    }
    return real_alloc(heap, flags, size);
}

SIZE_T WINAPI SizeHook(HANDLE heap, DWORD flags, const void* block) {
    return IsSmall(block) ? small_info[SmallIndex(block)].size : real_size(heap, flags, block);
}

BOOL WINAPI FreeHook(HANDLE heap, DWORD flags, void* block) {
    if (IsSmall(block)) {
        SmallFree(block);
        return TRUE;
    }
    if (small_alone) {
        return real_free(heap, flags, block);
    }
    if (heap == GetProcessHeap() && Keep(block)) {
        return TRUE;
    }
    return real_free(heap, flags, block);
}

void* WINAPI ReAllocHook(HANDLE heap, DWORD flags, void* block, SIZE_T size) {
    if (IsSmall(block)) {
        const std::size_t before = small_info[SmallIndex(block)].size;
        if (size <= SmallMax) {
            small_info[SmallIndex(block)].size = size;
            return block;
        }
        if (flags & HEAP_REALLOC_IN_PLACE_ONLY) {
            return nullptr;
        }
        void* const made = real_alloc(heap, flags, size);
        if (made) {
            std::memcpy(made, block, before < size ? before : size);
            SmallFree(block);
        }
        return made;
    }
    if (small_alone) {
        return real_realloc(heap, flags, block, size);
    }
    if (heap != GetProcessHeap() || !block || (flags & HEAP_REALLOC_IN_PLACE_ONLY) || !On()) {
        return real_realloc(heap, flags, block, size);
    }
    const SIZE_T before = HeapSize(heap, 0, block);
    void* const made = HeapAlloc(heap, flags & ~HEAP_GENERATE_EXCEPTIONS, size);
    if (!made || before == SIZE_T(-1)) {
        return made;
    }
    std::memcpy(made, block, before < size ? before : size);
    if (!Keep(block)) {
        real_free(heap, 0, block);
    }
    return made;
}

/// Every module's import of HeapFree and HeapReAlloc (the C runtimes' free and delete end there).
void Patch(HMODULE module, const std::set<void*>& frees, const std::set<void*>& reallocs,
           const std::set<void*>& allocs, const std::set<void*>& sizes) {
    auto* const base = reinterpret_cast<unsigned char*>(module);
    const auto* const nt = reinterpret_cast<const IMAGE_NT_HEADERS*>(base + reinterpret_cast<const IMAGE_DOS_HEADER*>(base)->e_lfanew);
    const auto& table = nt->OptionalHeader.DataDirectory[IMAGE_DIRECTORY_ENTRY_IAT];
    // Small blocks alone: only the C runtime's (malloc, new). Windows' own modules give some of
    // theirs back inside ntdll, which knows nothing of these pages.
    if (small_alone && module != GetModuleHandleA("ucrtbase.dll")) {
        return;
    }
    for (DWORD at = 0; at + 8 <= table.Size; at += 8) {
        auto* const slot = reinterpret_cast<void**>(base + table.VirtualAddress + at);
        void* const hook = frees.contains(*slot)      ? reinterpret_cast<void*>(FreeHook)
                           : reallocs.contains(*slot) ? reinterpret_cast<void*>(ReAllocHook)
                           : small_alone && allocs.contains(*slot) ? reinterpret_cast<void*>(AllocHook)
                           : small_alone && sizes.contains(*slot) ? reinterpret_cast<void*>(SizeHook)
                                                      : nullptr;
        DWORD old;
        if (hook && VirtualProtect(slot, 8, PAGE_READWRITE, &old)) {
            // The loader may make it read-only again meanwhile: this fails then, a store would fault.
            WriteProcessMemory(GetCurrentProcess(), slot, &hook, 8, nullptr);
            VirtualProtect(slot, 8, old, &old);
        }
    }
}

const bool installed = [] {
    if (!On()) {
        return false;
    }
    static std::set<void*> frees, reallocs, allocs, sizes;
    for (const char* const name : {"kernel32.dll", "kernelbase.dll"}) {
        frees.insert(reinterpret_cast<void*>(GetProcAddress(GetModuleHandleA(name), "HeapFree")));
        reallocs.insert(reinterpret_cast<void*>(GetProcAddress(GetModuleHandleA(name), "HeapReAlloc")));
        allocs.insert(reinterpret_cast<void*>(GetProcAddress(GetModuleHandleA(name), "HeapAlloc")));
        sizes.insert(reinterpret_cast<void*>(GetProcAddress(GetModuleHandleA(name), "HeapSize")));
    }
    real_free = reinterpret_cast<FreeFn>(GetProcAddress(GetModuleHandleA("ntdll.dll"), "RtlFreeHeap"));
    real_realloc = reinterpret_cast<ReAllocFn>(GetProcAddress(GetModuleHandleA("ntdll.dll"), "RtlReAllocateHeap"));
    real_alloc = reinterpret_cast<AllocFn>(GetProcAddress(GetModuleHandleA("ntdll.dll"), "RtlAllocateHeap"));
    real_size = reinterpret_cast<SizeFn>(GetProcAddress(GetModuleHandleA("ntdll.dll"), "RtlSizeHeap"));
    allocs.insert(reinterpret_cast<void*>(real_alloc));
    sizes.insert(reinterpret_cast<void*>(real_size));
    if (small_alone) {
        // Above the game's own range (it ends at 0x10000000000).
        small_info = static_cast<Small*>(VirtualAlloc(reinterpret_cast<void*>(0x300000000000ull), SmallPages * sizeof(Small), MEM_RESERVE, PAGE_READWRITE));
        small_base = static_cast<unsigned char*>(VirtualAlloc(reinterpret_cast<void*>(0x310000000000ull), SmallPages * 4096, MEM_RESERVE, PAGE_READWRITE));
    }
    frees.insert(reinterpret_cast<void*>(real_free));
    reallocs.insert(reinterpret_cast<void*>(real_realloc));
    static std::set<HMODULE> done;
    static const auto all = [] {
        HMODULE modules[1024];
        DWORD bytes = 0;
        EnumProcessModules(GetCurrentProcess(), modules, sizeof modules, &bytes);
        for (DWORD i = 0; i < bytes / sizeof(HMODULE) && i < 1024; ++i) {
            if (done.insert(modules[i]).second) {
                HMODULE held{}; // not unloaded while its imports are written
                if (GetModuleHandleExA(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS, reinterpret_cast<LPCSTR>(modules[i]), &held)) {
                    Patch(modules[i], frees, reallocs, allocs, sizes);
                    FreeLibrary(held);
                }
            }
        }
    };
    all();
    CloseHandle(CreateThread(nullptr, 0, [](void*) -> DWORD {
        while (state == 1) { // the modules loaded later: the driver, SDL's
            all();
            Sleep(10);
        }
        return 0;
    }, nullptr, 0, nullptr));
    return true;
}();
} // namespace
} // namespace Quarantine
