// SPDX-License-Identifier: GPL-2.0-or-later
#include "platform/win32/memory_watch.h"

#include <algorithm>
#include <cstdio>
#include <cstdlib>
#include <thread>
#include <unordered_map>
#include <utility>
#include <vector>

#define NOMINMAX
#include <windows.h>
#include <psapi.h>

#include "shim/bb_env.h"

namespace MemoryWatch {
std::string HeapSummary() {
    using u64 = unsigned long long;
    struct Blocks {
        u64 size, count;
        unsigned char last[32];
    };
    // Filled under the heap's lock: no allocation from that heap meanwhile but this thread's own,
    // which the lock lets through.
    std::unordered_map<u64, Blocks> sizes;
    sizes.reserve(1 << 16);
    HANDLE heaps[64];
    const DWORD n = std::min<DWORD>(GetProcessHeaps(64, heaps), 64);
    for (DWORD i = 0; i < n; ++i) {
        PROCESS_HEAP_ENTRY e{};
        if (!HeapLock(heaps[i])) {
            continue;
        }
        while (HeapWalk(heaps[i], &e)) {
            if (e.wFlags & PROCESS_HEAP_ENTRY_BUSY) {
                Blocks& b = sizes[e.cbData];
                b.size = e.cbData;
                ++b.count;
                if (e.cbData >= sizeof b.last) {
                    std::copy_n(static_cast<const unsigned char*>(e.lpData), sizeof b.last, b.last);
                }
            }
        }
        HeapUnlock(heaps[i]);
    }
    std::vector<Blocks> order;
    for (const auto& [size, blocks] : sizes) {
        order.push_back(blocks);
    }
    std::sort(order.begin(), order.end(),
              [](const Blocks& a, const Blocks& b) { return a.size * a.count > b.size * b.count; });
    std::string out;
    for (std::size_t i = 0; i < order.size() && i < 24; ++i) {
        char text[192];
        int at = std::snprintf(text, sizeof text, "\n  + size %llu x %llu = %.1f MiB, last:", order[i].size,
                               order[i].count, double(order[i].size * order[i].count) / 1048576.0);
        for (const unsigned char c : order[i].last) {
            at += std::snprintf(text + at, sizeof text - at, " %02x", c);
        }
        out += text;
    }
    return out;
}

void Start() {
    const char* const env = bb_env("BB_MEMORY_WATCH");
    const unsigned long long limit = env ? std::strtoull(env, nullptr, 10) : 0;
    if (!limit) {
        return;
    }
    std::thread([limit] {
        for (bool told = false;;) {
            Sleep(10000);
            PROCESS_MEMORY_COUNTERS_EX now{};
            GetProcessMemoryInfo(GetCurrentProcess(), reinterpret_cast<PROCESS_MEMORY_COUNTERS*>(&now), sizeof now);
            const unsigned long long mib = now.PrivateUsage >> 20;
            std::printf("Memory: %llu MiB private\n", mib);
            if (mib > limit && !std::exchange(told, true)) {
                std::printf("Memory: past %llu MiB, the heaps:%s\n", limit, HeapSummary().c_str());
            }
            std::fflush(stdout);
        }
    }).detach();
}
} // namespace MemoryWatch
