// SPDX-License-Identifier: GPL-2.0-or-later
// BB_MEMORY_WATCH=N (MiB): the process's private memory in the log every 10 s; once past N, what
// the heaps hold, by block size (the game stops while they are read).
#pragma once
#include <string>
namespace MemoryWatch {
void Start();
std::string HeapSummary(); ///< blocks by size, the largest sums first
} // namespace MemoryWatch
