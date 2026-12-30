// EveLens — Character Intelligence for EVE Online
// Copyright © 2006-2021 EVEMon Development Team, © 2025-2026 Alia Collins
// Built with Claude Code (Anthropic)
// Licensed under GPL v2 — see LICENSE for details

using System;
using EveLens.Common.Services;
using EveLens.Common.SettingsObjects;

namespace EveLens.Common.ViewModels
{
    /// <summary>
    /// Reads and writes the remembered sort of each list in <see cref="UISettings.ListSorts"/>.
    /// </summary>
    /// <remarks>
    /// Production: <see cref="CreateDefault"/>. Testing: pass a <see cref="UISettings"/>
    /// instance and a save callback, so no test touches the real settings file.
    /// </remarks>
    public sealed class ListSortStore
    {
        private readonly Func<UISettings> _getSettings;
        private readonly Action _save;

        /// <param name="getSettings">Returns the current UI settings. Called on every access,
        /// because a settings import replaces the instance.</param>
        /// <param name="save">Requests that the settings are written to disk.</param>
        public ListSortStore(Func<UISettings> getSettings, Action save)
        {
            _getSettings = getSettings ?? throw new ArgumentNullException(nameof(getSettings));
            _save = save ?? throw new ArgumentNullException(nameof(save));
        }

        /// <summary>
        /// Creates a store backed by the application settings.
        /// </summary>
        public static ListSortStore CreateDefault()
            => new ListSortStore(() => Settings.UI, () => AppServices.Settings.Save());

        /// <summary>
        /// Gets the remembered sort of a list. Returns false when there is none,
        /// or when the saved column is not a column of that list.
        /// </summary>
        public bool TryLoad<TColumn>(string listKey, out TColumn column, out bool ascending)
            where TColumn : struct, Enum
        {
            column = default;
            ascending = true;

            var sorts = _getSettings().ListSorts;
            if (sorts == null || !sorts.TryGetValue(listKey, out var saved) || saved == null)
                return false;

            if (!Enum.TryParse(saved.Column, out TColumn parsed) || !Enum.IsDefined(parsed))
                return false;

            column = parsed;
            ascending = saved.Ascending;
            return true;
        }

        /// <summary>
        /// Remembers the sort of a list and requests a settings save.
        /// </summary>
        public void Save<TColumn>(string listKey, TColumn column, bool ascending)
            where TColumn : struct, Enum
        {
            var settings = _getSettings();
            settings.ListSorts ??= new();
            settings.ListSorts[listKey] = new ListSortSettings
            {
                Column = column.ToString(),
                Ascending = ascending
            };
            _save();
        }
    }
}
