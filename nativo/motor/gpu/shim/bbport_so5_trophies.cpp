// SPDX-License-Identifier: GPL-2.0-or-later
#include "bbport_so5_trophies.h"

#include <algorithm>
#include <array>
#include <atomic>
#include <cstddef>
#include <cstdio>
#include <cstring>
#include <string>
#include <thread>

#include "bb_env.h"
#include "bbport_guest_code.h"
#include "bbport_trophies.h"

#define GUEST __attribute__((sysv_abi))

namespace BbSo5Trophies {
namespace {
using u8 = std::uint8_t;
using u32 = std::uint32_t;
using u64 = std::uint64_t;

// Star Ocean 5 (CUSA03219 01.00), image offsets.
constexpr u64 FieldUpdateCall = 0x18c76f; // as the test menu's: the field's update, every frame
constexpr u64 Percent = 0x2292e0;         // (?, which, have, total): grants what that share earns
constexpr u64 PercentCalls[] = {0x188045, 0x2273fd, 0x2292ce, 0x229588, 0x2297a5};
constexpr u64 Stubs = 0x95b860, StubSize = 0x10; // unused bytes after the code, past the others'
constexpr u64 Manager = 0x188e30;
constexpr u64 Scenario = 0xb839f8, System = 0xb83a60, Collection = 0xb83a48, Quests = 0xb83a78;
constexpr u64 Rows = 0x3f4020;      // of a table
constexpr u64 TrophyTable = 0x31be90, TrophyRow = 0x31bec0, TrophyRowClass = 0xa060e0;
constexpr u64 CountEnemies = 0x229260, CountItems = 0x229400, CountRoles = 0x229760; // -> Percent
constexpr u64 RecipeTable = 0x319080, SkillTable = 0x30e660, SkillList = 0x30e6a0, SkillOf = 0x23c6a0,
              Free = 0x2ee0;
constexpr u64 Person = 0x21f8, People = 7, FirstPerson = 0x54, Level = 0xac;

enum Kind { Battle, Enemies, Items, Quest, Roles, Recipes, Skills, Levels, Kinds };
/// What the trophy table calls each condition.
enum Condition { LevelReached = 8, AllRecipes = 10, AllSkills = 12, Share = 14 };

u8* image;
u64 field_target; // where the field's call went before
std::array<std::atomic<u64>, Kinds> counts; // have | total << 32; 0: unknown
std::array<std::atomic<u32>, Count> rules;  // kind + 1 | the share or level << 8; 0: a deed
std::atomic<unsigned> version{0};
thread_local bool only_count;

template <typename F>
F* Fn(u64 offset) {
    return reinterpret_cast<F*>(image + offset);
}
template <typename T>
T Get(u64 address) {
    return *reinterpret_cast<T*>(address);
}
u64 Global(u64 offset) {
    return Get<u64>(u64(image) + offset);
}

void Put(int kind, int have, int total) {
    if (kind < 0 || kind >= Kinds || total <= 0 || have < 0) {
        return;
    }
    const u64 now = u32(std::min(have, total)) | u64(u32(total)) << 32;
    if (counts[kind].exchange(now) != now) {
        ++version;
    }
}

GUEST void OnPercent(u64 self, int which, int have, int total) {
    if (which <= Roles) {
        Put(which, have, total);
    }
    if (!only_count) {
        Fn<void GUEST(u64, int, int, int)>(Percent)(self, which, have, total);
    }
}

void ReadRules() {
    const u64 table = Fn<u64 GUEST()>(TrophyTable)();
    const int rows = Fn<int GUEST(u64)>(Rows)(table);
    for (int i = 0; i < rows; ++i) {
        struct {
            u64 vtable;
            int serial, row;
            u8 pad[4];
            int id, condition, pad2;
            const char* text;
            int a, b;
            u64 rest[4];
        } row{u64(image) + TrophyRowClass + 0x10};
        static_assert(offsetof(decltype(row), id) == 0x14 && offsetof(decltype(row), a) == 0x28);
        Fn<u8 GUEST(u64, int, void*)>(TrophyRow)(table, i, &row);
        if (row.id < 0 || row.id >= Count) {
            continue;
        }
        const auto rule = [&](int kind, int value) { rules[row.id] = u32(kind + 1) | u32(value) << 8; };
        switch (row.condition) {
        case Share:
            if (row.a >= 0 && row.a <= Roles && row.b > 0 && row.b <= 100) {
                rule(row.a, row.b);
            }
            break;
        case LevelReached:
            rule(Levels, row.a);
            break;
        case AllRecipes:
            rule(Recipes, 100);
            break;
        case AllSkills:
            rule(Skills, 100);
            break;
        }
    }
}

/// One kind a call: the whole round takes Kinds calls.
void CountOne(int kind) {
    const u64 scenario = Global(Scenario), system = Global(System);
    if (!scenario || !system) {
        return;
    }
    only_count = true;
    switch (kind) {
    case Battle:
        if (const u64 self = Global(Collection)) {
            const int total = Get<int>(self + 0xfa8);
            int have = 0;
            for (int i = 0; i < total; ++i) {
                have += Get<u8>(self + 8 + 0x14 * i) != 0;
            }
            Put(Battle, have, total);
        }
        break;
    case Enemies:
        Fn<void GUEST()>(CountEnemies)();
        break;
    case Items:
        Fn<void GUEST()>(CountItems)();
        break;
    case Quest:
        if (const u64 self = Global(Quests)) {
            const u64 first = Get<u64>(self + 0x458 + 8), end = Get<u64>(self + 0x458 + 0x10);
            int have = 0;
            for (u64 q = first; q < end; q += 0xb8) {
                const u32 id = Get<u32>(q);
                have += (id & 3) == 3 && Get<int>(scenario + 0x24220 + 4 * u64(id >> 2)) == 0x7fffffff;
            }
            Put(Quest, have, int((end - first) / 0xb8));
        }
        break;
    case Roles:
        Fn<void GUEST()>(CountRoles)();
        break;
    case Recipes: {
        const int total = Fn<int GUEST(u64)>(Rows)(Fn<u64 GUEST()>(RecipeTable)());
        int have = 0;
        for (int i = 0; i < total; ++i) {
            have += Get<u8>(scenario + 0x78988 + 4 * i) != 0;
        }
        Put(Recipes, have, total);
        break;
    }
    case Skills: {
        const u64 table = Fn<u64 GUEST()>(SkillTable)();
        int have = 0, total = 0;
        for (int person = 0; person < 6; ++person) {
            u64 list[4]{}; // ?, first, end, room
            Fn<void GUEST(u64*, u64, int)>(SkillList)(list, table, person);
            for (u64 at = list[1]; at < list[2]; at += 4) {
                alignas(16) short skill[16]{};
                Fn<void GUEST(void*, u64, int)>(SkillOf)(skill, scenario + person * Person + FirstPerson, Get<int>(at));
                have += skill[2] > 0;
                ++total;
            }
            if (list[1]) {
                Fn<void GUEST(u64)>(Free)(list[1]);
            }
        }
        Put(Skills, have, total);
        break;
    }
    case Levels: {
        int best = 0;
        for (u64 i = 0; i < People; ++i) {
            best = std::max(best, Get<int>(scenario + i * Person + FirstPerson + Level));
        }
        if (best <= 255) {
            Put(Levels, best, 255);
        }
        break;
    }
    }
    only_count = false;
}

/// For the launcher, off the game's thread: what changed since, at most every 10 s.
void Keep(unsigned frame) {
    static unsigned kept = 0, kept_at = 0;
    static std::atomic_bool busy{false};
    const unsigned now = version;
    if (kept == now || (kept_at && frame - kept_at < 600) || busy.exchange(true)) {
        return;
    }
    kept = now;
    kept_at = frame;
    std::string text;
    for (int id = 0; id < Count; ++id) {
        if (const Progress p = Of(id); p.have >= 0) {
            text += std::to_string(id) + "=" + std::to_string(p.have) + "/" + std::to_string(p.goal) + "\n";
        }
    }
    std::thread([text = std::move(text)] {
        BbTrophies::KeepProgress(text);
        busy = false;
    }).detach();
}

GUEST void OnFieldUpdate(void* weather, float dt) {
    static unsigned frame;
    // A place loaded, its picture faded in (as the test menu's).
    if (++frame % 30 == 0) {
        const u64 manager = Fn<u64 GUEST()>(Manager)();
        if (manager && Get<int>(manager + 0x186b0) == 1) {
            static bool first = true;
            if (first) {
                first = false;
                ReadRules();
                for (int kind = 0; kind < Kinds; ++kind) {
                    CountOne(kind);
                }
            }
            CountOne(int(frame / 30 % Kinds));
            Keep(frame);
        }
    }
    reinterpret_cast<void GUEST (*)(void*, float)>(field_target)(weather, dt);
}
} // namespace

Progress Of(int id) {
    const u32 rule = id >= 0 && id < Count ? rules[id].load() : 0;
    const u64 count = rule ? counts[(rule & 0xff) - 1].load() : 0;
    if (!count) {
        return {};
    }
    const int total = int(count >> 32), value = int(rule >> 8);
    const int goal = (rule & 0xff) - 1 == Levels ? value : (total * value + 99) / 100;
    return {std::min(int(u32(count)), goal), goal};
}

unsigned Version() {
    return version;
}

void Install(unsigned char* image_, std::uint64_t size) {
    if (size < 0xb84000) {
        return;
    }
    image = image_;
    static constexpr u8 zeros[2 * StubSize]{};
    const auto target = [](u64 call) { return call + 5 + std::int64_t(Get<std::int32_t>(u64(image) + call + 1)); };
    bool same = image[FieldUpdateCall] == 0xe8 && std::memcmp(image + Stubs, zeros, sizeof zeros) == 0;
    for (const u64 call : PercentCalls) {
        same = same && (image[call] == 0xe8 || image[call] == 0xe9) && target(call) == Percent;
    }
    if (!same) {
        return; // another game
    }
    field_target = u64(image) + target(FieldUpdateCall);
    const auto divert = [](u64 call, u64 stub) {
        const auto to = std::uint32_t(stub - call - 5);
        std::memcpy(image + call + 1, &to, 4);
    };
    BbGuestCode::Emitter field, percent;
    field.JmpAbs(reinterpret_cast<u64>(&OnFieldUpdate));
    percent.JmpAbs(reinterpret_cast<u64>(&OnPercent));
    std::memcpy(image + Stubs, field.code.data(), field.size);
    std::memcpy(image + Stubs + StubSize, percent.code.data(), percent.size);
    divert(FieldUpdateCall, Stubs);
    for (const u64 call : PercentCalls) {
        divert(call, Stubs + StubSize);
    }
    std::printf("Trophies: progress counted\n");
}
} // namespace BbSo5Trophies
