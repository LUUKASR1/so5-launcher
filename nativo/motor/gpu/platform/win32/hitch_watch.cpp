// SPDX-FileCopyrightText: Copyright 2026 bbport contributors
// SPDX-License-Identifier: GPL-2.0-or-later
// BB_HITCH_WATCH=N: a thread that looks every 10 ms at the time since the last flip; past N ms it
// takes every thread's instruction address, CPU time and the code addresses on its stack, and
// again 60 ms later (what ran in between). Threads are only suspended for the copy.

#include <windows.h>
#include <psapi.h>
#include <tlhelp32.h>

#include <atomic>
#include <cstdio>
#include <cstdlib>
#include <string>
#include <thread>
#include <unordered_map>
#include <vector>

#include "platform/win32/hitch_watch.h"
#include "shim/bb_env.h"

namespace HitchWatch {
namespace {
std::atomic<unsigned long long> last_flip_ms{0};

struct Range {
    DWORD64 lo, hi;
};
Range exe_text{};

struct Sample {
    CONTEXT context{};
    std::vector<DWORD64> stack;
    unsigned long long cpu = 0; ///< 100 ns
    bool ok = false;
};

unsigned long long CpuTime(HANDLE thread) {
    FILETIME made, ended, kernel, user;
    if (!GetThreadTimes(thread, &made, &ended, &kernel, &user)) {
        return 0;
    }
    return ((unsigned long long)(kernel.dwHighDateTime) << 32 | kernel.dwLowDateTime) +
           ((unsigned long long)(user.dwHighDateTime) << 32 | user.dwLowDateTime);
}

void Take(HANDLE thread, Sample& s) {
    s.stack.assign(768, 0);
    s.context = {};
    s.context.ContextFlags = CONTEXT_CONTROL;
    if (SuspendThread(thread) == DWORD(-1)) {
        return;
    }
    s.ok = GetThreadContext(thread, &s.context);
    if (s.ok) {
        // Smaller pieces: the stack may end before the whole copy.
        for (std::size_t i = 0; i < s.stack.size(); i += 64) {
            SIZE_T n = 0;
            if (!ReadProcessMemory(GetCurrentProcess(),
                                   reinterpret_cast<const void*>(s.context.Rsp + i * 8),
                                   &s.stack[i], 64 * 8, &n)) {
                break;
            }
        }
    }
    ResumeThread(thread);
    s.cpu = CpuTime(thread);
}

/// exe+offset, module+offset, or guest+offset for code of the game's image (private memory).
bool Name(DWORD64 address, char* out, std::size_t size, bool code_only) {
    if (address >= exe_text.lo && address < exe_text.hi) {
        const auto base = reinterpret_cast<DWORD64>(GetModuleHandleW(nullptr));
        std::snprintf(out, size, "exe+0x%llx", address - base);
        return true;
    }
    MEMORY_BASIC_INFORMATION mbi{};
    if (address < 0x10000 || !VirtualQuery(reinterpret_cast<void*>(address), &mbi, sizeof(mbi)) ||
        mbi.State != MEM_COMMIT ||
        !(mbi.Protect & (PAGE_EXECUTE | PAGE_EXECUTE_READ | PAGE_EXECUTE_READWRITE))) {
        return false;
    }
    if (mbi.Type == MEM_IMAGE) {
        if (code_only) {
            return false; // system modules: too many on every stack
        }
        char path[MAX_PATH] = "?";
        GetModuleFileNameA(static_cast<HMODULE>(mbi.AllocationBase), path, sizeof(path));
        const char* name = std::strrchr(path, '\\');
        std::snprintf(out, size, "%s+0x%llx", name ? name + 1 : path,
                      address - reinterpret_cast<DWORD64>(mbi.AllocationBase));
        return true;
    }
    std::snprintf(out, size, "jogo:0x%llx(+0x%llx)", address,
                  address - reinterpret_cast<DWORD64>(mbi.AllocationBase));
    return true;
}

void Report(unsigned long long waited) {
    struct Entry {
        DWORD id;
        HANDLE handle;
        Sample first, second;
    };
    std::vector<Entry> threads;
    const HANDLE snapshot = CreateToolhelp32Snapshot(TH32CS_SNAPTHREAD, 0);
    THREADENTRY32 entry{.dwSize = sizeof(entry)};
    for (BOOL more = Thread32First(snapshot, &entry); more; more = Thread32Next(snapshot, &entry)) {
        if (entry.th32OwnerProcessID != GetCurrentProcessId() ||
            entry.th32ThreadID == GetCurrentThreadId()) {
            continue;
        }
        if (const HANDLE h = OpenThread(THREAD_SUSPEND_RESUME | THREAD_GET_CONTEXT |
                                            THREAD_QUERY_INFORMATION,
                                        FALSE, entry.th32ThreadID)) {
            threads.push_back({entry.th32ThreadID, h, {}, {}});
        }
    }
    CloseHandle(snapshot);
    for (auto& t : threads) {
        Take(t.handle, t.first);
    }
    Sleep(60);
    for (auto& t : threads) {
        Take(t.handle, t.second);
    }
    std::string out;
    char text[400];
    std::snprintf(text, sizeof(text), "Hitch: no flip for %llu ms; %zu threads\n", waited,
                  threads.size());
    out += text;
    for (auto& t : threads) {
        PWSTR wide = nullptr;
        char name[80] = "";
        if (SUCCEEDED(GetThreadDescription(t.handle, &wide)) && wide) {
            WideCharToMultiByte(CP_UTF8, 0, wide, -1, name, sizeof(name) - 1, nullptr, nullptr);
            LocalFree(wide);
        }
        const double ms = double(t.second.cpu - t.first.cpu) / 1e4;
        // Two samples at the same place and no CPU time: it waits there.
        std::snprintf(text, sizeof(text), "  %lu '%s' %.0f ms of CPU in 60:", t.id, name, ms);
        out += text;
        for (const Sample* s : {&t.first, &t.second}) {
            if (!s->ok || (s == &t.second && t.first.context.Rip == t.second.context.Rip &&
                           t.first.context.Rsp == t.second.context.Rsp)) {
                continue;
            }
            char where[340];
            out += s == &t.second ? "\n      then" : "";
            if (Name(s->context.Rip, where, sizeof(where), false)) {
                out += std::string(" ") + where;
            }
            int shown = 0;
            for (const DWORD64 value : s->stack) {
                if (shown < 12 && Name(value, where, sizeof(where), true)) {
                    out += std::string(" <") + where;
                    ++shown;
                }
            }
        }
        out += "\n";
        CloseHandle(t.handle);
    }
    std::fputs(out.c_str(), stdout);
    std::fflush(stdout);
}

void Watch(unsigned long long limit) {
    unsigned long long reported = 0;
    for (int left = 300; left > 0;) {
        Sleep(10);
        const unsigned long long last = last_flip_ms.load(std::memory_order_relaxed);
        const unsigned long long now = GetTickCount64();
        if (last != reported && now > last && now - last >= limit) {
            reported = last;
            --left;
            Report(now - last);
        }
    }
}
} // namespace

void OnFlip() {
    static const char* const limit = bb_env("BB_HITCH_WATCH");
    if (!limit || std::atoi(limit) <= 0) {
        return;
    }
    if (last_flip_ms.exchange(GetTickCount64(), std::memory_order_relaxed) == 0) {
        MODULEINFO info{};
        const HMODULE exe = GetModuleHandleW(nullptr);
        K32GetModuleInformation(GetCurrentProcess(), exe, &info, sizeof(info));
        const auto base = reinterpret_cast<DWORD64>(exe);
        exe_text = {base, base + info.SizeOfImage};
        std::thread{Watch, (unsigned long long)std::atoi(limit)}.detach();
    }
}
} // namespace HitchWatch
