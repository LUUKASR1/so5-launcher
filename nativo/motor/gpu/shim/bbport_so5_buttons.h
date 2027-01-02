// SPDX-License-Identifier: GPL-2.0-or-later
// Star Ocean 5's drawings of the pad's buttons, for the pad in use. They sit in six of its
// interface pictures: in every phrase (Icons), the bar below a menu (KeyGuide), private actions,
// emotions, the pause and a mini-game. A picture is known by some of its bytes when it is uploaded
// (TextureCache::UploadImageLevels), and the port's own drawings (so5/botoes.py) are copied over
// the game's in the GPU's copy: the game's files and memory stay as they are.
#pragma once
#include <cstddef>
#include <cstdint>
#include <span>
#include <vector>

namespace BbSo5Buttons {
struct Copy {
    std::uint32_t x, y, width, height;
    std::size_t offset; ///< into the pixels
};
/// The picture a texture of the game is: its index + 1, 0 when none (most: told by their size).
std::uint32_t PictureOf(const void* data, std::size_t size, std::uint32_t width, std::uint32_t height);
/// What to copy over picture `picture`, and the pixels (B G R A, as the game's own).
std::span<const Copy> CopiesFor(std::uint32_t picture, int set);
std::span<const std::uint8_t> Pixels(std::uint32_t picture, int set);
} // namespace BbSo5Buttons
