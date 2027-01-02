// SPDX-License-Identifier: GPL-2.0-or-later
#include "bbport_so5_resolution.h"

#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <string>
#include <utility>

#include "bb_env.h"
#include "bbport_so5_menu.h"

namespace BbSo5Resolution {
namespace {
using u8 = std::uint8_t;
using u16 = std::uint16_t;
using u32 = std::uint32_t;
using u64 = std::uint64_t;

// SetResolution(draw w, draw h, output w, output h): mov edi / esi / edx / ecx, imm32.
constexpr u64 SetCall = 0x3de89f;
// The sizes the engine takes: cmp edi, 1920 and, 10 bytes on, cmp esi, 1080.
constexpr u64 Allowed = 0x91c30;
// The pointer to the screen's object: the drawn size at +0x28 and +0x2a (u16).
constexpr u64 Screen = 0xa39af0;
// The interface lays itself out in the drawn size's pixels, its textures made for 1920x1080, and
// its camera (0x3e0e1a) covers that size. Each of these `lea reg, [rip + Screen]` only reads the
// size: pointed at a screen of 1920x1080, the camera scales the whole interface to the picture.
constexpr u32 Interface[] = {
    0x1c4dc9, 0x1d1c25, 0x1d4ab7, 0x1d8e49, 0x1e2a70, 0x1eb931, 0x1eba72, 0x1ecc86, 0x1eccd8,
    0x1f7539, 0x1f75ef, 0x1f77d1, 0x203530, 0x2046a3, 0x21dc75, 0x22178b, 0x33883f, 0x37aa0f,
    0x37b12f, 0x383051, 0x384410, 0x38b50f, 0x3d6949, 0x3dee70, 0x3dee80, 0x3e0e1a, 0x813143,
};
// The game's one reserve for what it draws, 1920 MiB of the console's memory: its size when asked
// for (edx), when mapped (esi), for the allocator's own table (edi) and for its memory (edx).
constexpr u64 ReserveAsked = 0x916e8, ReserveMapped = 0x91712, ReserveTable = 0x91730, ReserveUsed = 0x91770;
constexpr u32 Reserve = 0x78000000, ReserveHead = 0x400;
constexpr u32 ConsoleMiB = 5056;
// Unused bytes after the code, past the test menu's (bbport_so5_test.cpp).
constexpr u64 Spare = 0x95b820, SpareSize = 0x40;

int drawn = 1080;

u32 Read32(const u8* at) {
    u32 value;
    std::memcpy(&value, at, 4);
    return value;
}
void Write32(u8* at, u32 value) {
    std::memcpy(at, &value, 4);
}
} // namespace

void Install(unsigned char* image, std::uint64_t size) {
    const unsigned h = unsigned(Asked()), w = h * 16 / 9;
    if (h <= 1080) {
        return;
    }
    static constexpr u8 zeros[SpareSize]{};
    bool known = size > Screen && image[SetCall] == 0xbf && Read32(image + SetCall + 1) == 1920 &&
                 Read32(image + SetCall + 6) == 1080 && Read32(image + SetCall + 11) == 1920 &&
                 Read32(image + SetCall + 16) == 1080 && Read32(image + Allowed + 2) == 1920 &&
                 Read32(image + Allowed + 12) == 1080 && std::memcmp(image + Spare, zeros, SpareSize) == 0;
    known = known && Read32(image + ReserveAsked + 1) == Reserve && Read32(image + ReserveMapped + 1) == Reserve &&
            Read32(image + ReserveTable + 1) == Reserve - ReserveHead &&
            Read32(image + ReserveUsed + 1) == Reserve - ReserveHead;
    for (const u32 site : Interface) {
        known = known && image[site + 1] == 0x8d && u32(site + 7 + Read32(image + site + 3)) == Screen;
    }
    if (!known) {
        std::printf("Resolution: not this game version, 1920x1080\n");
        return;
    }
    for (const auto& [at, value] : {std::pair<u64, u32>{SetCall + 1, w}, {SetCall + 6, h}, {SetCall + 11, w},
                                    {SetCall + 16, h}, {Allowed + 2, w}, {Allowed + 12, h}}) {
        Write32(image + at, value);
    }
    // Larger pictures fill the reserve: a change of place, which keeps two of them, then found no
    // memory (the game does not check). In 4K 1536 MiB more, in 1440p 512.
    const u32 more_mib = h > 1440 ? 1536 : 512;
    const u32 reserve = Reserve + (more_mib << 20);
    Write32(image + ReserveAsked + 1, reserve);
    Write32(image + ReserveMapped + 1, reserve);
    Write32(image + ReserveTable + 1, reserve - ReserveHead);
    Write32(image + ReserveUsed + 1, reserve - ReserveHead);
    setenv("BB_DMEM_MB", std::to_string(ConsoleMiB + more_mib).c_str(), 0); // read at the first use
    // A pointer, then the object it points at, of which only the size is read.
    const u64 object = reinterpret_cast<u64>(image) + Spare + 0x10;
    std::memcpy(image + Spare, &object, 8);
    const u16 layout[2] = {1920, 1080};
    std::memcpy(image + Spare + 0x10 + 0x28, layout, 4);
    for (const u32 site : Interface) {
        Write32(image + site + 3, u32(Spare - site - 7));
    }
    drawn = int(h);
    std::printf("Resolution: %ux%u, the interface laid out in 1920x1080\n", w, h);
}

int Height() {
    return drawn;
}

int Asked() {
    static const int lines = [] { // once: the menu may ask for another for the next start
        unsigned w = 0, h = 0;
        if (const char* wanted = bb_env("BB_SO5_RES"); wanted && std::sscanf(wanted, "%ux%u", &w, &h) == 2) {
            return w >= 1920 && w <= 3840 && h * 16 == w * 9 ? int(h) : 1080;
        }
        return BbSo5Menu::On() ? BbSo5Menu::Height() : 1080;
    }();
    return lines;
}
} // namespace BbSo5Resolution
