// EveLens — Character Intelligence for EVE Online
// Copyright © 2006-2021 EVEMon Development Team, © 2025-2026 Alia Collins
// Built with Claude Code (Anthropic)
// Licensed under GPL v2 — see LICENSE for details

namespace EveLens.Common.SettingsObjects
{
    /// <summary>
    /// The sort the user last chose for one list.
    /// </summary>
    public sealed class ListSortSettings
    {
        /// <summary>
        /// Name of the list's column enum value. Kept as text so an unknown name
        /// (e.g. from a newer version) is ignored instead of failing the settings load.
        /// </summary>
        public string Column { get; set; } = string.Empty;

        /// <summary>
        /// True for ascending, false for descending.
        /// </summary>
        public bool Ascending { get; set; } = true;
    }
}
