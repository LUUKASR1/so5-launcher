// SPDX-License-Identifier: GPL-2.0-or-later
// The trophies as known here (bbport_trophies.cpp), for the menu's list.
#pragma once

#include <ctime>
#include <filesystem>
#include <string>
#include <vector>

namespace BbTrophies {
struct Item {
    int id = 0;
    char grade = '?';
    bool hidden = false, missable = false, earned = false;
    std::time_t when = 0; ///< 0: not known
    std::string name, asks, tip;
    std::filesystem::path icon;
};
std::vector<Item> List();
/// What the user has done so far, for the launcher: <folder>/progresso.txt (id=have/goal a line).
void KeepProgress(const std::string& text);
} // namespace BbTrophies
