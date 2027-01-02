// SPDX-FileCopyrightText: Copyright 2026 bbport contributors
// SPDX-License-Identifier: GPL-2.0-or-later
#pragma once
/// BB_HITCH_WATCH=N (ms): when no flip came for N ms, where every thread is (once per hitch).
namespace HitchWatch {
void OnFlip();
}
