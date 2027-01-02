// SPDX-License-Identifier: GPL-2.0-or-later
#include "bbport_save_dialog.h"

#include <algorithm>
#include <atomic>
#include <cstdio>
#include <mutex>
#include <string>
#include <utility>
#include <vector>

#include "bbgpu.h"
#include "bbport_so5_menu.h"

namespace BbSaveDialog {
namespace {

struct Item {
    std::string dir, title, subtitle, detail, date, icon;
};

std::mutex mutex;
std::atomic_bool dialog_open;
BbSaveDialogText dialog;
std::vector<Item> items;
int selected;
int progress;
int result_code;   // 0 OK, 1 cancelled
int result_button; // the console's: 0 none, 1 OK/Yes, 2 No
float repeat;      // seconds until a held direction moves again
unsigned last_buttons;
bool wait_release; // the press that closed it stays out of the game

constexpr unsigned Up = 0x10, Down = 0x40, Circle = 0x2000, Cross = 0x4000;

void Finish(int code, int button) {
    result_code = code;
    result_button = button;
    dialog_open = false;
    wait_release = true;
}

} // namespace

bool Visible() {
    return dialog_open.load(std::memory_order_relaxed);
}

void Draw(ImVec2 display, float dt, ImTextureData* (*icon)(const std::filesystem::path&)) {
    std::scoped_lock lock{mutex};
    if (!dialog_open) {
        return;
    }
    repeat = std::max(repeat - dt, 0.0f);
    const float s = display.y / 1080.0f;
    ImDrawList* draw = ImGui::GetForegroundDrawList();
    ImFont* font = ImGui::GetFont();
    const auto text = [&](float x, float y, float size, ImU32 color, const std::string& value, float wrap = 0.0f) {
        draw->AddText(font, size * s, {x, y}, color, value.c_str(), nullptr, wrap);
    };
    const auto width = [&](float size, const std::string& value, float wrap = 0.0f) {
        return font->CalcTextSizeA(size * s, 1e9f, wrap, value.c_str());
    };
    constexpr ImU32 white = IM_COL32(240, 246, 255, 255), dim = IM_COL32(160, 185, 215, 255);
    draw->AddRectFilled({0, 0}, display, IM_COL32(0, 6, 18, 190));

    const auto row = [&](const Item& item, float x, float y, float w, float h, bool marked) {
        draw->AddRectFilled({x, y}, {x + w, y + h}, marked ? IM_COL32(24, 78, 140, 235) : IM_COL32(12, 28, 52, 225), 6 * s);
        if (marked) {
            draw->AddRect({x, y}, {x + w, y + h}, IM_COL32(110, 195, 255, 255), 6 * s, 0, 2 * s);
        }
        const float ih = h - 20 * s, iw = ih * 228.0f / 128.0f;
        float tx = x + 24 * s;
        if (ImTextureData* tex = item.icon.empty() ? nullptr : icon(std::filesystem::path(reinterpret_cast<const char8_t*>(item.icon.c_str())))) {
            draw->AddImage(tex->GetTexRef(), {x + 10 * s, y + 10 * s}, {x + 10 * s + iw, y + 10 * s + ih});
            tx = x + iw + 30 * s;
        }
        draw->PushClipRect({x, y}, {x + w - 12 * s, y + h}, true);
        text(tx, y + 14 * s, 24, white, item.title);
        text(tx, y + 48 * s, 21, white, item.subtitle);
        text(tx, y + 80 * s, 18, dim, item.detail);
        draw->PopClipRect();
        text(x + w - width(18, item.date).x - 20 * s, y + 16 * s, 18, dim, item.date);
    };

    // What the lower and the right button do.
    using Answers = std::pair<const char*, const char*>;
    const auto [lower, right] = dialog.mode == BB_SAVE_DIALOG_LIST ? Answers{items.empty() ? nullptr : "Escolher", "Voltar"}
                                : dialog.buttons == BB_SAVE_BUTTONS_YESNO ? Answers{"Sim", "Não"}
                                : dialog.buttons == BB_SAVE_BUTTONS_OKCANCEL ? Answers{"OK", "Cancelar"}
                                : dialog.buttons == BB_SAVE_BUTTONS_CANCEL ? Answers{nullptr, "Cancelar"}
                                : dialog.buttons == BB_SAVE_BUTTONS_OK ? Answers{"OK", nullptr} : Answers{};
    const float w = 1240 * s, h = 140 * s, x = (display.x - w) / 2;
    if (dialog.mode == BB_SAVE_DIALOG_LIST) {
        text(x, 90 * s, 34, white, dialog.type == 1 ? "Salvar" : dialog.type == 3 ? "Apagar" : "Carregar");
        constexpr int Rows = 5;
        const int first = std::clamp(selected - Rows / 2, 0, std::max(0, int(items.size()) - Rows));
        for (int i = first; i < std::min(first + Rows, int(items.size())); ++i) {
            row(items[i], x, (150 + (i - first) * 152) * s, w, h, i == selected);
        }
        if (items.empty()) {
            text(x, 200 * s, 26, dim, "Nenhum jogo salvo.");
        } else {
            const std::string count = std::to_string(selected + 1) + " / " + std::to_string(items.size());
            text(x + w - width(22, count).x, 102 * s, 22, dim, count);
        }
        BbSo5Menu::Answers(display, 950.0f, lower, right);
        return;
    }
    const float ph = items.empty() ? 300 * s : 440 * s, y = (display.y - ph) / 2;
    draw->AddRectFilled({x, y}, {x + w, y + ph}, IM_COL32(8, 20, 40, 240), 8 * s);
    if (!items.empty()) {
        row(items.front(), x + 20 * s, y + 20 * s, w - 40 * s, h, false);
    }
    const std::string message = dialog.message;
    const float wrap = w - 120 * s, my = y + (items.empty() ? 90 : 215) * s;
    const ImVec2 size = width(26, message, wrap);
    text((display.x - size.x) / 2, my, 26, white, message, wrap);
    if (dialog.mode == BB_SAVE_DIALOG_PROGRESS) {
        const float bx = x + 160 * s, bw = w - 320 * s, by = y + ph - 110 * s;
        draw->AddRectFilled({bx, by}, {bx + bw, by + 14 * s}, IM_COL32(30, 50, 80, 255), 7 * s);
        draw->AddRectFilled({bx, by}, {bx + bw * float(std::clamp(progress, 0, 100)) / 100.0f, by + 14 * s}, IM_COL32(110, 195, 255, 255), 7 * s);
    }
    BbSo5Menu::Answers(display, (y + ph) / s - 54.0f, lower, right);
}

} // namespace BbSaveDialog

using namespace BbSaveDialog;

extern "C" void bbgpu_save_dialog_open(const BbSaveDialogText* text, const BbSaveDialogItem* list, int count, int focus) {
    std::scoped_lock lock{mutex};
    dialog = *text;
    items.clear();
    for (int i = 0; i < count; ++i) {
        items.push_back({list[i].dir, list[i].title, list[i].subtitle, list[i].detail, list[i].date, list[i].icon});
        std::ranges::replace(items.back().detail, '\n', ' ');
    }
    selected = std::clamp(focus, 0, std::max(0, count - 1));
    progress = 0;
    repeat = 0.0f;
    last_buttons = ~0u; // a button held from before does not count
    dialog_open = true;
}

extern "C" void bbgpu_save_dialog_close(void) {
    std::scoped_lock lock{mutex};
    if (dialog_open) {
        Finish(0, 0);
    }
}

extern "C" void bbgpu_save_dialog_progress(int percent) {
    std::scoped_lock lock{mutex};
    progress = percent;
}

extern "C" int bbgpu_save_dialog_result(int* code, int* button, char dir[32]) {
    std::scoped_lock lock{mutex};
    if (dialog_open) {
        return 0;
    }
    *code = result_code;
    *button = result_button;
    std::snprintf(dir, 32, "%s", items.empty() ? "" : items[std::size_t(selected)].dir.c_str());
    return 1;
}

extern "C" int bbgpu_save_dialog_pad(unsigned buttons, unsigned char stick_y) {
    if (!dialog_open && !wait_release) {
        return 0;
    }
    std::scoped_lock lock{mutex};
    if (!dialog_open) {
        wait_release = (buttons & (Cross | Circle)) != 0;
        return wait_release;
    }
    if (stick_y < 64) {
        buttons |= Up;
    } else if (stick_y > 192) {
        buttons |= Down;
    }
    const unsigned pressed = buttons & ~last_buttons;
    last_buttons = buttons;
    if (dialog.mode == BB_SAVE_DIALOG_LIST) {
        const int step = (buttons & Down ? 1 : 0) - (buttons & Up ? 1 : 0);
        if (step && !items.empty() && ((pressed & (Up | Down)) || repeat <= 0.0f)) {
            repeat = pressed & (Up | Down) ? 0.4f : 0.12f;
            selected = std::clamp(selected + step, 0, int(items.size()) - 1);
        }
        if ((pressed & Cross) && !items.empty()) {
            Finish(0, 1);
        } else if ((pressed & Circle) && dialog.back) {
            Finish(1, 0);
        }
        return 1;
    }
    const bool yes = dialog.buttons == BB_SAVE_BUTTONS_YESNO, ok = dialog.buttons == BB_SAVE_BUTTONS_OK,
               ok_cancel = dialog.buttons == BB_SAVE_BUTTONS_OKCANCEL;
    if ((pressed & Cross) && (yes || ok || ok_cancel)) {
        dialog.ok_cancels ? Finish(1, 0) : Finish(0, 1);
    } else if ((pressed & Circle) && yes) {
        dialog.no_cancels ? Finish(1, 0) : Finish(0, 2);
    } else if ((pressed & Circle) && (ok_cancel || dialog.buttons == BB_SAVE_BUTTONS_CANCEL)) {
        Finish(1, 0);
    }
    return 1;
}
