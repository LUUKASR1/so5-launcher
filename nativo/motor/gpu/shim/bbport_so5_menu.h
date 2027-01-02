// SPDX-License-Identifier: GPL-2.0-or-later
// Star Ocean 5's options menu: video, graphics, controller and leaving, over the game, driven by
// the pad (hold L3+R3). It takes the place of the Bloodborne settings menu (bbport_overlay.cpp);
// BB_SO5_MENU=0 brings that one back. While it is open the game's thread waits in its pad read, so
// the game is paused, and its last frame is made again with the new settings (display.cpp).
// Settings: menu.ini in BB_DATA_DIR (BB_SO5_CONFIG: another file).
#pragma once
#include <filesystem>
#include <string>
#include "imgui.h"

struct SDL_Window;

namespace BbSo5Menu {
bool On();
/// Present thread: once with the ImGui context; then every frame that shows something.
void LoadFonts();
bool Visible();
void Draw(ImVec2 display, float dt, float frame_ms, ImTextureData* (*picture)(const std::filesystem::path&));
/// The announcement of a trophy. shown: how far down it is, 0 to 1.
void Toast(ImVec2 display, ImTextureData* icon, char grade, const char* name, float shown, float alpha);

/// The save window's answers, centred at line y of 1080: what the lower and the right button do.
void Answers(ImVec2 display, float y, const char* lower, const char* right);

/// A game thread waits for the menu to close.
bool Paused();
/// Vblank thread while Paused: the menu reads the pad the game no longer reads.
void PollPad();

/// The settings, read where they apply.
float Sharpness();          ///< RCAS's, 0: none
bool Smooth();              ///< SMAA over the finished frame
int Anisotropy();           ///< 16, 8, 4, 0: the game's own
bool Vsync();
int Height();                ///< the picture's lines asked for: 1080, 1440, 2160 (at the start)
bool Fullscreen();
std::string Monitor();      ///< SDL's name of it; empty: the primary one
/// The drawings of the buttons: 0 the game's (PlayStation), 1 Xbox, 2 Xbox with the 360's names.
int Buttons();
/// Window thread, every poll: full screen and monitor changes.
void WindowTick(SDL_Window* window);
/// Window thread: the menu asked to leave (once).
bool LeaveRequested();
/// 0: back to the launcher; 40: the launcher closes too.
int ExitCode();
} // namespace BbSo5Menu
