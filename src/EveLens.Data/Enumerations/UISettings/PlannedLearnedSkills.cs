// EveLens — Character Intelligence for EVE Online
// Copyright © 2006-2021 EVEMon Development Team, © 2025-2026 Alia Collins
// Built with Claude Code (Anthropic)
// Licensed under GPL v2 — see LICENSE for details

namespace EveLens.Common.Enumerations.UISettings
{
    /// <summary>
    /// What happens to plan entries for skill levels the character has already learned
    /// when a skills sync completes. Configurable in Settings &gt; Data.
    /// </summary>
    public enum PlannedLearnedSkills
    {
        /// <summary>
        /// Leave learned entries in the plan; they keep showing as completed.
        /// </summary>
        Keep = 0,

        /// <summary>
        /// Remove learned entries from every plan of the character during sync.
        /// </summary>
        Remove = 1,
    }
}