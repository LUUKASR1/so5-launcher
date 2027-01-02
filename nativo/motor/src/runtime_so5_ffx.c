// SPDX-License-Identifier: GPL-2.0-or-later
/* bbport 0.7's published FSR-Vulkan patches lack the change that defines these two hooks. With
 * them defined here nothing calls them: frame generation uses the SDK's own shaders, untimed. */
#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>
bool (*ffxVkShaderOverride)(uint32_t effect, uint32_t pass, uint32_t options, const uint32_t **words, size_t *size);
void (*ffxVkJobMark)(uint32_t x, uint32_t y, uint32_t z);
