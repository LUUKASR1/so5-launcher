// SPDX-License-Identifier: GPL-2.0-or-later
// Star Ocean 5 (CUSA03219 01.00) drawn larger than its 1920x1080: the options
// menu's resolution, or BB_SO5_RES=WxH (16:9) over it.
#pragma once
#include <cstdint>

namespace BbSo5Resolution {
/// Before the game's code runs. image: the eboot's first byte.
void Install(unsigned char* image, std::uint64_t size);
/// The lines the game draws now.
int Height();
/// The lines asked for when the game started; known before Install (the stored shaders load first).
int Asked();
/// The game's pixel shaders that draw its letters and the interface's unfiltered pictures, by the
/// hash of their code. Their texture reads blend two texels over one pixel of the screen, no more
/// (EmitImageSampleImplicitLod): with a linear sampler letters scale without steps and a texel
/// stretched into a bar stays one colour. In 1920x1080 they stay the game's (BlendsInterface).
constexpr bool IsInterfaceShader(std::uint64_t hash) {
    return hash == 0x4eab1bc3 || hash == 0xbe3dc901;
}
inline bool BlendsInterface(std::uint64_t hash) {
    return IsInterfaceShader(hash) && Asked() > 1080;
}
} // namespace BbSo5Resolution
