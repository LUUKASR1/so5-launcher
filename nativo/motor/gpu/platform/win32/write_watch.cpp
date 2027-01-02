// SPDX-License-Identifier: GPL-2.0-or-later
#include "platform/win32/write_watch.h"

#include <atomic>
#include <cstdio>
#include <cstring>
#include <set>
#include <thread>
#include <windows.h>
#include <tlhelp32.h>

namespace WriteWatch {
namespace {
std::atomic<const void*> watched{nullptr};
const char* watched_name = "";

void Where(DWORD64 pc) {
    HMODULE module{};
    char path[MAX_PATH]{};
    if (GetModuleHandleExA(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT,
                           reinterpret_cast<LPCSTR>(pc), &module)) {
        GetModuleFileNameA(module, path, sizeof path);
        const char* slash = std::strrchr(path, '\\');
        std::printf(" %s+0x%llx", slash ? slash + 1 : path, pc - reinterpret_cast<DWORD64>(module));
    } else {
        std::printf(" %llx", pc);
    }
}

LONG CALLBACK OnException(EXCEPTION_POINTERS* info) {
    if (info->ExceptionRecord->ExceptionCode != EXCEPTION_SINGLE_STEP || !(info->ContextRecord->Dr6 & 1)) {
        return EXCEPTION_CONTINUE_SEARCH;
    }
    info->ContextRecord->Dr6 = 0;
    const void* const at = watched;
    if (!at) { // stopped, this thread not disarmed yet
        return EXCEPTION_CONTINUE_EXECUTION;
    }
    std::printf("Write watch: %s at %p now %016llx, thread %lu:", watched_name, at,
                at ? *static_cast<const unsigned long long*>(at) : 0ull, GetCurrentThreadId());
    CONTEXT context = *info->ContextRecord;
    for (int i = 0; i < 24 && context.Rip; ++i) {
        Where(context.Rip);
        DWORD64 base{};
        if (auto* const entry = RtlLookupFunctionEntry(context.Rip, &base, nullptr)) {
            void* handler{};
            DWORD64 frame{};
            RtlVirtualUnwind(UNW_FLAG_NHANDLER, base, context.Rip, entry, &context, &handler, &frame, nullptr);
        } else {
            context.Rip = *reinterpret_cast<DWORD64*>(context.Rsp);
            context.Rsp += 8;
        }
    }
    std::printf("\n");
    std::fflush(stdout);
    return EXCEPTION_CONTINUE_EXECUTION;
}

void Arm(DWORD id, const void* address) {
    const HANDLE thread = OpenThread(THREAD_GET_CONTEXT | THREAD_SET_CONTEXT | THREAD_SUSPEND_RESUME, FALSE, id);
    if (!thread) {
        return;
    }
    if (SuspendThread(thread) != DWORD(-1)) {
        CONTEXT context{};
        context.ContextFlags = CONTEXT_DEBUG_REGISTERS;
        if (GetThreadContext(thread, &context)) {
            context.Dr0 = reinterpret_cast<DWORD64>(address);
            context.Dr6 = 0;
            context.Dr7 = (context.Dr7 & ~0xF0003ull) | (address ? 0x1ull | 0x90000ull : 0ull); // 8 bytes, writes
            SetThreadContext(thread, &context);
        }
        ResumeThread(thread);
    }
    CloseHandle(thread);
}

void ArmAll(const void* address, std::set<DWORD>& done) {
    const HANDLE snapshot = CreateToolhelp32Snapshot(TH32CS_SNAPTHREAD, 0);
    THREADENTRY32 entry{.dwSize = sizeof entry};
    for (BOOL more = Thread32First(snapshot, &entry); more; more = Thread32Next(snapshot, &entry)) {
        if (entry.th32OwnerProcessID == GetCurrentProcessId() && entry.th32ThreadID != GetCurrentThreadId() &&
            done.insert(entry.th32ThreadID).second) {
            Arm(entry.th32ThreadID, address);
        }
    }
    CloseHandle(snapshot);
}

/// The kernel's and another process's writes do not trap: the bytes around are compared instead.
struct Around {
    static constexpr int Before = 1024, Size = 2048;
    unsigned char bytes[Size];
    const unsigned char* from;
    explicit Around(const void* address) : from{static_cast<const unsigned char*>(address) - Before} {
        std::memcpy(bytes, from, Size);
    }
    bool Changed() const {
        return std::memcmp(bytes + Before, from + Before, 8) != 0;
    }
    void Report() {
        std::printf("Write watch: %s changed, bytes around it:", watched_name);
        for (int i = 0; i < Size; i += 8) {
            unsigned long long was, now;
            std::memcpy(&was, bytes + i, 8);
            std::memcpy(&now, from + i, 8);
            if (was != now) {
                std::printf(" %+d: %llx -> %llx", i - Before, was, now);
            }
        }
        std::printf("\n");
        std::fflush(stdout);
        std::memcpy(bytes, from, Size);
    }
};
} // namespace

void Start(const void* address, const char* name) {
    watched = address;
    watched_name = name;
    AddVectoredExceptionHandler(1, OnException);
    std::atomic_bool* const ready = new std::atomic_bool{false};
    std::thread([address, ready] {
        std::set<DWORD> done;
        ArmAll(address, done);
        *ready = true;
        ready->notify_all();
        Around around{address};
        while (watched) {
            ArmAll(address, done);
            if (watched && around.Changed()) {
                around.Report();
            }
            Sleep(1);
        }
        done.clear();
        ArmAll(nullptr, done);
    }).detach();
    ready->wait(false);
}

void Stop() {
    watched = nullptr;
}
} // namespace WriteWatch
