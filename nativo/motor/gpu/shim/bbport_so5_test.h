// SPDX-License-Identifier: GPL-2.0-or-later
// Star Ocean 5's test menu (BB_TEST_MENU=1): weather, invincibility, battles, over the game and
// driven by the pad. Orders are small Lua texts the game's own interpreter runs on its thread,
// so every function its scripts have is available.
#pragma once
#include <cstdint>
#include "imgui.h"

namespace BbSo5Test {
/// Before the game runs, its image still writable: the per-frame call.
void Install(unsigned char* image, std::uint64_t size);
bool Visible();
/// Present thread, inside an ImGui frame.
void Draw(ImVec2 display, float dt);
} // namespace BbSo5Test
