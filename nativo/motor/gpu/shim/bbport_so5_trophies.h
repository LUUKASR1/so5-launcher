// SPDX-License-Identifier: GPL-2.0-or-later
// Star Ocean 5: how far each trophy is. The game's own table says what each one asks for and its
// own functions count what the player has (they run at its events only: battles, items, quests);
// here they are also asked every few seconds, on the game's thread, without granting anything.
#pragma once

#include <cstdint>

namespace BbSo5Trophies {
constexpr int Count = 41; // TROP000.PNG to TROP040.PNG

struct Progress {
    int have = -1, goal = 0; // have < 0: not counted (a deed, or no place loaded yet)
};
Progress Of(int id);
/// Changes each time a count does.
unsigned Version();

void Install(unsigned char* image, std::uint64_t size);
} // namespace BbSo5Trophies
