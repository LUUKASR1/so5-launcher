// SPDX-License-Identifier: GPL-2.0-or-later
// Who writes here? A processor write breakpoint on 8 bytes, in every thread (new ones within a
// millisecond or so), until Stop(): each write is logged with its stack. For tests.
#pragma once
namespace WriteWatch {
void Start(const void* address, const char* name);
void Stop();
} // namespace WriteWatch
