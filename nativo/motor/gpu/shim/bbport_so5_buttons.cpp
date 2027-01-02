// SPDX-License-Identifier: GPL-2.0-or-later
#include "bbport_so5_buttons.h"
#include <array>
#include <cstdio>
#include <mutex>
#include <SDL3/SDL.h>

namespace BbSo5Buttons {
namespace {
#pragma clang diagnostic push
#pragma clang diagnostic ignored "-Wc23-extensions"
#pragma clang diagnostic ignored "-Wpragmas"
constexpr unsigned char Sheet[] = {
#embed "../../so5/botoes.png"
};
#pragma clang diagnostic pop

struct Cell {
    std::uint32_t x, y, width, height;
    std::uint32_t from[2][2]; ///< in the sheet: on an Xbox One pad or later, on an Xbox 360's
};
struct Picture {
    const char* name;
    std::uint32_t width, height;
    std::size_t at;      ///< of the bytes it is known by, in the game's (tiled) memory
    std::uint64_t known; ///< FNV-1a of them
    std::vector<Cell> cells;
};
constexpr std::size_t KnownBytes = 1024;
const std::vector<Picture>& Pictures() {
    static const std::vector<Picture> pictures{
#include "../../so5/botoes.inc"
    };
    return pictures;
}

struct Ready {
    std::vector<Copy> copies;
    std::vector<std::uint8_t> pixels;
};
constexpr int Sets = 2; // as Cell::from

std::vector<std::array<Ready, Sets>> Prepare() {
    const auto& pictures = Pictures();
    std::vector<std::array<Ready, Sets>> ready(pictures.size());
#if SDL_VERSION_ATLEAST(3, 4, 0)
    SDL_Surface* loaded = SDL_LoadPNG_IO(SDL_IOFromConstMem(Sheet, sizeof(Sheet)), true);
    SDL_Surface* sheet = loaded ? SDL_ConvertSurface(loaded, SDL_PIXELFORMAT_BGRA32) : nullptr;
    SDL_DestroySurface(loaded);
    for (std::size_t i = 0; sheet && i < pictures.size(); ++i) {
        for (int set = 0; set < Sets; ++set) {
            auto& [copies, pixels] = ready[i][set];
            for (const Cell& cell : pictures[i].cells) {
                const auto [x, y] = cell.from[set];
                if (x + cell.width > std::uint32_t(sheet->w) || y + cell.height > std::uint32_t(sheet->h)) {
                    continue;
                }
                copies.push_back({cell.x, cell.y, cell.width, cell.height, pixels.size()});
                for (std::uint32_t row = 0; row < cell.height; ++row) {
                    const auto* from = static_cast<const std::uint8_t*>(sheet->pixels) + (y + row) * sheet->pitch + x * 4;
                    pixels.insert(pixels.end(), from, from + cell.width * 4);
                }
            }
        }
    }
    std::printf("Buttons: %s\n", sheet ? "drawings ready" : SDL_GetError());
    SDL_DestroySurface(sheet);
#endif
    return ready;
}
const Ready* Get(std::uint32_t picture, int set) {
    static const auto ready = Prepare();
    return picture == 0 || picture > ready.size() || set < 0 || set >= Sets ? nullptr : &ready[picture - 1][set];
}
} // namespace

std::uint32_t PictureOf(const void* data, std::size_t size, std::uint32_t width, std::uint32_t height) {
    const auto& pictures = Pictures();
    for (std::size_t i = 0; i < pictures.size(); ++i) {
        const Picture& picture = pictures[i];
        if (picture.width != width || picture.height != height || picture.at + KnownBytes > size) {
            continue;
        }
        const auto* bytes = static_cast<const std::uint8_t*>(data) + picture.at;
        std::uint64_t hash = 0xcbf29ce484222325ull;
        for (std::size_t k = 0; k < KnownBytes; ++k) {
            hash = (hash ^ bytes[k]) * 0x100000001b3ull;
        }
        if (hash == picture.known) {
            static std::array<std::once_flag, 16> said;
            std::call_once(said[i % said.size()], [&] { std::printf("Buttons: %s found\n", picture.name); });
            return std::uint32_t(i + 1);
        }
    }
    return 0;
}

std::span<const Copy> CopiesFor(std::uint32_t picture, int set) {
    const Ready* ready = Get(picture, set);
    return ready ? std::span<const Copy>{ready->copies} : std::span<const Copy>{};
}
std::span<const std::uint8_t> Pixels(std::uint32_t picture, int set) {
    const Ready* ready = Get(picture, set);
    return ready ? std::span<const std::uint8_t>{ready->pixels} : std::span<const std::uint8_t>{};
}
} // namespace BbSo5Buttons
