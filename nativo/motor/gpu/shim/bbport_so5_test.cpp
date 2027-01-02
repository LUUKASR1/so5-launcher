// SPDX-License-Identifier: GPL-2.0-or-later
#include "bbport_so5_test.h"

#include <algorithm>
#include <atomic>
#include <chrono>
#include <cmath>
#include <cstdlib>
#include <cstdio>
#include <cstring>
#include <deque>
#include <fstream>
#include <iterator>
#include <mutex>
#include <sstream>
#include <string>
#include <utility>
#include <vector>

#ifdef _WIN32
#include "platform/win32/memory_watch.h"
#endif

#include "bb_env.h"
#include "bbport_guest_code.h"

#define GUEST __attribute__((sysv_abi))

namespace BbSo5Test {
namespace {
using u8 = std::uint8_t;
using u64 = std::uint64_t;

// Star Ocean 5 (CUSA03219 01.00), image offsets.
constexpr u64 FieldUpdateCall = 0x18c76f; // the field's update calls its weather's, every frame
constexpr u64 WeatherUpdate = 0x2f2ea0;
constexpr u64 TextEnd = 0x95b7e0; // unused bytes after the code, in its last page
constexpr u64 ScriptGlobal = 0xb83a68; // -> object; +0x10 the script manager, its lua_State +0x2b0
constexpr u64 LuaLoadString = 0x409f90, LuaPcall = 0x407d40, LuaToString = 0x4069c0,
              LuaSetTop = 0x405c20, LuaGetTop = 0x405c00;

u8* image;
std::atomic_bool installed;

struct Order {
    int id;
    std::string code;
};
std::mutex mutex;
std::deque<Order> orders;

template <typename F>
F* Fn(u64 offset) {
    return reinterpret_cast<F*>(image + offset);
}

void* LuaState() {
    const u8* object = *reinterpret_cast<u8**>(image + ScriptGlobal);
    return object ? *reinterpret_cast<void* const*>(object + 0x10 + 0x2b0) : nullptr;
}

/// The text's first result as a string ("" for nil), or the error. The game's thread only.
bool RunLua(const std::string& code, std::string& result) {
    void* L = LuaState();
    if (!L) {
        result = "no script state yet";
        return false;
    }
    const int top = Fn<int GUEST(void*)>(LuaGetTop)(L);
    int error = Fn<int GUEST(void*, const char*)>(LuaLoadString)(L, code.c_str());
    if (!error) {
        error = Fn<int GUEST(void*, int, int, int, int, void*)>(LuaPcall)(L, 0, 1, 0, 0, nullptr);
    }
    u64 length = 0;
    const char* text = Fn<const char* GUEST(void*, int, u64*)>(LuaToString)(L, -1, &length);
    result.assign(text ? text : "", text ? length : 0);
    Fn<void GUEST(void*, int)>(LuaSetTop)(L, top);
    return error == 0;
}

/// The places' lights by number.
constexpr const char* LightNames[] = {"luz 0", "dia",   "noite", "luz 3", "pôr do sol",
                                      "luz 5", "luz 6", "luz 7", "luz 8", "luz 9"};
constexpr int Lights = int(std::size(LightNames));

constexpr u64 MapTable = 0x17f370, MapRow = 0x17f3d0;

/// Tests: "!call offset args..." (hex; "rax" and "+x" follow the last result), "!mem address n",
/// "!row first last" (rows of the map table). Numbers of an image are offsets below 0x10000000.
std::string Probe(const std::string& text) {
    std::istringstream in{text.substr(1)};
    std::ostringstream out;
    static u64 last;
    const auto number = [](const std::string& t) {
        u64 v = 0, at = 0;
        if (t.rfind("rax", 0) == 0) {
            v = last;
            at = 3;
        }
        return v + (at < t.size() ? std::stoull(t.substr(at), nullptr, 16) : 0);
    };
    const auto place = [](u64 v) { return v < 0x10000000 ? u64(image) + v : v; };
    std::string word, arg;
    while (in >> word && word.rfind("--", 0) != 0) {
        if (word == "call") {
            u64 a[5]{}, target = 0;
            in >> arg;
            target = number(arg);
            for (int i = 0; i < 5 && in >> arg && arg != ";" && arg.rfind("--", 0) != 0; ++i) {
                a[i] = number(arg);
            }
            last = Fn<u64 GUEST(u64, u64, u64, u64, u64)>(target)(a[0], a[1], a[2], a[3], a[4]);
            out << std::hex << "rax " << last << " ";
        } else if (word == "get") { // last = the pointer there
            in >> arg;
            last = *reinterpret_cast<u64*>(place(number(arg)));
            out << std::hex << "rax " << last << " ";
        } else if (word == "mem") {
            u64 n = 0;
            in >> arg >> std::hex >> n;
            const u64 at = place(number(arg));
            for (u64 i = 0; i < n; i += 4) {
                char t[32];
                const u64 q = at + i;
                std::snprintf(t, sizeof t, i % 32 ? " %08x" : "\n  +%03llx %08x",
                              i % 32 ? *reinterpret_cast<unsigned*>(q) : unsigned(i),
                              *reinterpret_cast<unsigned*>(q));
                if (i % 32 == 0) {
                    std::snprintf(t, sizeof t, "\n  +%03x %08x", unsigned(i), *reinterpret_cast<unsigned*>(q));
                }
                out << t;
            }
#ifdef _WIN32
        } else if (word == "heap") { // the process heaps' blocks by size, the largest sums first
            out << MemoryWatch::HeapSummary();
#endif
        } else if (word == "row") {
            int first = 0, end = 0;
            in >> std::dec >> first >> end;
            const u64 table = Fn<u64 GUEST()>(MapTable)();
            for (int row = first; row < end; ++row) {
                out << "\n" << std::dec << row << ":";
                alignas(16) u8 map[0x200]{}; // the game's own reader: names, light at +0xd8
                Fn<void GUEST(u64, int, void*)>(MapRow)(table, row, map);
                for (int at = 0x18; at < 0xf0; at += 8) {
                    const char* text = *reinterpret_cast<const char**>(map + at);
                    if (u64(text) > 0x100000000) {
                        out << std::hex << " " << at << "=" << text;
                    }
                }
            }
        }
    }
    return out.str();
}

/// BB_LUA_FILE=path (tests): a Lua text run each time the file changes, its result in the log.
void PollFile() {
    static const char* const path = bb_env("BB_LUA_FILE");
    static auto next = std::chrono::steady_clock::time_point{};
    if (!path || std::chrono::steady_clock::now() < next) {
        return;
    }
    next = std::chrono::steady_clock::now() + std::chrono::milliseconds(200);
    static std::string last;
    static bool first = true; // what the file has from before is not for this run
    std::ifstream file{path, std::ios::binary};
    std::stringstream text;
    text << file.rdbuf();
    if (text.str().empty() || text.str() == last) {
        return;
    }
    last = text.str();
    if (std::exchange(first, false)) {
        return;
    }
    std::scoped_lock lock{mutex};
    orders.push_back({0, last});
}

// What the panel shows, taken on the game's thread.
struct State {
    std::atomic_bool ready;  ///< a place is loaded and the player is in it
    std::atomic_bool battle;
    std::atomic_bool weather; ///< this map has weather to change
    std::atomic_int map{-1}, light{-1};
    std::atomic_uint lights; ///< bit per light this place has (any other leaves it black)
};
State state;
std::atomic_bool keep_invincible, keep_alive;

struct Place {
    std::string code, name;
    bool weather;
};
std::vector<Place> places; // filled once, before `places_ready`
std::atomic_bool places_ready;
std::string message; // under `mutex`

constexpr u64 Manager = 0x188e30, AreaMap = 0x18ad90, MapLoaded = 0x2f2030, BattleManager = 0x188f60,
              FindObject = 0x2f90f0,
              Hostile = 0x2e3550, WeatherTable = 0x17eb30,
              WeatherRow = 0x17eb70, WeatherRowClass = 0xa015b0, FirstPlace = 6, LastPlace = 86;

void ReadPlaces() {
    const u64 table = Fn<u64 GUEST()>(MapTable)();
    for (int row = FirstPlace; row <= int(LastPlace); ++row) {
        alignas(16) u8 map[0x200]{};
        Fn<void GUEST(u64, int, void*)>(MapRow)(table, row, map);
        const char* const code = *reinterpret_cast<const char**>(map + 0x18);
        const char* const name = *reinterpret_cast<const char**>(map + 0x28);
        struct {
            u64 vtable;
            int id, a, b, c, d = -1, e = -1, f = -1, rest[30];
        } weather{u64(image) + WeatherRowClass + 0x10};
        const char* const sky = *reinterpret_cast<const char**>(map + 0xe8); // its weather's name
        const bool has = sky && Fn<u8 GUEST(u64, const char*, void*)>(WeatherRow)(
                                     Fn<u64 GUEST()>(WeatherTable)(), sky, &weather);
        places.push_back({code ? code : "", name ? name : code ? code : "?", has});
        std::printf("Test menu: place %d %s (%s)%s\n", row, places.back().code.c_str(),
                    places.back().name.c_str(), has ? ", weather" : "");
    }
    places_ready = true;
}

void ReadState() {
    const u64 manager = Fn<u64 GUEST()>(Manager)();
    const int map = *reinterpret_cast<int*>(manager + 0x50);
    const u64 area = Fn<u64 GUEST(u64)>(AreaMap)(manager);
    const u64 current = area ? *reinterpret_cast<u64*>(area + 0x88) : 0;
    // The picture faded in (the script's IsFieldFadeIn). The count of a place's streamed parts
    // (MapLoaded) is 0 in those made of one piece: the ships.
    const bool loaded = current && map >= int(FirstPlace) && *reinterpret_cast<int*>(manager + 0x186b0) == 1;
    state.map = map;
    state.light = loaded ? *reinterpret_cast<short*>(current + 0x96a2) : -1;
    state.weather = loaded && *reinterpret_cast<int*>(manager + 0x18568) == 2;
    state.battle = (*reinterpret_cast<u8*>(Fn<u64 GUEST()>(BattleManager)() + 0x420) & 2) != 0;
    if (loaded && !places_ready) {
        ReadPlaces();
    }
    static int lit_map = -1;
    if (!loaded) {
        lit_map = -1;
    } else if (lit_map != map) {
        lit_map = map;
        unsigned lights = 0;
        // The place's sets of lights, each with its number; the game changes them only in places
        // with streamed parts (RequestAreaMapEvent, 0x3225a0).
        const u64 sets = *reinterpret_cast<u64*>(current + 0x8ea8);
        for (int i = 0; sets && i < *reinterpret_cast<std::uint16_t*>(current + 0x8ea0); ++i) {
            const int number = *reinterpret_cast<signed char*>(sets + i * 0x310 + 0x307);
            if (number >= 0 && number < Lights && Fn<int GUEST(u64)>(MapLoaded)(area) != 0) {
                lights |= 1u << number;
            }
        }
        state.lights = lights;
        std::printf("Test menu: map %d, lights %#x, weather %d\n", map, lights, int(state.weather));
        std::fflush(stdout);
    }
    state.ready = loaded;
}

/// The player goes to the nearest enemy when it is far (a battle with one too far ends at once,
/// "ESCAPE"), then the game's own StartBattle: every enemy within its radius attacks.
std::string travel_to; // the place to change to once the screen is black
int travel_in;         // frames until then
int battle_in; // frames until the second half of BeginBattle

bool BeginBattle(std::string& result, bool moved) {
    struct Position {
        float x, y, z, w;
    };
    using Object = u8;
    const auto method = [](Object* object, u64 offset) { return *reinterpret_cast<u64*>(*reinterpret_cast<u64*>(object) + offset); };
    const auto character = [&](Object* object) {
        return reinterpret_cast<Object* GUEST (*)(Object*)>(method(object, 0x98))(object);
    };
    const auto position = [&](Object* c) {
        alignas(16) Position p{};
        reinterpret_cast<void* GUEST (*)(Position*, Object*)>(method(c, 0x1e8))(&p, c);
        return p;
    };
    if (!RunLua("return tostring(GePlHa())", result)) {
        return false;
    }
    const int player_handle = std::atoi(result.c_str());
    const u64 manager = Fn<u64 GUEST()>(Manager)();
    Object* const object = Fn<Object* GUEST(u64, int)>(FindObject)(manager + 0x1540, player_handle);
    Object* const player = object ? character(object) : nullptr;
    if (!player) {
        result = "Sem personagem";
        return false;
    }
    const Position at = position(player);
    Object* const* const objects = *reinterpret_cast<Object***>(manager + 0x1550);
    const u64 count = objects ? *reinterpret_cast<u64*>(manager + 0x1548) : 0;
    float nearest = 1e30f;
    Position goal{};
    int enemy = 0;
    for (u64 i = 0; i < count; ++i) {
        Object* const c = objects[i] ? character(objects[i]) : nullptr;
        if (!c || !Fn<u8 GUEST(Object*, Object*)>(Hostile)(player, c) ||
            reinterpret_cast<u8 GUEST (*)(Object*, int)>(method(c, 0x3a0))(c, 0)) {
            continue;
        }
        const Position p = position(c);
        if (const float d = std::hypot(p.x - at.x, p.y - at.y, p.z - at.z); d < nearest) {
            nearest = d;
            goal = p;
            enemy = *reinterpret_cast<int*>(c + 0x54);
        }
    }
    std::printf("Test menu: nearest enemy %d at %.0f\n", enemy, enemy ? nearest : 0.0f);
    if (!enemy) {
        result = "Nenhum inimigo neste lugar. Tente um campo ou uma masmorra.";
        return false;
    }
    char code[200];
    std::snprintf(code, sizeof code, "StBtl(%d,2500)", player_handle);
    if (nearest > 1500.0f && !moved) {
        // Go to it (moved here, the scenery stops it), then once more when the move is done.
        const Position to = goal;
        std::snprintf(code, sizeof code, "SeObPo(%d,%f,%f,%f)", player_handle, to.x + 400.0f,
                      to.y + 60.0f, to.z);
        battle_in = 45;
    }
    return RunLua(code, result);
}

/// `call` for each party member ("p" is the name).
std::string Party(const char* call) {
    return std::string("for i=0,6 do local p=GePaMem(i) if p and p~='Unknown' then ") + call + " end end";
}

GUEST void OnFieldUpdate(void* weather, float dt) {
    static unsigned frame;
    static bool was_invincible, was_alive;
    PollFile();
    if (++frame % 6 == 0) {
        ReadState();
    }
    std::string result;
    if (state.ready && frame % 30 == 0) {
        // The game clears these at each battle and place: set again while they are on.
        const bool invincible = keep_invincible, alive = keep_alive;
        if (invincible || was_invincible) {
            RunLua(Party(invincible ? "EnIvc(p,1)" : "EnIvc(p,0)"), result);
        }
        if (alive || was_alive) {
            RunLua(Party(alive ? "EnNoDd(p,1)" : "EnNoDd(p,0)"), result);
        }
        was_invincible = invincible;
        was_alive = alive;
    }
    if (travel_in > 0 && --travel_in == 0) {
        std::scoped_lock lock{mutex};
        orders.push_back({0, "CChMa('" + travel_to + "') return ''"});
    }
    if (battle_in > 0 && --battle_in == 0 && state.ready && !state.battle) {
        BeginBattle(result, true);
    }
    Order order;
    {
        std::scoped_lock lock{mutex};
        if (!orders.empty()) {
            order = std::move(orders.front());
            orders.pop_front();
        }
    }
    if (!order.code.empty() && (order.id == 0 || state.ready)) {
        bool ok = true;
        if (order.code.rfind("end battle", 0) == 0) {
            // The place again, from its entrance: the change of place ends a battle at once. (The
            // game's EndBattle, 0x1a3330, waits while an enemy goes on attacking.)
            const int map = state.map - int(FirstPlace);
            order.code = state.battle && places_ready && map >= 0 && map < int(places.size())
                             ? "go " + places[map].code
                             : "return 'fora de batalha'";
        }
        if (order.code.rfind("go ", 0) == 0) {
            // As the game's doors do: black first. The change lets go of the last picture's memory,
            // which the new place's files then fill (seen on screen without this).
            travel_to = order.code.substr(3, order.code.find_first_of(" \r\n", 3) - 3);
            travel_in = 40;
            {
                std::scoped_lock lock{mutex};
                message.clear(); // it was about the place left
            }
            // Nobody falls in a battle left meanwhile; the new place takes this back.
            RunLua(Party("EnIvc(p,1)"), result);
            order.code = "FaOut(20) return ''";
        }
        if (order.code.rfind("keep ", 0) == 0) { // tests: both protections
            keep_invincible = keep_alive = order.code.rfind("keep on", 0) == 0;
        } else if (order.code.rfind("start battle", 0) == 0) {
            ok = BeginBattle(result, false);
        } else if (order.code[0] == '!') {
            result = Probe(order.code);
        } else {
            result.clear();
            ok = RunLua(order.code, result);
        }
        std::printf("Test menu: %s: %s\n", ok ? "ok" : "ERROR", result.c_str());
        std::fflush(stdout);
        if (!ok) {
            std::scoped_lock lock{mutex};
            message = result;
        }
    }
    Fn<void GUEST(void*, float)>(WeatherUpdate)(weather, dt);
}

// The panel. The pad's thread moves in it, the present thread draws it.
enum Row { Light, Weather, Invincible, NoDeath, StartBattle, LeaveBattle, Travel, Rows };
std::atomic_bool panel_open;
std::atomic_int row{Light}, place, weather_value;

bool Usable(int r) {
    if (!state.ready) {
        return false;
    }
    switch (r) {
    case Light:
        return state.lights != 0;
    case Weather:
        return state.weather;
    case StartBattle:
    case Travel:
        return !state.battle && (r != Travel || places_ready);
    case LeaveBattle:
        return state.battle;
    default:
        return true;
    }
}

void Send(std::string code) {
    std::scoped_lock lock{mutex};
    message.clear();
    orders.push_back({1, std::move(code)});
}

void Press(unsigned pressed) {
    constexpr unsigned Up = 0x10, Right = 0x20, Down = 0x40, Left = 0x80, Circle = 0x2000, Cross = 0x4000;
    if (pressed & Circle) {
        panel_open = false;
        return;
    }
    if (pressed & (Up | Down)) {
        row = (row + (pressed & Up ? Rows - 1 : 1)) % Rows;
        return;
    }
    constexpr unsigned L1 = 0x400, R1 = 0x800;
    const int step = pressed & Right ? 1 : pressed & Left ? -1
                     : row != Travel ? 0
                     : pressed & R1  ? 10
                     : pressed & L1  ? -10
                                     : 0;
    const bool act = pressed & Cross;
    if ((!step && !act) || !Usable(row)) {
        return;
    }
    switch (row) {
    case Light:
        for (int i = 1, at = std::max(int(state.light), 0); i <= Lights; ++i) {
            at = (at + (step ? step : 1) + Lights) % Lights;
            if (state.lights >> at & 1) {
                Send("ReAMpEv(" + std::to_string(at) + ")");
                break;
            }
        }
        break;
    case Weather:
        weather_value = (weather_value + (step ? step : 1) + 3) % 3;
        Send("WeCh(''," + std::to_string(weather_value) + ")");
        break;
    case Invincible:
        keep_invincible = !keep_invincible;
        break;
    case NoDeath:
        keep_alive = !keep_alive;
        break;
    case StartBattle:
        if (act) {
            Send("start battle");
        }
        break;
    case LeaveBattle:
        if (act) {
            Send("end battle");
        }
        break;
    case Travel:
        if (step) {
            place = (place + step + int(places.size())) % int(places.size());
        } else {
            Send("go " + places[place].code);
            panel_open = false;
        }
        break;
    }
}
} // namespace

void Install(unsigned char* image_, std::uint64_t size) {
    if (!bb_env_on("BB_TEST_MENU")) {
        return;
    }
    image = image_;
    const u8 call[5] = {0xe8, u8(WeatherUpdate - FieldUpdateCall - 5),
                        u8((WeatherUpdate - FieldUpdateCall - 5) >> 8),
                        u8((WeatherUpdate - FieldUpdateCall - 5) >> 16), 0};
    static constexpr u8 zeros[16]{};
    if (size < 0xb84000 || std::memcmp(image + FieldUpdateCall, call, 5) != 0 ||
        std::memcmp(image + TextEnd, zeros, 16) != 0) {
        std::printf("Test menu: not this game version, off\n");
        return;
    }
    BbGuestCode::Emitter stub;
    stub.JmpAbs(reinterpret_cast<u64>(&OnFieldUpdate));
    std::memcpy(image + TextEnd, stub.code.data(), stub.size);
    const auto to_stub = std::uint32_t(TextEnd - FieldUpdateCall - 5);
    std::memcpy(image + FieldUpdateCall + 1, &to_stub, 4);
    installed = true;
    std::printf("Test menu: on\n");
}

bool Visible() {
    return panel_open;
}

void Draw(ImVec2 display, float) {
    if (!panel_open) {
        return;
    }
    const float unit = display.y / 1080.0f;
    ImGui::SetNextWindowPos({40.0f * unit, 40.0f * unit});
    ImGui::SetNextWindowSize({760.0f * unit, 0.0f});
    ImGui::SetNextWindowBgAlpha(0.85f);
    ImGui::Begin("##so5test", nullptr,
                 ImGuiWindowFlags_NoDecoration | ImGuiWindowFlags_NoInputs | ImGuiWindowFlags_NoNav |
                     ImGuiWindowFlags_NoSavedSettings | ImGuiWindowFlags_NoFocusOnAppearing |
                     ImGuiWindowFlags_AlwaysAutoResize);
    const ImVec4 title{0.45f, 0.85f, 1.0f, 1.0f}, plain{0.92f, 0.94f, 0.97f, 1.0f},
        off{0.50f, 0.53f, 0.58f, 1.0f}, chosen{1.0f, 0.85f, 0.35f, 1.0f};
    ImGui::TextColored(title, "MENU DE TESTE");
    const int map = state.map - int(FirstPlace);
    if (!state.ready) {
        ImGui::TextColored(off, "Entre no jogo para usar");
    } else if (places_ready && map >= 0 && map < int(places.size())) {
        ImGui::TextColored(off, "%s%s", places[map].name.c_str(), state.battle ? " - em batalha" : "");
    }
    ImGui::Separator();
    static const char* const names[Rows] = {"Luz do dia",       "Clima",           "Invencível",
                                            "Não morrer",       "Começar batalha", "Sair da batalha",
                                            "Ir para"};
    for (int r = 0; r < Rows; ++r) {
        const bool usable = Usable(r);
        std::string value;
        switch (r) {
        case Light:
            value = !usable ? "este lugar não muda"
                    : state.light >= 0 && state.light < Lights ? LightNames[state.light]
                                                               : "padrão do lugar";
            break;
        case Weather:
            value = usable ? std::to_string(weather_value) : "este lugar não tem";
            break;
        case Invincible:
            value = keep_invincible ? "ligado" : "desligado";
            break;
        case NoDeath:
            value = keep_alive ? "ligado" : "desligado";
            break;
        case StartBattle:
            value = state.battle ? "já em batalha" : "inimigo mais próximo";
            break;
        case LeaveBattle:
            value = state.battle ? "" : "fora de batalha";
            break;
        case Travel:
            value = places_ready ? places[place].name + (places[place].weather ? " (tem clima)" : "") : "";
            break;
        }
        const ImVec4& color = !usable ? off : r == row ? chosen : plain;
        ImGui::TextColored(color, "%s %s", r == row ? ">" : " ", names[r]);
        ImGui::SameLine(270.0f * unit);
        const bool arrows = usable && r == row && (r == Light || r == Weather || r == Travel);
        ImGui::TextColored(color, arrows ? "< %s >" : "%s", value.c_str());
    }
    ImGui::Separator();
    ImGui::TextColored(off, "Direcional: escolher   A: usar   B: fechar   LB/RB: pular 10 lugares");
    std::string text;
    {
        std::scoped_lock lock{mutex};
        text = message;
    }
    if (!text.empty()) {
        ImGui::PushTextWrapPos(740.0f * unit);
        ImGui::TextColored({1.0f, 0.5f, 0.45f, 1.0f}, "%s", text.c_str());
        ImGui::PopTextWrapPos();
    }
    ImGui::End();
}
} // namespace BbSo5Test

/// L3 held and Down pressed opens and closes it. 1 while the game must not see the pad: open, and
/// until the closing press ends.
extern "C" int bbgpu_test_menu_pad(unsigned* buttons) {
    using namespace BbSo5Test;
    static std::mutex pad_mutex;
    static unsigned before;
    static bool until_released;
    if (!installed) {
        return 0;
    }
    std::scoped_lock lock{pad_mutex};
    constexpr unsigned L3 = 0x2, Down = 0x40;
    const unsigned now = *buttons, pressed = now & ~before;
    before = now;
    if ((now & L3) && (pressed & Down)) {
        panel_open = !panel_open;
        until_released = true;
        return 1;
    }
    if (panel_open) {
        if (!until_released) {
            Press(pressed);
        } else if (!now) {
            until_released = false;
        }
        until_released = until_released || !panel_open;
        return 1;
    }
    if (until_released && now) {
        return 1;
    }
    until_released = false;
    return 0;
}
