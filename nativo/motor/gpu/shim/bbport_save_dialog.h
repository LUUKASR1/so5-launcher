// SPDX-License-Identifier: GPL-2.0-or-later
// The console's save data dialog (sceSaveDataDialog*): a list of saves, a question or a progress
// notice over the game, driven by the pad. The runtime (runtime_so5_dialog.c) opens it.
#pragma once
#include <filesystem>
#include "imgui.h"

namespace BbSaveDialog {
bool Visible();
/// Present thread, inside an ImGui frame. icon: loads a PNG as an ImGui texture (null: none).
void Draw(ImVec2 display, float dt, ImTextureData* (*icon)(const std::filesystem::path&));
} // namespace BbSaveDialog
