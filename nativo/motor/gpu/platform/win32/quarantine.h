// SPDX-License-Identifier: GPL-2.0-or-later
#pragma once
/// BB_QUARANTINE=1 (tests): what any module gives back to the process heap is kept, marked and looked at
/// again at the first frame: a block that changed was written after it was freed. 2: kept with its
/// contents, compared with a copy (a writer that looks at them first behaves as without this).
namespace Quarantine {
void Check();
/// A fault's address: whose small block it was (BB_QUARANTINE=3: each on a page of its own).
void Describe(const void* address);
}
