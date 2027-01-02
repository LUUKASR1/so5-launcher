// SPDX-License-Identifier: GPL-2.0-or-later
#include "bbport_so5_menu.h"

#include <algorithm>
#include <array>
#include <atomic>
#include <chrono>
#include <cmath>
#include <condition_variable>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <ctime>
#include <filesystem>
#include <mutex>
#include <string>
#include <vector>

#include <SDL3/SDL.h>

#include "bb_env.h"
#include "bbport_settings.h"
#include "bbport_so5_resolution.h"
#include "bbport_so5_trophies.h"
#include "bbport_trophies.h"

extern "C" void runtime_pad_menu_poll(void);

namespace BbSo5Menu {
namespace {

// ---- Settings ----

struct Settings {
    std::atomic<int> fullscreen{0}, vsync{1}, fps{0};
    std::atomic<int> sharpness{0}, smooth{0}, aniso{16};
    std::atomic<int> rumble{100}, deadzone{4};
    std::atomic<int> buttons{0}; // the drawings: 0 the pad's, 1 Xbox, 2 PlayStation
    std::atomic<int> height{1080}; // of the picture the game draws, from the next start
};
Settings settings;
struct Key {
    const char* name;
    std::atomic<int> Settings::*value;
    int lo, hi;
};
constexpr Key Keys[] = {
    {"tela_cheia", &Settings::fullscreen, 0, 1}, {"sincronia", &Settings::vsync, 0, 1},
    {"contador_fps", &Settings::fps, 0, 1},      {"nitidez", &Settings::sharpness, 0, 100},
    {"serrilhado", &Settings::smooth, 0, 1},     {"texturas", &Settings::aniso, 0, 16},
    {"vibracao", &Settings::rumble, 0, 100},     {"zona_morta", &Settings::deadzone, 0, 40},
    {"icones", &Settings::buttons, 0, 2},
    {"resolucao", &Settings::height, 1080, 2160},
};
std::mutex names_mutex; // monitor, monitors
std::string monitor;    // the chosen one's name
std::vector<std::string> monitors;
bool dirty = false;

std::filesystem::path File() {
    if (const char* file = bb_env("BB_SO5_CONFIG")) {
        return std::filesystem::path(reinterpret_cast<const char8_t*>(file));
    }
    const char* dir = bb_env("BB_DATA_DIR");
    return std::filesystem::path(reinterpret_cast<const char8_t*>(dir ? dir : ".")) / "menu.ini";
}

FILE* OpenFile(const std::filesystem::path& path, bool write) {
#ifdef _WIN32
    return _wfopen(path.c_str(), write ? L"wb" : L"rb");
#else
    return std::fopen(path.c_str(), write ? "wb" : "rb");
#endif
}

void Load() {
    static std::once_flag once;
    std::call_once(once, [] {
        FILE* f = OpenFile(File(), false);
        if (!f) {
            settings.fps = BbSettings::Get().show_fps; // as the menu before this one left it
            return;
        }
        char line[256];
        while (std::fgets(line, sizeof(line), f)) {
            char* value = std::strchr(line, '=');
            if (!value) {
                continue;
            }
            *value++ = 0;
            value[std::strcspn(value, "\r\n")] = 0;
            if (!std::strcmp(line, "monitor")) {
                std::scoped_lock lock{names_mutex};
                monitor = value;
            }
            for (const Key& key : Keys) {
                if (!std::strcmp(line, key.name)) {
                    settings.*key.value = std::clamp(std::atoi(value), key.lo, key.hi);
                }
            }
        }
        std::fclose(f);
    });
}

// Written beside the file and renamed: a crash in between leaves the old one.
void Save() {
    if (!dirty) {
        return;
    }
    dirty = false;
    const auto path = File();
    auto part = path;
    part += ".novo";
    FILE* f = OpenFile(part, true);
    if (!f) {
        std::printf("Menu: %s cannot be written\n", path.string().c_str());
        return;
    }
    for (const Key& key : Keys) {
        std::fprintf(f, "%s=%d\n", key.name, (settings.*key.value).load());
    }
    {
        std::scoped_lock lock{names_mutex};
        std::fprintf(f, "monitor=%s\n", monitor.c_str());
    }
    std::fclose(f);
    std::error_code error;
    std::filesystem::rename(part, path, error);
    std::printf("Menu: settings %s\n", error ? "not saved" : "saved");
    std::fflush(stdout);
}

// ---- What it shows ----

enum Tab { Video, Graphics, Controller, Trophies, Leave, Tabs };
constexpr const char* TabNames[Tabs] = {"Vídeo", "Gráficos", "Controle", "Troféus", "Sair"};
enum Id {
    Screen, MonitorRow, VsyncRow, FpsRow, ResolutionRow, SharpnessRow, SmoothRow, AnisoRow, RumbleRow, DeadzoneRow, ButtonsRow,
    Defaults, Continue, ToLauncher, ToDesktop,
};
struct Row {
    Id id;
    const char* name;
    const char* note;
};
bool FromLauncher() {
    static const bool launcher = bb_env_on("BB_LAUNCHER");
    return launcher;
}
std::vector<Row> RowsOf(int tab) {
    switch (tab) {
    case Video:
        return {{Screen, "Modo de tela", "Janela ou tela cheia. Muda na hora."},
                {MonitorRow, "Monitor", "Em qual monitor o jogo aparece."},
                {VsyncRow, "Sincronização vertical",
                 "Ligada, a imagem não corta no meio. Desligada, o controle responde um pouco mais rápido, "
                 "mas a imagem pode cortar."},
                {FpsRow, "Contador de FPS", "Mostra os quadros por segundo no canto da tela."},
                {Defaults, "Restaurar padrão", "Volta as opções desta aba ao que eram."}};
    case Graphics:
        return {{ResolutionRow, "Resolução",
                 settings.height == BbSo5Resolution::Height()
                     ? "Quanto maior, mais detalhe na imagem. Muda ao abrir o jogo de novo."
                     : "Salva. Para valer, salve sua partida, saia e abra o jogo de novo."},
                {SharpnessRow, "Nitidez", "Realça os detalhes da imagem. Em 0%, a imagem é a original do jogo."},
                {SmoothRow, "Suavizar serrilhado", "Alisa as bordas em degrau (SMAA)."},
                {AnisoRow, "Filtro de texturas",
                 "Deixa nítidos o chão e as paredes vistos de lado. A mudança aparece ao fechar o menu."},
                {Defaults, "Restaurar padrão", "Volta as opções desta aba ao que eram."}};
    case Controller:
        return {{RumbleRow, "Força da vibração",
                 "O controle vibra ao mudar, para você sentir. Em 0%, não vibra."},
                {DeadzoneRow, "Zona morta dos analógicos",
                 "Aumente se o personagem ou a câmera se mexem sozinhos. O ponto precisa ficar parado no "
                 "centro com o analógico solto."},
                {ButtonsRow, "Ícones dos botões",
                 "Os botões que o jogo mostra na tela. No automático, seguem o controle que você está usando."},
                {Defaults, "Restaurar padrão", "Volta as opções desta aba ao que eram."}};
    default:
        if (FromLauncher()) {
            return {{Continue, "Continuar jogando", "Fecha este menu."},
                    {ToLauncher, "Voltar ao launcher", "Fecha o jogo e volta ao launcher."},
                    {ToDesktop, "Ir para a área de trabalho", "Fecha o jogo e o launcher."}};
        }
        return {{Continue, "Continuar jogando", "Fecha este menu."},
                {ToDesktop, "Sair do jogo", "Fecha o jogo."}};
    }
}

std::atomic_bool is_open{false};
std::atomic_int tab{0}, row{0}, confirm{-1}; // confirm: the Id asked about, or -1
std::atomic_bool confirm_yes{false};
std::atomic<std::uint64_t> revealed{0}; // the hidden trophies shown, a bit an id
std::atomic<unsigned> stick_dots{0x80808080};
std::atomic_int pad{0}; // the last one used: 1 PlayStation's, 2 an Xbox 360's, 0 another
std::atomic_bool buzz{false}, leave{false};
std::atomic_int exit_code{0};
std::atomic_int window_wish{0}; // counts the changes of the screen mode and the monitor

std::mutex wait_mutex;
std::condition_variable wait_cv;
std::atomic_int waiting{0};

long long NowMs() {
    return std::chrono::duration_cast<std::chrono::milliseconds>(
               std::chrono::steady_clock::now().time_since_epoch())
        .count();
}

void SetOpen(bool value) {
    {
        std::scoped_lock lock{wait_mutex};
        if (is_open == value) {
            return;
        }
        is_open = value;
    }
    confirm = -1;
    if (value) {
        row = 0;
        if (tab == Leave) {
            tab = Video;
        }
        buzz = false;
    } else {
        Save();
        wait_cv.notify_all();
    }
    std::printf("Menu: %s\n", value ? "open" : "closed");
    std::fflush(stdout);
}

void Put(std::atomic<int>& value, int to) {
    if (value.exchange(to) != to) {
        dirty = true;
    }
}

void StepMonitor(int step) {
    std::scoped_lock lock{names_mutex};
    if (monitors.size() < 2) {
        return;
    }
    int at = 0;
    for (std::size_t i = 0; i < monitors.size(); ++i) {
        if (monitors[i] == monitor) {
            at = int(i);
        }
    }
    monitor = monitors[(at + step + monitors.size()) % monitors.size()];
    dirty = true;
    ++window_wish;
}

void RestoreTab() {
    static const Settings original;
    const auto back = [](std::atomic<int> Settings::*value) { Put(settings.*value, (original.*value).load()); };
    switch (tab) {
    case Video:
        back(&Settings::fullscreen);
        back(&Settings::vsync);
        back(&Settings::fps);
        {
            std::scoped_lock lock{names_mutex};
            dirty = dirty || !monitor.empty();
            monitor.clear();
        }
        ++window_wish;
        break;
    case Graphics:
        back(&Settings::height);
        back(&Settings::sharpness);
        back(&Settings::smooth);
        back(&Settings::aniso);
        break;
    case Controller:
        back(&Settings::rumble);
        back(&Settings::deadzone);
        back(&Settings::buttons);
        break;
    }
}

void Change(Id id, int step) {
    const auto slide = [step](std::atomic<int>& value, int by, int lo, int hi) {
        Put(value, std::clamp(value + step * by, lo, hi));
    };
    switch (id) {
    case Screen:
        Put(settings.fullscreen, !settings.fullscreen);
        ++window_wish;
        break;
    case MonitorRow:
        StepMonitor(step);
        break;
    case VsyncRow:
        Put(settings.vsync, !settings.vsync);
        break;
    case FpsRow:
        Put(settings.fps, !settings.fps);
        break;
    case ResolutionRow: {
        const int at = settings.height < 1440 ? 0 : settings.height < 2160 ? 1 : 2;
        constexpr std::array<int, 3> values{1080, 1440, 2160};
        Put(settings.height, values[std::clamp(at + step, 0, 2)]);
        break;
    }
    case SharpnessRow:
        slide(settings.sharpness, 10, 0, 100);
        break;
    case SmoothRow:
        Put(settings.smooth, !settings.smooth);
        break;
    case AnisoRow: {
        constexpr std::array<int, 4> values{0, 4, 8, 16};
        const auto at = std::ranges::find(values, settings.aniso.load());
        const int i = at == values.end() ? 3 : int(at - values.begin());
        Put(settings.aniso, values[std::clamp(i + step, 0, 3)]);
        break;
    }
    case RumbleRow:
        slide(settings.rumble, 10, 0, 100);
        buzz = true;
        break;
    case DeadzoneRow:
        slide(settings.deadzone, 1, 0, 40);
        break;
    case ButtonsRow:
        Put(settings.buttons, (settings.buttons + step + 3) % 3);
        break;
    default:
        break;
    }
}

void Go(Id id) {
    // A launcher from before this menu does not set BB_LAUNCHER and takes 40 for a failure.
    exit_code = id == ToDesktop && FromLauncher() ? 40 : 0;
    Save();
    std::printf("Menu: leaving (%s)\n", id == ToDesktop ? "desktop" : "launcher");
    std::fflush(stdout);
    leave = true;
}

enum : unsigned {
    L3 = 0x2, R3 = 0x4, Up = 0x10, Right = 0x20, Down = 0x40, Left = 0x80, L1 = 0x400, R1 = 0x800,
    Circle = 0x2000, Cross = 0x4000,
};

constexpr int TrophyRows = 8; // seen at a time

void PressTrophies(unsigned pressed) {
    constexpr int count = BbSo5Trophies::Count;
    if (pressed & (Up | Down)) {
        row = (row + (pressed & Up ? count - 1 : 1)) % count;
    } else if (pressed & (Left | Right)) {
        row = std::clamp(row + (pressed & Right ? TrophyRows : -TrophyRows), 0, count - 1);
    } else if (pressed & Cross) {
        revealed ^= std::uint64_t(1) << row;
    }
}

void Press(unsigned pressed) {
    if (confirm >= 0) {
        if (pressed & Circle) {
            confirm = -1;
        } else if (pressed & (Left | Right)) {
            confirm_yes = !confirm_yes;
        } else if (pressed & Cross) {
            const int id = confirm.exchange(-1);
            if (confirm_yes) {
                Go(Id(id));
            }
        }
        return;
    }
    if (pressed & Circle) {
        SetOpen(false);
        return;
    }
    if (pressed & (L1 | R1)) {
        tab = (tab + (pressed & R1 ? 1 : Tabs - 1)) % Tabs;
        row = 0;
        return;
    }
    if (tab == Trophies) {
        PressTrophies(pressed);
        return;
    }
    const auto rows = RowsOf(tab);
    const int count = int(rows.size());
    if (pressed & (Up | Down)) {
        row = (row + (pressed & Up ? count - 1 : 1)) % count;
        return;
    }
    const Id id = rows[std::clamp(row.load(), 0, count - 1)].id;
    if (pressed & (Left | Right)) {
        Change(id, pressed & Right ? 1 : -1);
        return;
    }
    if (!(pressed & Cross)) {
        return;
    }
    switch (id) {
    case Defaults:
        RestoreTab();
        break;
    case Continue:
        SetOpen(false);
        break;
    case ToLauncher:
    case ToDesktop:
        confirm_yes = false;
        confirm = id;
        break;
    case Screen:
    case VsyncRow:
    case FpsRow:
    case SmoothRow:
    case MonitorRow:
    case ButtonsRow:
        Change(id, 1);
        break;
    default:
        break;
    }
}

// ---- Drawing ----

ImFont *text_font, *title_font;
constexpr ImU32 Ink = IM_COL32(242, 247, 255, 255), Soft = IM_COL32(179, 200, 236, 255),
                Cyan = IM_COL32(111, 211, 255, 255), Line = IM_COL32(44, 95, 180, 255),
                Chosen = IM_COL32(228, 245, 126, 255), Bar = IM_COL32(11, 111, 224, 255),
                BarEnd = IM_COL32(10, 60, 140, 0), Panel = IM_COL32(5, 15, 51, 238);

struct Pen {
    ImDrawList* draw;
    float u; // a pixel of the 1080-line layout
    ImVec2 At(float x, float y) const {
        return {x * u, y * u};
    }
    float Width(ImFont* font, float size, const char* text) const {
        return font->CalcTextSizeA(size * u, FLT_MAX, 0.0f, text).x / u;
    }
    void Text(ImFont* font, float size, float x, float y, ImU32 color, const char* text, float wrap = 0.0f) const {
        draw->AddText(font, size * u, At(x, y), color, text, nullptr, wrap * u);
    }
    void Gradient(float x0, float y0, float x1, float y1, ImU32 from, ImU32 to) const {
        draw->AddRectFilledMultiColor(At(x0, y0), At(x1, y1), from, to, to, from);
    }
};

void Diamond(const Pen& p, float x, float y, float r, ImU32 color) {
    p.draw->AddQuadFilled(p.At(x, y - r), p.At(x + r, y), p.At(x, y + r), p.At(x - r, y), color);
}

/// A pad button in the footer: its name in a pill; returns the x after the text beside it.
float Hint(const Pen& p, float x, float y, const char* button, const char* text) {
    const float w = std::max(p.Width(text_font, 18.0f, button) + 16.0f, 28.0f);
    p.draw->AddRectFilled(p.At(x, y), p.At(x + w, y + 28.0f), IM_COL32(20, 52, 122, 255), 14.0f * p.u);
    p.draw->AddRect(p.At(x, y), p.At(x + w, y + 28.0f), Cyan, 14.0f * p.u, 0, 1.2f * p.u);
    p.Text(text_font, 18.0f, x + (w - p.Width(text_font, 18.0f, button)) * 0.5f, y + 2.0f, Ink, button);
    p.Text(text_font, 20.0f, x + w + 8.0f, y + 1.0f, Soft, text);
    return x + w + 8.0f + p.Width(text_font, 20.0f, text) + 26.0f;
}

std::string ValueText(Id id) {
    const auto percent = [](int v) { return std::to_string(v) + "%"; };
    const auto onoff = [](int v) { return std::string(v ? "Ligado" : "Desligado"); };
    switch (id) {
    case Screen:
        return settings.fullscreen ? "Tela cheia" : "Janela";
    case MonitorRow: {
        std::scoped_lock lock{names_mutex};
        return !monitor.empty() ? monitor : monitors.empty() ? "Principal" : monitors.front();
    }
    case VsyncRow:
        return settings.vsync ? "Ligada" : "Desligada";
    case ButtonsRow:
        return settings.buttons == 1 ? "Xbox" : settings.buttons == 2 ? "PlayStation"
               : Buttons() == 0 ? "Automático (PlayStation)" : "Automático (Xbox)";
    case FpsRow:
        return onoff(settings.fps);
    case ResolutionRow: {
        const int height = Height();
        return (height == 2160 ? std::string("4K") : std::to_string(height) + "p") +
               (height == BbSo5Resolution::Height() ? "" : " (ao reabrir)");
    }
    case SharpnessRow:
        return percent(settings.sharpness);
    case SmoothRow:
        return onoff(settings.smooth);
    case AnisoRow:
        return settings.aniso ? std::to_string(settings.aniso) + "x" : "Original do jogo";
    case RumbleRow:
        return percent(settings.rumble);
    case DeadzoneRow:
        return percent(settings.deadzone);
    default:
        return {};
    }
}

/// 0..1 for the rows drawn with a bar, else negative.
float BarOf(Id id) {
    return id == SharpnessRow  ? settings.sharpness / 100.0f
           : id == RumbleRow   ? settings.rumble / 100.0f
           : id == DeadzoneRow ? settings.deadzone / 40.0f
                               : -1.0f;
}

void Sticks(const Pen& p, float y) {
    const unsigned dots = stick_dots;
    for (int i = 0; i < 2; ++i) {
        const float cx = 210.0f + 340.0f * i, r = 62.0f;
        const float x = (float((dots >> (16 * i)) & 0xff) - 128.0f) / 128.0f,
                    yy = (float((dots >> (16 * i + 8)) & 0xff) - 128.0f) / 128.0f;
        p.draw->AddCircleFilled(p.At(cx, y), r * p.u, IM_COL32(9, 26, 78, 220), 48);
        p.draw->AddCircle(p.At(cx, y), r * p.u, Line, 48, 1.5f * p.u);
        p.draw->AddLine(p.At(cx - r, y), p.At(cx + r, y), IM_COL32(44, 95, 180, 120), p.u);
        p.draw->AddLine(p.At(cx, y - r), p.At(cx, y + r), IM_COL32(44, 95, 180, 120), p.u);
        p.draw->AddCircleFilled(p.At(cx + x * r * 0.85f, y + yy * r * 0.85f), 9.0f * p.u,
                                x == 0.0f && yy == 0.0f ? Cyan : Chosen, 24);
        const char* name = i ? "Direito" : "Esquerdo";
        p.Text(text_font, 19.0f, cx - p.Width(text_font, 19.0f, name) * 0.5f, y + r + 8.0f, Soft, name);
    }
}

void Confirmation(const Pen& p, ImVec2 display) {
    p.draw->AddRectFilled({0, 0}, display, IM_COL32(3, 8, 24, 190));
    const float w = 720.0f, h = 250.0f, x = (display.x / p.u - w) * 0.5f, y = (1080.0f - h) * 0.5f;
    p.draw->AddRectFilled(p.At(x, y), p.At(x + w, y + h), IM_COL32(10, 33, 96, 255));
    p.draw->AddLine(p.At(x, y), p.At(x + w, y), Cyan, 1.5f * p.u);
    p.draw->AddLine(p.At(x, y + h), p.At(x + w, y + h), Cyan, 1.5f * p.u);
    p.Text(title_font, 34.0f, x + 40.0f, y + 30.0f, Ink, "Sair do jogo?");
    p.Text(text_font, 23.0f, x + 40.0f, y + 86.0f, Soft, "O que você não salvou será perdido.");
    for (int i = 0; i < 2; ++i) {
        const bool chosen = confirm_yes == (i == 1);
        const float bx = x + w - 40.0f - 150.0f * (2 - i) + (i ? 10.0f : 0.0f), by = y + h - 78.0f;
        p.draw->AddRectFilled(p.At(bx, by), p.At(bx + 140.0f, by + 48.0f),
                              chosen ? IM_COL32(20, 120, 235, 255) : IM_COL32(20, 52, 122, 255), 4.0f * p.u);
        p.draw->AddRect(p.At(bx, by), p.At(bx + 140.0f, by + 48.0f), chosen ? IM_COL32(214, 241, 255, 255) : Line,
                        4.0f * p.u, 0, 1.3f * p.u);
        const char* name = i ? "Sair" : "Cancelar";
        p.Text(text_font, 23.0f, bx + (140.0f - p.Width(text_font, 23.0f, name)) * 0.5f, by + 9.0f,
               chosen ? Chosen : Ink, name);
    }
}

ImU32 GradeColour(char grade, int alpha = 255) {
    return grade == 'P'   ? IM_COL32(190, 222, 255, alpha)
           : grade == 'G' ? IM_COL32(240, 196, 70, alpha)
           : grade == 'S' ? IM_COL32(196, 204, 214, alpha)
                          : IM_COL32(200, 128, 76, alpha);
}

/// A trophy's picture in a square, a badge of its grade on the corner; its place when there is none.
void TrophyPicture(const Pen& p, ImTextureData* icon, char grade, float x, float y, float size, int alpha) {
    if (icon) {
        p.draw->AddImageRounded(icon->GetTexRef(), p.At(x, y), p.At(x + size, y + size), {0, 0}, {1, 1},
                                IM_COL32(255, 255, 255, alpha), size * 0.08f * p.u);
    } else {
        p.draw->AddRectFilled(p.At(x, y), p.At(x + size, y + size), IM_COL32(9, 26, 78, alpha), size * 0.08f * p.u);
        p.Text(title_font, size * 0.7f, x + (size - p.Width(title_font, size * 0.7f, "?")) * 0.5f, y + size * 0.04f,
               IM_COL32(111, 211, 255, alpha), "?");
    }
    const float r = size * 0.15f;
    p.draw->AddCircleFilled(p.At(x + size - r * 0.5f, y + size - r * 0.5f), (r + 2.0f) * p.u, IM_COL32(5, 15, 51, alpha), 24);
    p.draw->AddCircleFilled(p.At(x + size - r * 0.5f, y + size - r * 0.5f), r * p.u, GradeColour(grade, alpha), 24);
}

/// The list and what the chosen one asks for: in place of the other tabs' rows and note.
/// Whether the button that shows a hidden one has a use.
bool TrophyList(const Pen& p, float W, float X, ImTextureData* (*picture)(const std::filesystem::path&)) {
    constexpr float Top = 262.0f, Step = 62.0f, Bottom = Top + Step * TrophyRows + 10.0f;
    const auto list = BbTrophies::List();
    if (list.empty()) {
        p.Text(text_font, 24.0f, X, 230.0f, Soft, "A lista aparece depois que o jogo carregar.");
        return false;
    }
    const int earned = int(std::ranges::count_if(list, [](const auto& t) { return t.earned; }));
    char text[96];
    std::snprintf(text, sizeof text, "%d de %d conquistados", earned, int(list.size()));
    p.Text(text_font, 23.0f, X, 212.0f, Ink, text);
    const float bar = 300.0f, bx = W - 40.0f - bar;
    p.draw->AddRectFilled(p.At(bx, 225.0f), p.At(bx + bar, 232.0f), IM_COL32(9, 26, 78, 255), 3.0f * p.u);
    p.draw->AddRectFilled(p.At(bx, 225.0f), p.At(bx + bar * earned / list.size(), 232.0f), Cyan, 3.0f * p.u);

    static int first = 0; // the top row shown
    const int at = std::clamp(row.load(), 0, int(list.size()) - 1);
    first = std::clamp(std::clamp(first, at - TrophyRows + 1, at), 0, std::max(0, int(list.size()) - TrophyRows));
    const auto covered = [](const BbTrophies::Item& t) { return t.hidden && !t.earned && !(revealed >> t.id & 1); };
    const auto progress = [&](const BbTrophies::Item& t) {
        return t.id ? BbSo5Trophies::Of(t.id) : BbSo5Trophies::Progress{earned - int(t.earned), int(list.size()) - 1};
    };
    for (int i = first; i < std::min(first + TrophyRows, int(list.size())); ++i) {
        const auto& t = list[i];
        const float y = Top + Step * (i - first);
        const bool chosen = i == at, secret = covered(t);
        if (chosen) {
            p.Gradient(0, y, W, y + 58.0f, Bar, BarEnd);
        }
        p.Gradient(0, y + 60.0f, W, y + 61.0f, IM_COL32(44, 95, 180, 200), IM_COL32(44, 95, 180, 0));
        TrophyPicture(p, secret ? nullptr : picture(t.icon), t.grade, X, y + 4.0f, 50.0f, t.earned ? 255 : 110);
        const ImU32 color = chosen ? Chosen : t.earned ? Ink : Soft;
        p.Text(text_font, 24.0f, X + 68.0f, y + 13.0f, color, secret ? "Troféu escondido" : t.name.c_str());
        text[0] = 0;
        if (t.earned) {
            std::tm day{};
            const std::time_t when = t.when;
#ifdef _WIN32
            const bool dated = when && !localtime_s(&day, &when);
#else
            const bool dated = when && localtime_r(&when, &day);
#endif
            if (!dated || !std::strftime(text, sizeof text, "%d/%m/%Y", &day)) {
                std::snprintf(text, sizeof text, "Conquistado");
            }
        } else if (const auto now = progress(t); now.have >= 0 && !secret) {
            std::snprintf(text, sizeof text, "%d de %d", now.have, now.goal);
        }
        p.Text(text_font, 21.0f, W - 52.0f - p.Width(text_font, 21.0f, text), y + 15.0f, t.earned ? Cyan : Soft, text);
    }
    // Where the list is.
    const float all = Step * TrophyRows - 4.0f, part = all * TrophyRows / list.size(), from = Top + all * first / list.size();
    p.draw->AddRectFilled(p.At(W - 20.0f, Top), p.At(W - 14.0f, Top + all), IM_COL32(9, 26, 78, 255), 3.0f * p.u);
    p.draw->AddRectFilled(p.At(W - 20.0f, from), p.At(W - 14.0f, from + part), Line, 3.0f * p.u);

    const auto& t = list[at];
    p.Gradient(0, Bottom, W, Bottom + 1.5f, Cyan, IM_COL32(44, 95, 180, 60));
    float y = Bottom + 14.0f;
    const auto write = [&](float size, ImU32 color, const std::string& line) {
        p.Text(text_font, size, X, y, color, line.c_str(), W - 2 * X);
        y += text_font->CalcTextSizeA(size * p.u, FLT_MAX, (W - 2 * X) * p.u, line.c_str()).y / p.u + 6.0f;
    };
    if (covered(t)) {
        write(23.0f, Ink, "Este troféu revela um chefe ou um final da história.");
        write(21.0f, Soft, std::string("Aperte ") + (Buttons() == 0 ? "X" : "A") + " se quiser ver assim mesmo.");
        return true;
    }
    write(23.0f, Ink, t.asks);
    if (!t.tip.empty() && !t.earned) {
        write(21.0f, Soft, t.tip);
    }
    if (t.missable && !t.earned) {
        write(21.0f, Chosen, "Atenção: dá para perder nesta partida.");
    }
    return t.hidden && !t.earned;
}

ImTextureData* (*trophy_picture)(const std::filesystem::path&);

void Menu(const Pen& p, ImVec2 display) {
    constexpr float W = 800.0f, X = 56.0f;
    p.draw->AddRectFilled({0, 0}, p.At(W, 1080.0f), Panel);
    // The header's band, as the launcher's.
    const ImVec2 band[] = {p.At(0, 0), p.At(W, 0), p.At(W, 62.0f), p.At(430.0f, 62.0f), p.At(386.0f, 106.0f), p.At(0, 106.0f)};
    p.draw->AddConcavePolyFilled(band, 6, IM_COL32(11, 80, 180, 130));
    const ImVec2 edge[] = {p.At(0, 106.0f), p.At(386.0f, 106.0f), p.At(430.0f, 62.0f), p.At(W, 62.0f)};
    p.draw->AddPolyline(edge, 4, Cyan, 0, 1.6f * p.u);
    p.draw->AddLine(p.At(W, 0), p.At(W, 1080.0f), IM_COL32(111, 211, 255, 150), 1.5f * p.u);
    Diamond(p, X + 14.0f, 54.0f, 14.0f, Ink);
    p.Text(title_font, 40.0f, X + 44.0f, 28.0f, Ink, "Opções");

    float x = X;
    const int now = tab;
    for (int i = 0; i < Tabs; ++i) {
        const float w = p.Width(text_font, 25.0f, TabNames[i]);
        if (i == now) {
            p.draw->AddRectFilled(p.At(x - 18.0f, 138.0f), p.At(x + w + 18.0f, 184.0f), Bar, 3.0f * p.u);
        }
        p.Text(text_font, 25.0f, x, 145.0f, i == now ? Chosen : Soft, TabNames[i]);
        x += w + 52.0f;
    }
    p.Gradient(0, 196.0f, W, 197.5f, Cyan, IM_COL32(44, 95, 180, 60));

    bool choose = true;
    if (now == Trophies) {
        choose = TrophyList(p, W, X, trophy_picture);
    } else {
    const auto rows = RowsOf(now);
    const int at = std::clamp(row.load(), 0, int(rows.size()) - 1);
    float y = 222.0f;
    for (int i = 0; i < int(rows.size()); ++i) {
        const bool chosen = i == at;
        const ImU32 color = chosen ? Chosen : Ink;
        if (chosen) {
            p.Gradient(0, y, W, y + 58.0f, Bar, BarEnd);
        }
        p.Gradient(0, y + 60.0f, W, y + 61.0f, IM_COL32(44, 95, 180, 200), IM_COL32(44, 95, 180, 0));
        p.Text(text_font, 25.0f, X, y + 12.0f, color, rows[i].name);
        std::string value = ValueText(rows[i].id);
        if (!value.empty()) {
            const float right = W - 40.0f, full = 190.0f;
            const float bar = BarOf(rows[i].id);
            if (bar >= 0.0f) {
                const float bx = right - 80.0f - full;
                p.draw->AddRectFilled(p.At(bx, y + 26.0f), p.At(bx + full, y + 33.0f), IM_COL32(9, 26, 78, 255), 3.0f * p.u);
                p.draw->AddRectFilled(p.At(bx, y + 26.0f), p.At(bx + full * bar, y + 33.0f), chosen ? Chosen : Cyan, 3.0f * p.u);
                p.draw->AddCircleFilled(p.At(bx + full * bar, y + 29.5f), 8.0f * p.u, chosen ? Chosen : Cyan, 20);
            } else if (chosen) {
                value = "‹  " + value + "  ›";
            }
            p.Text(text_font, 24.0f, right - p.Width(text_font, 24.0f, value.c_str()), y + 12.0f, color, value.c_str());
        }
        y += 62.0f;
    }
    if (rows[at].id == DeadzoneRow) {
        Sticks(p, y + 110.0f);
    }
    if (now == Controller) {
        p.Text(text_font, 20.0f, X, 790.0f, Soft,
               "Inverter a câmera e mudar a sensibilidade: menu do próprio jogo, em Configurações.", W - 2 * X);
    }
    p.Gradient(0, 860.0f, W, 861.5f, Cyan, IM_COL32(44, 95, 180, 60));
    p.Text(text_font, 22.0f, X, 880.0f, Soft, rows[at].note, W - 2 * X);
    }
    const bool ps = Buttons() == 0;
    float hint = X;
    if (choose) {
        hint = Hint(p, hint, 1018.0f, ps ? "X" : "A", now == Trophies ? "mostrar" : "escolher");
    }
    hint = Hint(p, hint, 1018.0f, ps ? "O" : "B", "voltar ao jogo");
    Hint(p, hint, 1018.0f, ps ? "L1 R1" : "LB RB", "trocar de aba");
    if (Paused()) {
        const char* paused = "Jogo pausado";
        const float w = p.Width(text_font, 22.0f, paused);
        const float px = (W + display.x / p.u - w) * 0.5f;
        p.draw->AddRectFilled(p.At(px - 18.0f, 30.0f), p.At(px + w + 18.0f, 70.0f), IM_COL32(5, 15, 51, 200), 4.0f * p.u);
        p.Text(text_font, 22.0f, px, 36.0f, Ink, paused);
    }
    if (confirm >= 0) {
        Confirmation(p, display);
    }
}

} // namespace

bool On() {
    static const bool on = !bb_env_off("BB_SO5_MENU");
    return on;
}

void LoadFonts() {
    ImGuiIO& io = ImGui::GetIO();
    ImFont* plain = io.Fonts->Fonts.empty() ? nullptr : io.Fonts->Fonts[0];
    text_font = title_font = plain;
#ifdef _WIN32
    const char* windows = std::getenv("SystemRoot");
    const std::string dir = std::string(windows ? windows : "C:\\Windows") + "\\Fonts\\";
    const auto load = [&](std::initializer_list<const char*> names) -> ImFont* {
        for (const char* name : names) {
            const std::string file = dir + name;
            if (std::filesystem::exists(file)) {
                if (ImFont* font = io.Fonts->AddFontFromFileTTF(file.c_str(), 24.0f)) {
                    return font;
                }
            }
        }
        return plain;
    };
    text_font = load({"segoeui.ttf"});
    title_font = load({"SitkaVF.ttf", "Sitka.ttc", "constan.ttf", "georgia.ttf"});
#endif
}

bool Visible() {
    Load();
    return On() && (is_open || settings.fps);
}

void Toast(ImVec2 display, ImTextureData* icon, char grade, const char* name, float shown, float alpha) {
    const Pen p{ImGui::GetForegroundDrawList(), display.y / 1080.0f};
    const int a = int(255 * alpha);
    const char* title = grade == 'P'   ? "Troféu de platina conquistado"
                        : grade == 'G' ? "Troféu de ouro conquistado"
                        : grade == 'S' ? "Troféu de prata conquistado"
                                       : "Troféu de bronze conquistado";
    const float w = 128.0f + std::max(p.Width(text_font, 20.0f, title), p.Width(text_font, 27.0f, name)) + 34.0f, h = 104.0f;
    const float x = (display.x / p.u - w) * 0.5f, y = -h + (h + 28.0f) * shown;
    p.draw->AddRectFilled(p.At(x, y), p.At(x + w, y + h), IM_COL32(5, 15, 51, int(240 * alpha)), 4.0f * p.u);
    p.draw->AddRectFilled(p.At(x, y), p.At(x + 6.0f, y + h), GradeColour(grade, a), 2.0f * p.u);
    p.draw->AddRect(p.At(x, y), p.At(x + w, y + h), IM_COL32(111, 211, 255, int(160 * alpha)), 4.0f * p.u, 0, 1.3f * p.u);
    TrophyPicture(p, icon, grade, x + 22.0f, y + 12.0f, 80.0f, a);
    p.Text(text_font, 20.0f, x + 122.0f, y + 20.0f, GradeColour(grade, a), title);
    p.Text(text_font, 27.0f, x + 122.0f, y + 46.0f, IM_COL32(242, 247, 255, a), name);
}

void Draw(ImVec2 display, float, float frame_ms, ImTextureData* (*picture)(const std::filesystem::path&)) {
    trophy_picture = picture;
    if (!Visible() || !text_font) {
        return;
    }
    const Pen p{ImGui::GetForegroundDrawList(), display.y / 1080.0f};
    if (settings.fps && frame_ms > 0.0f) {
        char text[32];
        std::snprintf(text, sizeof(text), "%.0f FPS", 1000.0f / frame_ms);
        const float w = p.Width(text_font, 24.0f, text), x = display.x / p.u - w - 28.0f, y = 1028.0f;
        p.draw->AddRectFilled(p.At(x - 12.0f, y), p.At(x + w + 12.0f, y + 36.0f), IM_COL32(5, 15, 51, 170), 4.0f * p.u);
        p.Text(text_font, 24.0f, x, y + 3.0f, Ink, text);
    }
    if (is_open) {
        Menu(p, display);
    }
}

bool Paused() {
    return waiting > 0;
}

void PollPad() {
    runtime_pad_menu_poll();
}

float Sharpness() {
    Load();
    return settings.sharpness / 125.0f; // past 0.8 thin lines break into dots
}
bool Smooth() {
    return settings.smooth != 0;
}
int Anisotropy() {
    Load();
    return settings.aniso;
}
bool Vsync() {
    Load();
    return settings.vsync != 0;
}
int Height() {
    Load();
    return settings.height < 1440 ? 1080 : settings.height < 2160 ? 1440 : 2160;
}
bool Fullscreen() {
    Load();
    return settings.fullscreen != 0;
}
std::string Monitor() {
    Load();
    std::scoped_lock lock{names_mutex};
    return monitor;
}

void WindowTick(SDL_Window* window) {
    static long long next_list = 0;
    static int done = 0;
    if (!On()) {
        return;
    }
    if (const long long now = NowMs(); now >= next_list) {
        next_list = now + 2000;
        int count = 0;
        SDL_DisplayID* ids = SDL_GetDisplays(&count);
        std::vector<std::string> names;
        const SDL_DisplayID primary = SDL_GetPrimaryDisplay();
        for (int i = 0; i < count; ++i) { // the primary one first
            const char* name = SDL_GetDisplayName(ids[i]);
            names.insert(ids[i] == primary ? names.begin() : names.end(), name ? name : "?");
        }
        SDL_free(ids);
        std::scoped_lock lock{names_mutex};
        monitors = std::move(names);
    }
    const int wish = window_wish;
    if (wish == done) {
        return;
    }
    done = wish;
    const std::string name = Monitor();
    SDL_DisplayID target = SDL_GetPrimaryDisplay();
    int count = 0;
    SDL_DisplayID* ids = SDL_GetDisplays(&count);
    for (int i = 0; i < count; ++i) {
        const char* each = SDL_GetDisplayName(ids[i]);
        if (each && name == each) {
            target = ids[i];
            break;
        }
    }
    SDL_free(ids);
    const bool full = (SDL_GetWindowFlags(window) & SDL_WINDOW_FULLSCREEN) != 0;
    const bool move = SDL_GetDisplayForWindow(window) != target;
    if (full && (move || !settings.fullscreen)) {
        SDL_SetWindowFullscreen(window, false);
        SDL_SyncWindow(window);
    }
    if (move) {
        // A window larger than the monitor it goes to is made to fit, at the picture's shape.
        SDL_Rect area{};
        int w = 0, h = 0;
        if (SDL_GetDisplayUsableBounds(target, &area) && SDL_GetWindowSize(window, &w, &h) &&
            (w > area.w || h > area.h)) {
            const float fit = std::min(float(area.w) / float(w), float(area.h) / float(h)) * 0.95f;
            SDL_SetWindowSize(window, int(float(w) * fit), int(float(h) * fit));
        }
        SDL_SetWindowPosition(window, SDL_WINDOWPOS_CENTERED_DISPLAY(target), SDL_WINDOWPOS_CENTERED_DISPLAY(target));
        SDL_SyncWindow(window);
    }
    if (settings.fullscreen) {
        SDL_SetWindowFullscreen(window, true);
        SDL_SyncWindow(window);
    }
    std::printf("Menu: window %s on %s\n", settings.fullscreen ? "full screen" : "windowed",
                SDL_GetDisplayName(SDL_GetDisplayForWindow(window)));
    std::fflush(stdout);
}

bool LeaveRequested() {
    return leave.exchange(false);
}

void Answers(ImVec2 display, float y, const char* lower, const char* right) {
    const Pen p{ImGui::GetForegroundDrawList(), display.y / 1080.0f};
    const bool ps = Buttons() == 0;
    const std::array<std::pair<const char*, const char*>, 2> answers{{{ps ? "X" : "A", lower}, {ps ? "O" : "B", right}}};
    float width = -26.0f;
    for (const auto& [button, text] : answers) {
        width += text ? std::max(p.Width(text_font, 18.0f, button) + 16.0f, 28.0f) + 34.0f + p.Width(text_font, 20.0f, text) : 0.0f;
    }
    float x = (display.x / p.u - width) * 0.5f;
    for (const auto& [button, text] : answers) {
        x = text ? Hint(p, x, y, button, text) : x;
    }
}

int Buttons() {
    const int choice = settings.buttons, kind = pad;
    return choice == 2 || (choice == 0 && kind == 1) ? 0 : kind == 2 ? 2 : 1;
}

int ExitCode() {
    return exit_code;
}
} // namespace BbSo5Menu

/// The pad as sampled, before the game sees it. 1 while the game must not: open, and until the
/// buttons of the closing press are let go. sticks: lx ly rx ry.
extern "C" int bbgpu_so5_menu_pad(unsigned buttons, const unsigned char* sticks, int kind) {
    using namespace BbSo5Menu;
    static std::mutex pad_mutex;
    static unsigned before;
    static long long both_since, repeat_at;
    static bool until_released;
    if (!On()) {
        return 0;
    }
    std::scoped_lock lock{pad_mutex};
    const long long ms = NowMs();
    if (kind >= 0) {
        pad = kind;
    }
    if (!is_open) {
        if (until_released) {
            until_released = buttons != 0;
            return until_released;
        }
        constexpr unsigned Both = L3 | R3;
        if ((buttons & Both) != Both) {
            both_since = 0;
            return 0;
        }
        if (!both_since) {
            both_since = ms;
        }
        if (ms - both_since < 500) {
            return 0; // pressed in a fight: the game's
        }
        both_since = 0;
        SetOpen(true);
        until_released = true;
        before = ~0u;
        return 1;
    }
    stick_dots = unsigned(sticks[0]) | unsigned(sticks[1]) << 8 | unsigned(sticks[2]) << 16 | unsigned(sticks[3]) << 24;
    // The left stick moves too, one step a push.
    unsigned now = buttons;
    const int dx = int(sticks[0]) - 128, dy = int(sticks[1]) - 128;
    if (std::abs(dy) > 80 && std::abs(dy) > std::abs(dx)) {
        now |= dy < 0 ? Up : Down;
    } else if (std::abs(dx) > 80) {
        now |= dx < 0 ? Left : Right;
    }
    if (until_released) {
        until_released = now != 0;
        before = now;
        return 1;
    }
    unsigned pressed = now & ~before;
    constexpr unsigned Directions = Up | Down | Left | Right;
    if (pressed & Directions) {
        repeat_at = ms + 400;
    } else if ((now & Directions) && now == before && ms >= repeat_at) {
        pressed = now & Directions;
        repeat_at = ms + 110;
    }
    before = now;
    if (pressed) {
        Press(pressed);
        until_released = !is_open;
    }
    return 1;
}

/// A game thread that read the pad: waits while the menu is open. 1 when it waited (the sample is
/// old by then).
extern "C" int bbgpu_so5_menu_wait(void) {
    using namespace BbSo5Menu;
    if (!is_open) {
        return 0;
    }
    std::unique_lock lock{wait_mutex};
    ++waiting;
    wait_cv.wait(lock, [] { return !is_open; });
    --waiting;
    return 1;
}

extern "C" int bbgpu_so5_rumble(void) {
    BbSo5Menu::Load();
    return BbSo5Menu::settings.rumble;
}
extern "C" int bbgpu_so5_take_buzz(void) {
    return BbSo5Menu::buzz.exchange(false);
}
extern "C" int bbgpu_so5_deadzone(void) {
    BbSo5Menu::Load();
    return BbSo5Menu::On() ? BbSo5Menu::settings.deadzone.load() : -1;
}
